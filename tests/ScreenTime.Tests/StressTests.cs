using ScreenTime.Core;
using ScreenTime.Models;
using ScreenTime.Storage;

internal static class StressTests
{
    public static async Task UsageAfterLock()
    {
        using var profile = new TestProfile();
        using var replay = new UsageReplay(profile.Paths);
        await replay.Tick(1_000, 1_000);
        replay.Uptime = 2_000;
        replay.Timer.SetBlock(UsageBlock.Locked, true);
        replay.Uptime = 70_000;
        replay.Timer.SetBlock(UsageBlock.Locked, false);

        // The first buffered second after unlock belongs to the new stretch of use.
        await replay.Tick(71_000, 70_500);
        await replay.Tick(72_000, 72_000);
        await replay.Timer.StopAsync();
        var saved = await replay.Store.LoadAsync(replay.Date);
        Equal(3, saved.TotalActiveSeconds, "Pre-lock second and two post-unlock seconds");
        Equal(3, saved.Apps["test-app"].ActiveSeconds, "App agrees with the daily total");
    }

    public static async Task CalendarRollback()
    {
        using var profile = new TestProfile();
        using var replay = new UsageReplay(profile.Paths);
        var firstDay = replay.Date;
        await replay.Tick(1_000, 1_000);
        await replay.Tick(2_000, 1_000);

        // Keep a pending sample from the first day while the first day is written and then reopened.
        replay.Clock = replay.Clock.AddDays(1).Date;
        var secondDay = replay.Date;
        await replay.Tick(3_000, 1_000);
        replay.Clock = replay.Clock.AddSeconds(-1);
        await replay.Tick(4_000, 4_000);
        await replay.Timer.StopAsync();

        var first = await replay.Store.LoadAsync(firstDay);
        var second = await replay.Store.LoadAsync(secondDay);
        Equal(3, first.TotalActiveSeconds, "Previously buffered sample stayed on its original date");
        Equal(1, second.TotalActiveSeconds, "The second day retained its own sample");
        Equal(3, first.HourlyCategorySeconds[23][AppCategory.Other], "All first-day samples stay in the 23:00 bucket");
    }

    public static async Task UsageFileShape()
    {
        using var profile = new TestProfile();
        var store = new UsageStore(profile.Paths);
        var requested = new DateOnly(2025, 12, 31);
        var path = profile.Paths.GetUsageFile(requested);
        profile.Paths.EnsureCreated();
        // Hand-edited and legacy files can omit fields or carry a date that disagrees with their filename.
        await File.WriteAllTextAsync(path, """
            { "date": "2026-01-01", "apps": { "Test-App": { "active_seconds": 4 }, "test-app": { "active_seconds": 3 } },
              "hourly_category_seconds": null, "reminders": null, "total_active_seconds": 7 }
            """);
        var usage = await store.LoadAsync(requested);
        Equal(requested, usage.Date, "The requested date owns the file");
        Equal(1, usage.Apps.Count, "Merge legacy app keys that differ only by case");
        Equal(7, usage.Apps["test-app"].ActiveSeconds, "Case-insensitive historical app keys");
        Equal(0, usage.HourlyCategorySeconds.Count, "Missing hour buckets remain writable");
        Equal(0, usage.Reminders.Count, "Missing reminder lists remain writable");
        await store.SaveAsync(usage);
        Equal(false, File.Exists(profile.Paths.GetUsageFile(requested.AddDays(1))), "Saving cannot target the wrong day");
    }

    public static async Task ReminderAcrossCalendarRollback()
    {
        using var profile = new TestProfile();
        using var replay = new UsageReplay(profile.Paths);
        var firstDay = replay.Date;
        await replay.Tick(1_000, 1_000);
        var reminder = new ReminderDueEventArgs(replay.Timer.TodayUsage, 60, null);
        var triggeredAt = replay.Clock;
        replay.Timer.SetBlock(UsageBlock.Reminder, true);
        replay.Clock = replay.Clock.AddSeconds(4);
        var secondDay = replay.Date;
        await replay.Tick(5_000, 1_000);
        replay.Clock = triggeredAt;
        await replay.Tick(6_000, 1_000);
        await replay.Timer.EndReminderAsync(reminder, triggeredAt, "closed");
        await replay.Timer.StopAsync();

        var first = await replay.Store.LoadAsync(firstDay);
        var second = await replay.Store.LoadAsync(secondDay);
        Equal(triggeredAt, first.Reminders.Single().TriggeredAt, "The reminder is committed once to its original date");
        Equal(0, second.Reminders.Count, "Calendar rollover never copies reminders to the next date");
    }

