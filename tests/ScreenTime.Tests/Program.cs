using ScreenTime.Core;
using ScreenTime.Models;
using ScreenTime.Services;
using ScreenTime.Storage;
using System.Runtime.InteropServices;
using System.Windows.Interop;

var tests = new (string Name, Func<Task> Run)[]
{
    ("Cpu load classifier thresholds", TestCpuLoadClassifier),
    ("Tray animation speed follows CPU usage", TestTrayAnimationSpeed),
    ("Tray icon follows theme color", TestTrayIconThemeColor),
    ("Reminder character assets are available", TestReminderCharacterAssets),
    ("App category classifier matches process, path, and name", TestAppCategoryClassifier),
    ("App category classifier uses window title hints", TestAppCategoryClassifierWindowTitle),
    ("Reminder suppression detector skips full-screen media and presentations", TestReminderSuppressionDetector),
    ("Usage timeline defers reminders and settles idle gaps", TestIdleTimeline),
    ("Usage timeline handles overlapping lock and sleep", TestBlockedTimeline),
    ("Usage timeline retries a failed overlay and resets after a finished reminder", TestReminderTimeline),
    ("Closing a reminder starts a full new usage interval", StressTests.ReminderRestartsAfterDismissal),
    ("Windows window routes lock and power messages to the usage timeline", TestWindowsUsageSignals),
    ("Atomic file writer creates and replaces files", TestAtomicFileWriter),
    ("Settings store creates defaults", TestSettingsStoreCreatesDefaults),
    ("Settings store backs up corrupt JSON", TestSettingsStoreCorruptJson),
    ("Usage store round-trips daily usage", TestUsageStoreRoundTrip),
    ("Usage samples survive a long lock and resume", StressTests.UsageAfterLock),
    ("Usage samples survive midnight and a calendar rollback", StressTests.CalendarRollback),
    ("An open reminder stays on its original day after clock rollback", StressTests.ReminderAcrossCalendarRollback),
    ("Usage history takes its date and collections from the file boundary", StressTests.UsageFileShape),
    ("Concurrent usage readers always see complete snapshots", StressTests.ConcurrentUsageFiles),
    ("Locked and canceled saves preserve the previous snapshot", StressTests.InterruptedWrites),
    ("Only one writer can own a profile and reopening releases ownership", StressTests.ConcurrentProfileOwners),
    ("Usage timeline survives overlapping blocks and idle boundaries", StressTests.RandomizedTimeline),
    ("Concurrent reminder imports clean up invalid and canceled files", StressTests.ConcurrentMediaImports)
};

var failed = 0;

foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {test.Name}");
        Console.Error.WriteLine(ex);
    }
}

if (failed > 0)
{
    Console.Error.WriteLine($"{failed} test(s) failed.");
    return 1;
}

Console.WriteLine($"{tests.Length} test(s) passed.");
return 0;

static UsageSession CreateAlmostDueSession()
{
    var session = new UsageSession();
    // Keep an unbroken input history up to 44:50, ten seconds before the default interval.
    for (var seconds = 0; seconds <= 2690; seconds += 10)
    {
        session.Observe(seconds * 1000L, seconds * 1000L, 60_000, 180_000);
    }
    return session;
}

static Task TestIdleTimeline()
{
    var session = CreateAlmostDueSession();
    session.Observe(2_700_000, 2_690_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(2700, 0, true, false), session.GetProgress(2_700_000, 2_700_000, true));
    session.Observe(2_750_000, 2_690_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(2690, 10, false, false), session.GetProgress(2_750_000, 2_700_000, true));
    session.Observe(2_810_000, 2_810_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(2690, 10, true, false), session.GetProgress(2_810_000, 2_700_000, true));
    session.Observe(2_820_000, 2_820_000, 60_000, 180_000);
    AssertEqual(true, session.GetProgress(2_820_000, 2_700_000, true).CanRemind);
    AssertEqual(false, session.GetProgress(2_823_000, 2_700_000, true).CanRemind);

    // Returning on the exact deadline must reset even if the idle transition was missed between polls.
    session = CreateAlmostDueSession();
    session.Observe(2_870_000, 2_870_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(0, 2700, true, false), session.GetProgress(2_870_000, 2_700_000, true));
    session = CreateAlmostDueSession();
    session.Observe(2_870_000, 2_869_999, 60_000, 180_000);
    AssertEqual(10, session.GetProgress(2_870_000, 2_700_000, true).RemainingSeconds);
    return Task.CompletedTask;
}

