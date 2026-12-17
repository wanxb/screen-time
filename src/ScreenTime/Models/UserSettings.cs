namespace ScreenTime.Models;

public sealed class UserSettings
{
    public int Version { get; set; } = 1;
    public bool ReminderEnabled { get; set; } = true;
    public int ReminderIntervalMinutes { get; set; } = 45;
    public int BreakDurationMinutes { get; set; } = 3;
    public bool AllowCloseFullscreenReminder { get; set; } = false;
    public string ReminderCharacter { get; set; } = "cat";
    // Store the managed filename only. Tray character selection is independent of overlay media.
    public string? ReminderMediaFile { get; set; }
    public string? ReminderMediaName { get; set; }
    public int ReminderMediaSizePercent { get; set; } = 55;
    public ReminderMediaEntrance? ReminderMediaEntranceDirection { get; set; }
    // Older profiles only distinguish the right edge from the bottom-right corner.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReminderMediaFromRight { get; set; }
    public int IdleThresholdSeconds { get; set; } = 60;
    public double OverlayOpacity { get; set; } = 0.1;
    public bool LaunchAtStartup { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool TrayReminderAnimationEnabled { get; set; } = true;
    public string TrayReminderCpuDriver { get; set; } = "cpu_usage";
    public string ThemeMode { get; set; } = "system";
    public int AppCategoryRulesVersion { get; set; } = 1;
    public bool OpenBoardOnTrayClick { get; set; } = true;

    // A settings dialog can preview and persist edits before applying them to the live timer.
    internal UserSettings CreateDraft() => (UserSettings)MemberwiseClone();

    internal ReminderMediaEntrance GetReminderMediaEntrance() =>
        ReminderMediaEntranceDirection is { } direction && Enum.IsDefined(direction)
            ? direction
            : ReminderMediaFromRight ? ReminderMediaEntrance.Right : ReminderMediaEntrance.BottomRight;
}