    public static async Task ReminderRestartsAfterDismissal()
    {
        using var profile = new TestProfile();
        var settings = new UserSettings { ReminderIntervalMinutes = 45, BreakDurationMinutes = 3, AllowCloseFullscreenReminder = true };
        using var replay = new UsageReplay(profile.Paths, settings);
        var scheduler = new ReminderScheduler(settings);
        var reminders = new List<ReminderDueEventArgs>();
        UsageSnapshot? latest = null;
        replay.Timer.SnapshotUpdated += (_, snapshot) =>
        {
            latest = snapshot;
            scheduler.Observe(snapshot);
        };
        scheduler.ReminderDue += (_, reminder) =>
        {
            reminders.Add(reminder);
            replay.Timer.SetBlock(UsageBlock.Reminder, true);
        };

        const long interval = 45 * 60_000;
        const long start = 1_000;
        const long firstDue = start + interval;
        const long dismissedAt = firstDue + 20_000;
        const long resumedAt = dismissedAt + 2_000;
        for (var now = start; now <= firstDue; now += 30_000)
        {
            await replay.Tick(now, now);
        }

        // Close before the rest duration elapses, then keep using the PC past the old retry deadline.
        var dismissed = reminders.Single();
        await replay.Tick(dismissedAt, dismissedAt);
        var dailyTotal = replay.Timer.TodayUsage.TotalActiveSeconds;
        scheduler.MarkReminderClosed();
        await replay.Timer.EndReminderAsync(dismissed, replay.Clock, "closed");
        Equal(dailyTotal, replay.Timer.TodayUsage.TotalActiveSeconds, "Closing only resets the current session");

        await replay.Tick(dismissedAt + 1_000, dismissedAt);
        var afterClose = latest!;
        await replay.Tick(resumedAt, resumedAt);
        await replay.Tick(resumedAt + 30_000, resumedAt + 30_000);
        await replay.Tick(resumedAt + 60_000, resumedAt + 60_000);
        Equal(1, reminders.Count, "The previous reminder cannot reappear after one minute");
        Equal(false, afterClose.IsOnBreak, "The overlay's rest status ends with dismissal");
        Equal(false, afterClose.IsActive, "The dismiss click does not count as post-reminder input");
        Equal(2700, afterClose.RemainingSeconds, "Closing restores the full interval immediately");
        Equal(60, replay.Timer.TodayUsage.ContinuousActiveSeconds, "Only usage since resuming counts");

        for (var now = resumedAt + 90_000; now < resumedAt + interval; now += 30_000)
        {
            await replay.Tick(now, now);
        }
        var nextDue = resumedAt + interval;
        await replay.Tick(nextDue - 1, nextDue - 1);
        Equal(1, reminders.Count, "No reminder before the new interval is complete");
        await replay.Tick(nextDue, nextDue);
        Equal(2, reminders.Count, "A new reminder is due at the full interval");
        Equal(2700, reminders[1].ContinuousActiveSeconds, "The new reminder reports only its own interval");
        var recorded = replay.Timer.TodayUsage.Reminders.Single();
        Equal("closed", recorded.Action, "History records manual dismissal");
        Equal(2700, recorded.ContinuousActiveSeconds, "History preserves the usage at the original reminder");

        // Closing a reminder that overlaps a lock must leave the lock in charge of resuming usage.
        replay.Uptime = nextDue + 1_000;
        replay.Timer.SetBlock(UsageBlock.Locked, true);
        replay.Uptime = nextDue + 2_000;
        scheduler.MarkReminderClosed();
        await replay.Timer.EndReminderAsync(reminders[1], replay.Clock, "closed");
        await replay.Timer.EndReminderAsync(reminders[1], replay.Clock, "closed");
        Equal(2, replay.Timer.TodayUsage.Reminders.Count, "The same close is recorded only once");
        await replay.Tick(nextDue + 5_000, nextDue + 5_000);
        Equal(false, latest!.IsActive, "The lock still blocks input after closing the reminder");
        replay.Uptime = nextDue + 10_000;
        replay.Timer.SetBlock(UsageBlock.Locked, false);
        await replay.Tick(nextDue + 11_000, nextDue + 10_000);
        Equal(false, latest!.IsActive, "Unlocking alone does not start the next interval");
        await replay.Tick(nextDue + 12_000, nextDue + 12_000);
        Equal(true, latest!.IsActive, "Fresh input starts the next usage interval");
        Equal(2700, latest.RemainingSeconds, "The closed reminder's usage cannot carry across a lock");
    }