static Task TestBlockedTimeline()
{
    var session = CreateAlmostDueSession();
    session.SetBlock(2_690_000, UsageBlock.Locked, true, 180_000);
    session.SetBlock(2_710_000, UsageBlock.Locked, false, 180_000);
    session.Observe(2_711_000, 2_710_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(2690, 10, false, false), session.GetProgress(2_711_000, 2_700_000, true));
    session.Observe(2_711_001, 2_711_001, 60_000, 180_000);
    AssertEqual(true, session.GetProgress(2_711_001, 2_700_000, true).IsActive);

    session = CreateAlmostDueSession();
    session.SetBlock(2_690_000, UsageBlock.Locked, true, 180_000);
    session.SetBlock(2_700_000, UsageBlock.Suspended, true, 180_000);
    session.SetBlock(2_850_000, UsageBlock.Suspended, false, 180_000);
    session.Observe(2_860_000, 2_860_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(2690, 10, false, false), session.GetProgress(2_860_000, 2_700_000, true));
    session.SetBlock(2_870_000, UsageBlock.Locked, false, 180_000);
    AssertEqual(new SessionProgress(0, 2700, false, false), session.GetProgress(2_870_000, 2_700_000, true));
    return Task.CompletedTask;
}

static Task TestReminderTimeline()
{
    var session = CreateAlmostDueSession();
    session.Observe(2_700_000, 2_700_000, 60_000, 180_000);
    session.SetBlock(2_700_000, UsageBlock.Reminder, true, 180_000);
    session.EndReminder(2_720_000, 180_000, retry: true);
    session.Observe(2_721_000, 2_721_000, 60_000, 180_000);
    AssertEqual(new SessionProgress(2700, 0, true, false), session.GetProgress(2_721_000, 2_700_000, true));
    session.Observe(2_780_000, 2_780_000, 60_000, 180_000);
    AssertEqual(true, session.GetProgress(2_780_000, 2_700_000, true).CanRemind);
    // A successful retry closes the break even when no tick landed on its countdown deadline.
    session.SetBlock(2_780_000, UsageBlock.Reminder, true, 180_000);
    session.EndReminder(2_960_000, 180_000, retry: false);
    AssertEqual(new SessionProgress(0, 2700, false, false), session.GetProgress(2_960_000, 2_700_000, true));
    AssertEqual(false, session.IsResting(2_960_000, 180_000));
    return Task.CompletedTask;
}

static Task TestWindowsUsageSignals()
{
    // Send the real message IDs to a disposable test HWND without locking or suspending the machine.
    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var thread = new Thread(() =>
    {
        try
        {
            using var window = new HwndSource(new HwndSourceParameters("ScreenTime usage signal test") { WindowStyle = 0 });
            var signals = new List<(UsageBlock Block, bool Enabled)>();
            using (var listener = new WindowsUsageSignals(window, (block, enabled) => signals.Add((block, enabled))))
            {
                WindowsTestMessages.SendMessage(window.Handle, 0x02B1, 0x7, 0);
                WindowsTestMessages.SendMessage(window.Handle, 0x0218, 0x0004, 0);
                WindowsTestMessages.SendMessage(window.Handle, 0x0218, 0x0012, 0);
                WindowsTestMessages.SendMessage(window.Handle, 0x02B1, 0x8, 0);
            }
            WindowsTestMessages.SendMessage(window.Handle, 0x02B1, 0x7, 0);

            (UsageBlock, bool)[] expected = [(UsageBlock.Locked, true), (UsageBlock.Suspended, true),
                (UsageBlock.Suspended, false), (UsageBlock.Locked, false)];
            AssertTrue(signals.SequenceEqual(expected), "Expected lock and power events in order and no events after disposal.");
            completion.SetResult();
        }
        catch (Exception ex)
        {
            completion.SetException(ex);
        }
    }) { IsBackground = true };
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
}

