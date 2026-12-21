using System.Windows.Threading;
using ScreenTime.Models;
using ScreenTime.Services;
using ScreenTime.Storage;

namespace ScreenTime.Core;

/// <summary>Connects the session timeline to Windows input and settles application samples by their original date and category.</summary>
public sealed class UsageTimer : IDisposable
{
    private readonly UserSettings _settings;
    private readonly UsageStore _usageStore;
    private readonly AppCategoryClassifier _appCategoryClassifier;
    private readonly Func<long> _uptime;
    private readonly Func<long, long?> _readInput;
    private readonly Func<ForegroundAppInfo?> _readForeground;
    private readonly Func<DateTimeOffset> _wallClock;
    private readonly UsageSession _session = new();
    private readonly DispatcherTimer _timer;
    private readonly Queue<UsageSample> _unconfirmed = new();
    private readonly Dictionary<DateOnly, DailyUsage> _pastDaysToSave = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private DailyUsage _todayUsage;
    private DailyUsage? _reminderDay;
    private long _nextSaveAt;
    private long? _lastStatisticsInput;
    private bool _isTicking;
    private bool _stopping;

    public UsageTimer(UserSettings settings, DailyUsage todayUsage, UsageStore usageStore,
        AppCategoryClassifier appCategoryClassifier)
        : this(settings, todayUsage, usageStore, appCategoryClassifier, () => IdleDetector.Now,
            new IdleDetector().GetLastInputAt, new ForegroundAppTracker().GetCurrent, () => DateTimeOffset.Now)
    {
    }

    // Separate uptime from the local calendar so midnight and clock corrections can be replayed deterministically.
    internal UsageTimer(UserSettings settings, DailyUsage todayUsage, UsageStore usageStore,
        AppCategoryClassifier appCategoryClassifier, Func<long> uptime, Func<long, long?> readInput,
        Func<ForegroundAppInfo?> readForeground, Func<DateTimeOffset> wallClock)
    {
        _settings = settings;
        _todayUsage = todayUsage;
        _usageStore = usageStore;
        _appCategoryClassifier = appCategoryClassifier;
        _uptime = uptime;
        _readInput = readInput;
        _readForeground = readForeground;
        _wallClock = wallClock;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
    }

    public event EventHandler<UsageSnapshot>? SnapshotUpdated;

    public bool IsPaused => _session.Blocks.HasFlag(UsageBlock.Paused);
    public DailyUsage TodayUsage => _todayUsage;
    private long BreakLength => Math.Max(1L, _settings.BreakDurationMinutes) * 60_000;
    private long IdleLimit => Math.Max(1L, _settings.IdleThresholdSeconds) * 1000;
    private long ReminderInterval => Math.Max(1L, _settings.ReminderIntervalMinutes) * 60_000;

    public void Start()
    {
        _nextSaveAt = _uptime() + SaveIntervalMilliseconds;
        _timer.Start();
        // The old daily counter is a historical aggregate with no reliable session end time.
        _todayUsage.ContinuousActiveSeconds = 0;
    }

    public async Task StopAsync()
    {
        _stopping = true;
        _timer.Stop();
        ObserveInput(_uptime());
        await SaveAsync();
    }

    public void Pause() => SetBlock(UsageBlock.Paused, true);
    public void Resume() => SetBlock(UsageBlock.Paused, false);

    internal void SetBlock(UsageBlock block, bool enabled)
    {
        if (_stopping || _session.Blocks.HasFlag(block) == enabled)
        {
            return;
        }

        var now = _uptime();
        if (enabled)
        {
            ObserveInput(now);
            _unconfirmed.Clear();
        }
        _session.SetBlock(now, block, enabled, BreakLength);
        if (block == UsageBlock.Reminder)
        {
            // An open overlay can settle a reminder after midnight or a wall-clock correction.
            _reminderDay = enabled ? _todayUsage : null;
        }
    }

    internal async Task EndReminderAsync(ReminderDueEventArgs reminder, DateTimeOffset triggeredAt, string action)
    {
        // A duplicate close must not end the next session or append the same reminder twice.
        if (_stopping || !_session.Blocks.HasFlag(UsageBlock.Reminder))
        {
            return;
        }

        var now = _uptime();
        _session.EndReminder(now, BreakLength, retry: action == "overlay_error");
        _reminderDay = null;
        _todayUsage.ContinuousActiveSeconds = _session.GetProgress(now, ReminderInterval, inputAvailable: false).UsedSeconds;

        reminder.Usage.Reminders.Add(new ReminderEvent
        {
            Type = "break",
            TriggeredAt = triggeredAt,
            ContinuousActiveSeconds = reminder.ContinuousActiveSeconds,
            Action = action
        });
        if (reminder.Usage != _todayUsage)
        {
            _pastDaysToSave[reminder.Usage.Date] = reminder.Usage;
        }
        await SaveAsync();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_isTicking || _stopping)
        {
            return;
        }