    public static async Task ConcurrentUsageFiles()
    {
        using var profile = new TestProfile();
        var store = new UsageStore(profile.Paths);
        var date = new DateOnly(2026, 1, 1);
        const int width = 128;
        var payload = new string('x', 1024);
        DailyUsage CreateSnapshot(int revision)
        {
            var usage = new DailyUsage { Date = date, TotalActiveSeconds = revision };
            for (var index = 0; index < width; index++)
            {
                usage.Apps.Add($"app-{index}", new AppUsage { Name = payload, ActiveSeconds = revision });
            }
            return usage;
        }

        await store.SaveAsync(CreateSnapshot(0));
        // Release every reader and writer at once so the workload exercises the same file gate.
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writers = Enumerable.Range(0, 4).Select(async writer =>
        {
            await start.Task;
            for (var revision = 1; revision <= 25; revision++)
            {
                await store.SaveAsync(CreateSnapshot(writer * 25 + revision));
            }
        }).ToArray();
        var readers = Enumerable.Range(0, 8).Select(async _ =>
        {
            await start.Task;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                var snapshot = await store.LoadExistingOrEmptyAsync(date);
                Equal(width, snapshot.Apps.Count, "Complete app set");
                Equal(true, snapshot.Apps.Values.All(app => app.ActiveSeconds == snapshot.TotalActiveSeconds),
                    "All apps belong to the same saved revision");
            }
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(writers.Concat(readers)).WaitAsync(TimeSpan.FromSeconds(30));
        Equal(0, Directory.GetFiles(profile.Paths.UsageDirectory, "*.tmp").Length, "Temporary files after concurrent writes");
    }

    public static async Task InterruptedWrites()
    {
        using var profile = new TestProfile();
        var path = profile.Paths.SettingsFile;
        await AtomicFileWriter.WriteTextAsync(path, "original");
        using (var lockOwner = File.OpenRead(path))
        {
            // Windows reports a sharing violation as an I/O or access error depending on the rename path.
            try
            {
                await AtomicFileWriter.WriteTextAsync(path, "blocked");
                throw new InvalidOperationException("A writer replaced an externally locked file.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Equal("original", await File.ReadAllTextAsync(path), "Externally locked contents");
            }
            using var cancellation = new CancellationTokenSource();
            var write = AtomicFileWriter.WriteTextAsync(path, "canceled", cancellation.Token);
            await cancellation.CancelAsync();
            await Throws<OperationCanceledException>(() => write);
        }
        Equal("original", await File.ReadAllTextAsync(path), "Failed save leaves previous contents intact");
        Equal(0, Directory.GetFiles(profile.Paths.BaseDirectory, "*.tmp").Length, "Interrupted writes clean temporary files");
        await AtomicFileWriter.WriteTextAsync(path, "retry");
        Equal("retry", await File.ReadAllTextAsync(path), "Subsequent save can recover");
    }

    public static Task RandomizedTimeline()
    {
        const long idle = 10_000;
        const long rest = 60_000;
        const long interval = 60_000;
        // Fixed seed gives repeatable interleavings of duplicate and overlapping Windows events.
        var random = new Random(18471);
        UsageBlock[] flags = [UsageBlock.Locked, UsageBlock.Suspended, UsageBlock.Disconnected,
            UsageBlock.Paused, UsageBlock.Reminder];
        for (var run = 0; run < 1_000; run++)
        {
            var session = new UsageSession();
            var expected = UsageBlock.None;
            long now = 1_000;
            long lastInput = now;
            for (var step = 0; step < 500; step++)
            {
                now += random.Next(1, 12_001);
                var action = random.Next(10);
                if (action < 4)
                {
                    var flag = flags[random.Next(flags.Length)];
                    var enabled = action < 2;
                    expected = enabled ? expected | flag : expected & ~flag;
                    session.SetBlock(now, flag, enabled, rest);
                }
                if (action >= 6)
                {
                    lastInput = now;
                }
                session.Observe(now, action == 5 ? null : lastInput, idle, rest);
                var progress = session.GetProgress(now, interval, action != 5);
                Equal(expected, session.Blocks, "Block flags");
                if (progress.UsedSeconds < 0 || progress.RemainingSeconds is < 0 or > 60
                    || expected != UsageBlock.None && (progress.IsActive || progress.CanRemind)
                    || progress.CanRemind && (!progress.IsActive || progress.RemainingSeconds != 0 || now - lastInput > 2000))
                {
                    throw new InvalidOperationException($"Invalid timeline state at run {run}, step {step}: {progress}");
                }
            }
        }
        return Task.CompletedTask;
    }

    public static async Task ConcurrentProfileOwners()
    {
        using var profile = new TestProfile();
        using var separate = new TestProfile();
        // Keep the winner open until all contenders have tried, as the running app would.
        var attempts = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => ProfileLock.TryAcquire(profile.Paths))).ToArray();
        var leases = await Task.WhenAll(attempts);
        try
        {
            Equal(1, leases.Count(lease => lease is not null), "Exclusive profile owner count");
            using var other = ProfileLock.TryAcquire(separate.Paths);
            Equal(true, other is not null, "Separate profiles can run simultaneously");
        }
        finally
        {
            foreach (var lease in leases)
            {
                lease?.Dispose();
            }
        }
        using var reopened = ProfileLock.TryAcquire(profile.Paths);
        Equal(true, reopened is not null, "An existing marker does not prevent reopening a closed profile");
    }