static Task TestCpuLoadClassifier()
{
    AssertEqual(CpuLoadLevel.Low, CpuLoadClassifier.Classify(0));
    AssertEqual(CpuLoadLevel.Low, CpuLoadClassifier.Classify(19.99));
    AssertEqual(CpuLoadLevel.Normal, CpuLoadClassifier.Classify(20));
    AssertEqual(CpuLoadLevel.Normal, CpuLoadClassifier.Classify(59.99));
    AssertEqual(CpuLoadLevel.High, CpuLoadClassifier.Classify(60));
    AssertEqual(CpuLoadLevel.High, CpuLoadClassifier.Classify(84.99));
    AssertEqual(CpuLoadLevel.VeryHigh, CpuLoadClassifier.Classify(85));
    AssertEqual(CpuLoadLevel.VeryHigh, CpuLoadClassifier.Classify(100));
    return Task.CompletedTask;
}

static Task TestTrayAnimationSpeed()
{
    AssertEqual(TimeSpan.FromMilliseconds(500), TrayAnimationSpeed.CalculateInterval(0));
    AssertEqual(TimeSpan.FromMilliseconds(500), TrayAnimationSpeed.CalculateInterval(5));
    AssertEqual(TimeSpan.FromMilliseconds(250), TrayAnimationSpeed.CalculateInterval(10));
    AssertEqual(TimeSpan.FromMilliseconds(50), TrayAnimationSpeed.CalculateInterval(50));
    AssertEqual(TimeSpan.FromMilliseconds(25), TrayAnimationSpeed.CalculateInterval(100));
    AssertEqual(TimeSpan.FromMilliseconds(900), TrayAnimationSpeed.CalculateInterval(100, isPaused: true));
    AssertEqual(1d, TrayAnimationSpeed.CalculateSpeedMultiplier(0));
    AssertEqual(2d, TrayAnimationSpeed.CalculateSpeedMultiplier(10));
    AssertEqual(20d, TrayAnimationSpeed.CalculateSpeedMultiplier(100));
    return Task.CompletedTask;
}

static Task TestTrayIconThemeColor()
{
    AssertIconIsMostly("generated-cat", useDarkMode: true, shouldBeLight: true);
    AssertIconIsMostly("generated-cat", useDarkMode: false, shouldBeLight: false);
    AssertIconHasVisiblePixels("dog", useDarkMode: true);
    AssertIconHasVisiblePixels("dog", useDarkMode: false);
    return Task.CompletedTask;
}

static Task TestReminderCharacterAssets()
{
    using var trayFrames = new BitmapFrameSet(TrayReminderIconFactory.CreateBitmapFrames("cat", CpuLoadLevel.Low, false, 32));
    using var dogTrayFrames = new BitmapFrameSet(TrayReminderIconFactory.CreateBitmapFrames("dog", CpuLoadLevel.Low, false, 32));

    AssertTrue(trayFrames.Frames.Length >= 5, "Cat tray frames should be available.");
    AssertTrue(dogTrayFrames.Frames.Length >= 5, "Dog tray frames should be available.");
    var videoDirectory = Path.Combine(AppContext.BaseDirectory, "Assets", "TrayRunners", "cat", "video");
    AssertTrue(File.Exists(Path.Combine(videoDirectory, "cat_0.webm")), "Cat entry video should be copied to output.");
    AssertTrue(File.Exists(Path.Combine(videoDirectory, "cat_1.webm")), "Cat idle video should be copied to output.");
    return Task.CompletedTask;
}

