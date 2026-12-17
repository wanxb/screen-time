using ScreenTime.Models;

namespace ScreenTime.Core;

public sealed class UsageSnapshot
{
    public required DailyUsage TodayUsage { get; init; }
    public ForegroundAppInfo? CurrentApp { get; init; }
    public bool IsActive { get; init; }
    public bool IsPaused { get; init; }
    // The dashboard and scheduler use the same progress calculation, including deferred reminders.
    public bool IsOnBreak { get; init; }
    public int RemainingSeconds { get; init; }
    public bool CanRemind { get; init; }
    public TimeSpan IdleTime { get; init; }
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;
}
