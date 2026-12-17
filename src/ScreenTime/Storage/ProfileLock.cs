namespace ScreenTime.Storage;

internal static class ProfileLock
{
    /// <summary>Grants exclusive ownership of one profile until its stream is disposed or the process exits.</summary>
    public static FileStream? TryAcquire(AppDataPaths paths)
    {
        Directory.CreateDirectory(paths.BaseDirectory);
        try
        {
            // The open handle provides ownership across processes. The marker can remain after shutdown.
            return new FileStream(Path.Combine(paths.BaseDirectory, ".screen-time.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) == 32) // ERROR_SHARING_VIOLATION
        {
            return null;
        }
    }
}
