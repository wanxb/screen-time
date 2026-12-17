namespace ScreenTime.Core;

internal sealed class IdleDetector
{
    // Match the uptime clock used by LASTINPUTINFO and include time spent asleep.
    public static long Now => NativeMethods.GetTickCount64();

    public long? GetLastInputAt(long now)
    {
        var info = new NativeMethods.LastInputInfo
        {
            CbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.LastInputInfo>()
        };

        if (!NativeMethods.GetLastInputInfo(ref info))
        {
            return null;
        }

        // The native input timestamp wraps at 32 bits. Reject samples taken after the supplied poll time.
        var elapsedMilliseconds = unchecked((uint)now - info.DwTime);
        return elapsedMilliseconds <= now ? now - elapsedMilliseconds : null;
    }
}
