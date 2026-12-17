using System.Runtime.InteropServices;
using System.Windows.Interop;
using ScreenTime.Services;

namespace ScreenTime.Core;

/// <summary>Routes power broadcasts and lock events for the session that owns the application's window.</summary>
internal sealed class WindowsUsageSignals : IDisposable
{
    private const int WmPowerBroadcast = 0x0218;
    private const int WmWtsSessionChange = 0x02B1;
    private const int NotifyForThisSession = 0;
    private readonly HwndSource _source;
    private readonly Action<UsageBlock, bool> _update;
    private readonly bool _registered;

    public WindowsUsageSignals(HwndSource source, Action<UsageBlock, bool> update)
    {
        _source = source;
        _update = update;
        _source.AddHook(OnMessage);
        _registered = WTSRegisterSessionNotification(source.Handle, NotifyForThisSession);
        if (!_registered)
        {
            AppLogger.Log(new System.ComponentModel.Win32Exception(), "Registering usage session notifications failed");
        }
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Never infer presence from a resume broadcast. UsageSession waits for fresh input after the final blocker clears.
        if (message == WmPowerBroadcast)
        {
            switch (wParam.ToInt32())
            {
                case 0x0004: // PBT_APMSUSPEND
                    _update(UsageBlock.Suspended, true);
                    break;
                case 0x0007: // PBT_APMRESUMESUSPEND
                case 0x0012: // PBT_APMRESUMEAUTOMATIC
                    _update(UsageBlock.Suspended, false);
                    break;
            }
        }
        else if (message == WmWtsSessionChange)
        {
            switch (wParam.ToInt32())
            {
                case 0x1: // WTS_CONSOLE_CONNECT
                case 0x3: // WTS_REMOTE_CONNECT
                    _update(UsageBlock.Disconnected, false);
                    break;
                case 0x2: // WTS_CONSOLE_DISCONNECT
                case 0x4: // WTS_REMOTE_DISCONNECT
                    _update(UsageBlock.Disconnected, true);
                    break;
                case 0x7: // WTS_SESSION_LOCK
                    _update(UsageBlock.Locked, true);
                    break;
                case 0x8: // WTS_SESSION_UNLOCK
                    _update(UsageBlock.Locked, false);
                    break;
            }
        }
        return 0;
    }

    public void Dispose()
    {
        if (_registered)
        {
            WTSUnRegisterSessionNotification(_source.Handle);
        }
        _source.RemoveHook(OnMessage);
    }

    // Register only this window's session to keep another user's activity out of the timer.
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(nint window, int flags);

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(nint window);
}
