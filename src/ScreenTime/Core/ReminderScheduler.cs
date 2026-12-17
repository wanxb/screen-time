using ScreenTime.Models;

namespace ScreenTime.Core;

public sealed class ReminderScheduler
{
    private readonly UserSettings _settings;
    private bool _isReminderOpen;

    public ReminderScheduler(UserSettings settings)
    {
        _settings = settings;
    }

    public event EventHandler<ReminderDueEventArgs>? ReminderDue;

    public void Observe(UsageSnapshot snapshot)
    {
        if (_isReminderOpen
            || !_settings.ReminderEnabled
            || !snapshot.CanRemind)
        {
            return;
        }

        var thresholdSeconds = Math.Max(1, _settings.ReminderIntervalMinutes * 60);
        // Suppression only delays delivery. The session keeps tracking while the foreground app is in use.
        if (!ReminderSuppressionDetector.TryGetSuppressionReason(snapshot.CurrentApp, out _))
        {
            _isReminderOpen = true;
            ReminderDue?.Invoke(this, new ReminderDueEventArgs(snapshot.TodayUsage, thresholdSeconds, snapshot.CurrentApp));
        }
    }

    public void MarkReminderClosed()
    {
        _isReminderOpen = false;
    }
}