    public static async Task ConcurrentMediaImports()
    {
        using var profile = new TestProfile();
        profile.Paths.EnsureCreated();
        var store = new ReminderMediaStore(profile.Paths);
        var source = Path.Combine(profile.Paths.BaseDirectory, "sample.png");
        var badImage = Path.Combine(profile.Paths.BaseDirectory, "bad.png");
        var badVideo = Path.Combine(profile.Paths.BaseDirectory, "bad.mp4");
        var oversized = Path.Combine(profile.Paths.BaseDirectory, "oversized.png");
        var empty = Path.Combine(profile.Paths.BaseDirectory, "empty.png");
        await File.WriteAllBytesAsync(source, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGMAAQAABQABDQottAAAAABJRU5ErkJggg=="));
        await File.WriteAllTextAsync(badImage, "invalid image");
        await File.WriteAllTextAsync(badVideo, "invalid video");
        using (var file = File.Create(oversized))
        {
            file.SetLength(10 * 1024 * 1024 + 1);
        }
        await File.WriteAllBytesAsync(empty, []);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var accepted = Enumerable.Range(0, 24).Select(_ => store.ImportAsync(source, default)).ToArray();
        var rejected = Enumerable.Range(0, 24).Select(index => (index % 5) switch
        {
            0 => Throws<NotSupportedException>(() => store.ImportAsync(badImage, default)),
            1 => Throws<InvalidDataException>(() => store.ImportAsync(badVideo, default)),
            2 => Throws<InvalidDataException>(() => store.ImportAsync(oversized, default)),
            3 => Throws<InvalidDataException>(() => store.ImportAsync(empty, default)),
            _ => Throws<OperationCanceledException>(() => store.ImportAsync(source, canceled.Token))
        }).ToArray();
        await Task.WhenAll(accepted.Cast<Task>().Concat(rejected)).WaitAsync(TimeSpan.FromSeconds(20));
        var names = await Task.WhenAll(accepted);
        Equal(names.Length, names.Distinct().Count(), "Each concurrent import has its own filename");
        Equal(names.Length, Directory.GetFiles(store.DirectoryPath).Length, "Only valid, completed imports remain");
        Equal(true, names.All(name => store.Resolve(name) is not null), "Completed imports are playable candidates");
        Equal(null, store.Resolve($"..\\{names[0]}"), "Profile filenames cannot escape their directory");
    }

    private static void Equal<T>(T expected, T actual, string reason)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{reason}: expected {expected}, got {actual}.");
        }
    }

    private static async Task Throws<TException>(Func<Task> action) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException)
        {
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private sealed class UsageReplay : IDisposable
    {
        private long _input;
        public long Uptime { get; set; }
        public DateTimeOffset Clock { get; set; } = new(2025, 12, 31, 23, 59, 57, TimeSpan.Zero);
        public DateOnly Date => DateOnly.FromDateTime(Clock.DateTime);
        public UsageStore Store { get; }
        public UsageTimer Timer { get; }

        public UsageReplay(AppDataPaths paths, UserSettings? settings = null)
        {
            Store = new UsageStore(paths);
            // Use the same settings for the replayed timer and the scheduler observing it.
            Timer = new UsageTimer(settings ?? new UserSettings(), new DailyUsage { Date = Date }, Store,
                new AppCategoryClassifier(new AppCategoryRuleSet()), () => Uptime, _ => _input,
                () => new ForegroundAppInfo { ProcessName = "test-app", Name = "Test app" }, () => Clock);
        }

        public Task Tick(long uptime, long input)
        {
            Uptime = uptime;
            _input = input;
            return Timer.TickAsync();
        }

        public void Dispose() => Timer.Dispose();
    }

    private sealed class TestProfile : IDisposable
    {
        private readonly string _root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "ScreenTime.Stress"));
        public AppDataPaths Paths { get; }

        public TestProfile() => Paths = new AppDataPaths(Path.Combine(_root, Guid.NewGuid().ToString("N")));

        public void Dispose()
        {
            // Only remove the uniquely assigned test profile and leave its parent untouched.
            var profile = Path.GetFullPath(Paths.BaseDirectory);
            if (Path.GetDirectoryName(profile) == _root && Directory.Exists(profile))
            {
                Directory.Delete(profile, recursive: true);
            }
        }
    }
}