        _isTicking = true;
        try
        {
            await TickAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Log(ex, "Usage timer tick failed");
        }
        finally
        {
            _isTicking = false;
        }
    }

    internal async Task TickAsync()
    {
        var time = _wallClock();
        var date = DateOnly.FromDateTime(time.DateTime);
        if (date != _todayUsage.Date)
        {
            await ChangeDayAsync(date);
            time = _wallClock();
            if (_stopping || DateOnly.FromDateTime(time.DateTime) != _todayUsage.Date)
            {
                return;
            }
        }

        var now = _uptime();
        var input = ObserveInput(now);
        var progress = _session.GetProgress(now, ReminderInterval, input.HasValue);
        var currentApp = progress.IsActive ? _readForeground() : null;
        if (currentApp is not null)
        {
            // Usage between inputs is provisional. Store the actual app and hour so idle time never gets subtracted from the wrong bucket.
            var sample = new UsageSample(_todayUsage, currentApp, _appCategoryClassifier.Classify(currentApp), time, now);
            if (input >= now)
            {
                RecordSample(sample);
            }
            else
            {
                _unconfirmed.Enqueue(sample);
            }
        }

        _todayUsage.ContinuousActiveSeconds = progress.UsedSeconds;
        SnapshotUpdated?.Invoke(this, new UsageSnapshot
        {
            TodayUsage = _todayUsage,
            CurrentApp = currentApp,
            IsActive = progress.IsActive,
            IsPaused = IsPaused,
            IsOnBreak = _session.IsResting(now, BreakLength),
            IdleTime = input is long lastInput ? TimeSpan.FromMilliseconds(now - lastInput) : TimeSpan.Zero,
            RemainingSeconds = progress.RemainingSeconds,
            CanRemind = progress.CanRemind,
            UpdatedAt = time
        });

        if (now >= _nextSaveAt || _pastDaysToSave.Count > 0)
        {
            await SaveAsync();
            _nextSaveAt = now + SaveIntervalMilliseconds;
        }
    }

    private const long SaveIntervalMilliseconds = 5 * 60_000;

    private async Task ChangeDayAsync(DateOnly date)
    {
        await _saveGate.WaitAsync();
        try
        {
            if (_stopping)
            {
                return;
            }

            // A previously saved day can still be referenced by pending work. Reuse it if the clock returns to it.
            var pendingDay = _pastDaysToSave.GetValueOrDefault(date)
                ?? _unconfirmed.FirstOrDefault(sample => sample.Day.Date == date)?.Day
                ?? (_reminderDay?.Date == date ? _reminderDay : null);
            var nextDay = pendingDay ?? await _usageStore.LoadAsync(date);
            if (!_stopping)
            {
                _pastDaysToSave[_todayUsage.Date] = _todayUsage;
                _todayUsage = nextDay;
                _pastDaysToSave.Remove(date);
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private long? ObserveInput(long now)
    {
        var input = _readInput(now);
        _session.Observe(now, input, IdleLimit, BreakLength);
        if (_session.Blocks != UsageBlock.None)
        {
            // Input at the lock screen, through the overlay, or while paused cannot confirm app samples.
            return input;
        }

        if (input is long lastInput && (_lastStatisticsInput is null || lastInput > _lastStatisticsInput))
        {
            if (_lastStatisticsInput is long previous && lastInput - previous >= IdleLimit)
            {
                _unconfirmed.Clear();
            }
            while (_unconfirmed.TryPeek(out var sample) && sample.Uptime <= lastInput)
            {
                RecordSample(_unconfirmed.Dequeue());
            }
            _lastStatisticsInput = lastInput;
        }

        if (!_session.GetProgress(now, ReminderInterval, input.HasValue).IsActive)
        {
            _unconfirmed.Clear();
        }
        return input;
    }

    private void RecordSample(UsageSample sample)
    {
        var (day, app, category, time, _) = sample;
        if (!day.Apps.TryGetValue(app.AppId, out var usage))
        {
            usage = new AppUsage { FirstUsedAt = time, IconCacheKey = app.ProcessName };
            day.Apps[app.AppId] = usage;
        }

        usage.Name = app.Name;
        usage.ProcessName = app.ProcessName;
        usage.ExecutablePath = app.ExecutablePath;
        usage.Category = category;
        usage.LastUsedAt = time;
        usage.ActiveSeconds++;
        day.TotalActiveSeconds++;

        if (!day.HourlyCategorySeconds.TryGetValue(time.Hour, out var categorySeconds))
        {
            categorySeconds = [];
            day.HourlyCategorySeconds[time.Hour] = categorySeconds;
        }
        categorySeconds.TryGetValue(category, out var seconds);
        categorySeconds[category] = seconds + 1;

        if (day != _todayUsage)
        {
            _pastDaysToSave[day.Date] = day;
        }
    }

    private async Task SaveAsync()
    {
        await _saveGate.WaitAsync();
        try
        {
            // Snapshot the writes on the dispatcher. Later changes to an older day can queue another save.
            var pastDays = _pastDaysToSave.Values.ToArray();
            foreach (var day in pastDays)
            {
                _pastDaysToSave.Remove(day.Date);
                try
                {
                    await _usageStore.SaveAsync(day);
                }
                catch
                {
                    _pastDaysToSave.TryAdd(day.Date, day);
                    throw;
                }
            }
            await _usageStore.SaveAsync(_todayUsage);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public void Dispose()
    {
        _timer.Tick -= OnTick;
        _timer.Stop();
    }

    private sealed record UsageSample(DailyUsage Day, ForegroundAppInfo App, AppCategory Category,
        DateTimeOffset Time, long Uptime);
}
