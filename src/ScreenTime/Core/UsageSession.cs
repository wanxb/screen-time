namespace ScreenTime.Core;

[Flags]
internal enum UsageBlock
{
    None = 0,
    Locked = 1,
    Disconnected = 2,
    Suspended = 4,
    Paused = 8,
    Reminder = 16
}

internal readonly record struct SessionProgress(int UsedSeconds, int RemainingSeconds, bool IsActive, bool CanRemind);

/// <summary>Tracks one usage session using system uptime, independent of the date used for daily statistics.</summary>
internal sealed class UsageSession
{
    private const int RecentInputMilliseconds = 2000;
    private const int ReminderRetryMilliseconds = 60_000;
    private long _used;
    private long? _activeSince;
    private long? _awaySince;
    private long? _lastInput;
    private long _resumeAfter = -1;
    private long _remindAfter;

    public UsageBlock Blocks { get; private set; }

    public void Observe(long now, long? input, long idleLimit, long breakLength)
    {
        if (Blocks != UsageBlock.None)
        {
            CompleteBreak(now, breakLength);
            return;
        }

        // Input timestamps can regress. Retain the latest credible sample and never use a failed read to trigger a reminder.
        var previousInput = _lastInput;
        if (input is long observed && observed <= now && (_lastInput is null || observed > _lastInput))
        {
            _lastInput = observed;
        }

        if (_lastInput is not long lastInput || lastInput <= _resumeAfter)
        {
            CompleteBreak(now, breakLength);
            return;
        }

        // A new input may arrive between polls just after the idle threshold. Settle that gap before resuming.
        if (_activeSince is not null && previousInput is long previous && lastInput - previous >= idleLimit)
        {
            StopUsing(previous);
        }

        if (now - lastInput >= idleLimit)
        {
            StopUsing(lastInput);
            _awaySince ??= lastInput;
            CompleteBreak(now, breakLength);
            return;
        }

        if (_activeSince is null)
        {
            var resumedAt = _awaySince is long away ? Math.Max(away, lastInput) : now;
            CompleteBreak(resumedAt, breakLength);
            _awaySince = null;
            _activeSince = resumedAt;
        }
    }

    public void SetBlock(long now, UsageBlock block, bool enabled, long breakLength)
    {
        var next = enabled ? Blocks | block : Blocks & ~block;
        if (next == Blocks)
        {
            return;
        }

        // Overlapping lock, suspend and reminder states share one break, even when their end events arrive in a different order.
        StopUsing(now);
        _awaySince ??= now;
        CompleteBreak(now, breakLength);
        _resumeAfter = now;
        Blocks = next;
    }

    public void EndReminder(long now, long breakLength, bool retry)
    {
        SetBlock(now, UsageBlock.Reminder, false, breakLength);
        if (retry)
        {
            // A failed overlay needs a delay to avoid another window opening on the next tick.
            _remindAfter = now + ReminderRetryMilliseconds;
            return;
        }

        ResetProgress();
        if (Blocks == UsageBlock.None)
        {
            // End the reminder's rest state immediately. The next session still waits for input after closure.
            _awaySince = null;
        }
    }

    public bool IsResting(long now, long breakLength) =>
        _awaySince is long away && now - away < breakLength;

    public SessionProgress GetProgress(long now, long interval, bool inputAvailable)
    {
        var elapsed = _used + (_activeSince is long start ? Math.Max(0, now - start) : 0);
        var remaining = Math.Max(0, interval - elapsed);
        // A provisional stretch without input may reach zero while the user is walking away.
        // Only an input at or after the due time can confirm that it is appropriate to interrupt.
        var canRemind = inputAvailable && remaining == 0 && _activeSince is long activeSince
            && _lastInput >= now - RecentInputMilliseconds
            && _lastInput >= _remindAfter
            && _lastInput >= activeSince + Math.Max(0, interval - _used);
        return new((int)(elapsed / 1000), (int)((remaining + 999) / 1000), _activeSince is not null, canRemind);
    }

    private void StopUsing(long at)
    {
        if (_activeSince is long start)
        {
            var end = Math.Max(start, at);
            _used += end - start;
            _activeSince = null;
            _awaySince ??= end;
        }
    }

    private void CompleteBreak(long at, long length)
    {
        if (_awaySince is long away && at - away >= length)
        {
            ResetProgress();
        }
    }

    private void ResetProgress()
    {
        _used = 0;
        _remindAfter = 0;
    }
}