static Task TestAppCategoryClassifier()
{
    var classifier = new AppCategoryClassifier(new AppCategoryRuleSet
    {
        Rules =
        [
            new AppCategoryRule
            {
                Category = AppCategory.Work,
                ProcessNames = ["code"],
                PathKeywords = ["jetbrains"],
                NameKeywords = ["figma"]
            },
            new AppCategoryRule
            {
                Category = AppCategory.Social,
                ProcessNames = ["wechat"]
            }
        ]
    });

    AssertEqual(AppCategory.Work, classifier.Classify(new ForegroundAppInfo { ProcessName = "Code" }));
    AssertEqual(AppCategory.Work, classifier.Classify(new ForegroundAppInfo { ExecutablePath = @"C:\Tools\JetBrains\idea64.exe" }));
    AssertEqual(AppCategory.Work, classifier.Classify(new ForegroundAppInfo { Name = "Figma" }));
    AssertEqual(AppCategory.Social, classifier.Classify(new ForegroundAppInfo { ProcessName = "WeChat" }));
    AssertEqual(AppCategory.Other, classifier.Classify(new ForegroundAppInfo { ProcessName = "unknown" }));
    return Task.CompletedTask;
}

static Task TestAppCategoryClassifierWindowTitle()
{
    var classifier = new AppCategoryClassifier(new AppCategoryRuleSet
    {
        Rules =
        [
            new AppCategoryRule
            {
                Category = AppCategory.Entertainment,
                WindowTitleKeywords = ["youtube", "bilibili"]
            }
        ]
    });

    AssertEqual(AppCategory.Entertainment, classifier.Classify(new ForegroundAppInfo
    {
        ProcessName = "chrome",
        Name = "Google Chrome",
        WindowTitle = "YouTube - lecture"
    }));
    AssertEqual(AppCategory.Other, classifier.Classify(new ForegroundAppInfo
    {
        ProcessName = "chrome",
        Name = "Google Chrome",
        WindowTitle = "Inbox"
    }));
    return Task.CompletedTask;
}

static Task TestReminderSuppressionDetector()
{
    AssertTrue(ReminderSuppressionDetector.TryGetSuppressionReason(new ForegroundAppInfo
    {
        ProcessName = "chrome",
        WindowTitle = "YouTube - video",
        IsFullScreen = true
    }, out var videoReason), "Full-screen browser video should suppress reminders.");
    AssertEqual("全屏视频中", videoReason);

    AssertTrue(ReminderSuppressionDetector.TryGetSuppressionReason(new ForegroundAppInfo
    {
        ProcessName = "powerpnt",
        IsFullScreen = true
    }, out var presentationReason), "Full-screen PowerPoint should suppress reminders.");
    AssertEqual("演示中", presentationReason);

    AssertFalse(ReminderSuppressionDetector.TryGetSuppressionReason(new ForegroundAppInfo
    {
        ProcessName = "chrome",
        WindowTitle = "YouTube - video",
        IsFullScreen = false
    }, out _), "Windowed browser video should not suppress reminders.");
    return Task.CompletedTask;
}

static async Task TestAtomicFileWriter()
{
    var directory = CreateTempDirectory();
    var file = Path.Combine(directory, "data.txt");

    await AtomicFileWriter.WriteTextAsync(file, "first");
    AssertEqual("first", await File.ReadAllTextAsync(file));

    await AtomicFileWriter.WriteTextAsync(file, "second");
    AssertEqual("second", await File.ReadAllTextAsync(file));
    AssertFalse(File.Exists($"{file}.tmp"), "Temporary file should not remain after successful write.");
}

static async Task TestSettingsStoreCreatesDefaults()
{
    var paths = new AppDataPaths(CreateTempDirectory());
    var store = new SettingsStore(paths);

    var settings = await store.LoadAsync();

    AssertTrue(File.Exists(paths.SettingsFile), "settings.json should be created.");
    AssertTrue(settings.ReminderEnabled, "Reminder should be enabled by default.");
    AssertTrue(settings.LaunchAtStartup, "Launch at startup should be enabled by default.");
    AssertEqual("cat", settings.ReminderCharacter);
}

