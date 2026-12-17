namespace ScreenTime.Storage;

public static class AtomicFileWriter
{
    // Windows can reject replacement while a JSON reader has the file open.
    // Use a bounded number of gates so the set of tracked dates cannot grow these locks.
    private static readonly SemaphoreSlim[] FileGates =
        Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        var gate = GetGate(path);
        await gate.WaitAsync(cancellationToken);
        try
        {
            await using var stream = File.OpenRead(path);
            return await System.Text.Json.JsonSerializer.DeserializeAsync<T>(stream, JsonOptions.Default, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public static async Task WriteTextAsync(string path, string content, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var gate = GetGate(path);
        try
        {
            await File.WriteAllTextAsync(tempPath, content, cancellationToken);

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    await gate.WaitAsync(cancellationToken);
                    try
                    {
                        // Commit the complete file and honor cancellation before the replacement starts.
                        cancellationToken.ThrowIfCancellationRequested();
                        File.Move(tempPath, path, overwrite: true);
                    }
                    finally
                    {
                        gate.Release();
                    }
                    return;
                }
                catch (IOException) when (attempt < 3)
                {
                    await Task.Delay(75 * attempt, cancellationToken);
                }
                catch (UnauthorizedAccessException) when (attempt < 3)
                {
                    await Task.Delay(75 * attempt, cancellationToken);
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // A stale temp file is less harmful than crashing during cleanup.
            }
        }
    }

    // Canonicalize relative paths and Windows casing so callers address the same gate.
    private static SemaphoreSlim GetGate(string path) =>
        FileGates[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(path)) % (uint)FileGates.Length];
}
