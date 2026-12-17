using ScreenTime.Models;

namespace ScreenTime.Core;

public sealed class ReminderDueEventArgs : EventArgs
{
    public ReminderDueEventArgs(DailyUsage usage, int thresholdSeconds, ForegroundAppInfo? currentApp)
    {
        Usage = usage;
        ThresholdSeconds = thresholdSeconds;
        // The daily object remains live while the overlay is displayed. Capture the value at delivery.
        ContinuousActiveSeconds = usage.ContinuousActiveSeconds;
        CurrentApp = currentApp;
    }

    public DailyUsage Usage { get; }
    public int ThresholdSeconds { get; }
    public int ContinuousActiveSeconds { get; }
    public ForegroundAppInfo? CurrentApp { get; }
}