static async Task TestSettingsStoreCorruptJson()
{
    var paths = new AppDataPaths(CreateTempDirectory());
    paths.EnsureCreated();
    await File.WriteAllTextAsync(paths.SettingsFile, "{not-json");

    var store = new SettingsStore(paths);
    var settings = await store.LoadAsync();

    AssertEqual("cat", settings.ReminderCharacter);
    AssertTrue(File.Exists($"{paths.SettingsFile}.corrupt"), "Corrupt settings should be backed up.");
}

static async Task TestUsageStoreRoundTrip()
{
    var paths = new AppDataPaths(CreateTempDirectory());
    var store = new UsageStore(paths);
    var date = new DateOnly(2026, 4, 28);
    var usage = new DailyUsage
    {
        Date = date,
        TotalActiveSeconds = 120,
        ContinuousActiveSeconds = 60
    };
    usage.Apps["code"] = new AppUsage
    {
        Name = "Visual Studio Code",
        ProcessName = "Code",
        ActiveSeconds = 120,
        Category = AppCategory.Work,
        FirstUsedAt = DateTimeOffset.Parse("2026-04-28T10:00:00+08:00"),
        LastUsedAt = DateTimeOffset.Parse("2026-04-28T10:02:00+08:00")
    };

    await store.SaveAsync(usage);
    var loaded = await store.LoadAsync(date);

    AssertEqual(120, loaded.TotalActiveSeconds);
    AssertEqual(60, loaded.ContinuousActiveSeconds);
    AssertEqual(AppCategory.Work, loaded.Apps["code"].Category);
}

static string CreateTempDirectory()
{
    var directory = Path.Combine(Path.GetTempPath(), "ScreenTime.Tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    return directory;
}

static void AssertEqual<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}

static void AssertTrue(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertFalse(bool condition, string message)
{
    if (condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void AssertIconIsMostly(string reminderCharacter, bool useDarkMode, bool shouldBeLight)
{
    using var icon = TrayReminderIconFactory.CreateFrames(reminderCharacter, CpuLoadLevel.Low, useDarkMode)[0];
    using var bitmap = icon.ToBitmap();
    var total = 0;
    var count = 0;

    for (var y = 0; y < bitmap.Height; y++)
    {
        for (var x = 0; x < bitmap.Width; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.A == 0)
            {
                continue;
            }

            total += pixel.R + pixel.G + pixel.B;
            count++;
        }
    }

    AssertTrue(count > 0, "Generated tray icon should contain visible pixels.");
    var averageChannel = total / (count * 3);
    if (shouldBeLight)
    {
        AssertTrue(averageChannel > 180, $"Expected a light icon, got average channel {averageChannel}.");
    }
    else
    {
        AssertTrue(averageChannel < 80, $"Expected a dark icon, got average channel {averageChannel}.");
    }
}

static void AssertIconHasVisiblePixels(string reminderCharacter, bool useDarkMode)
{
    using var icon = TrayReminderIconFactory.CreateFrames(reminderCharacter, CpuLoadLevel.Low, useDarkMode)[0];
    using var bitmap = icon.ToBitmap();

    var count = 0;
    for (var y = 0; y < bitmap.Height; y++)
    {
        for (var x = 0; x < bitmap.Width; x++)
        {
            if (bitmap.GetPixel(x, y).A > 0)
            {
                count++;
            }
        }
    }

    AssertTrue(count > 0, "Tray icon should contain visible pixels.");
}

sealed class BitmapFrameSet : IDisposable
{
    public BitmapFrameSet(System.Drawing.Bitmap[] frames)
    {
        Frames = frames;
    }

    public System.Drawing.Bitmap[] Frames { get; }

    public void Dispose()
    {
        foreach (var frame in Frames)
        {
            frame.Dispose();
        }
    }
}

internal static class WindowsTestMessages
{
    // The test only sends messages to the window it owns on its STA thread.
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
}
