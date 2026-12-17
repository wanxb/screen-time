using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenTime.Services;

namespace ScreenTime.Storage;

/// <summary>Copies validated reminder media into the application's dedicated local media directory.</summary>
internal sealed class ReminderMediaStore(AppDataPaths paths)
{
    public const int MinSizePercent = 25;
    public const int MaxSizePercent = 75;
    private const int MaxImageDimension = 4096;
    private const long MaxImageBytes = 10 * 1024 * 1024;
    private const long MaxVideoBytes = 50 * 1024 * 1024;
    public string DirectoryPath => paths.ReminderMediaDirectory;

    public string? Resolve(string? fileName)
    {
        var path = GetManagedPath(fileName);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            // A missing file or a redirected filesystem entry must fall back to the built-in reminder.
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<string> ImportAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!IsSupported(extension))
        {
            throw new InvalidDataException("请选择 PNG、JPG、GIF 图片或 MP4 短视频。");
        }

        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);
        if (source.Length == 0 || source.Length > (extension == ".mp4" ? MaxVideoBytes : MaxImageBytes))
        {
            throw new InvalidDataException("文件不能为空，图片最大 10 MB，视频最大 50 MB。");
        }

        Directory.CreateDirectory(DirectoryPath);
        var name = $"{Guid.NewGuid():N}{extension}";
        var destination = Path.Combine(DirectoryPath, name);
        try
        {
            // Validate the private copy so an external edit can't change the file after validation.
            await using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 81920, useAsync: true))
            {
                await source.CopyToAsync(target, cancellationToken);
            }

            if (extension == ".mp4")
            {
                await ValidateVideoAsync(destination, cancellationToken);
            }
            else
            {
                await Task.Run(() => ValidateImage(destination, extension), cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return name;
        }
        catch
        {
            Delete(name);
            throw;
        }
    }

    public void Delete(string? fileName)
    {
        var path = GetManagedPath(fileName);
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Log(ex, "Unable to remove old reminder media");
        }
    }

    private string? GetManagedPath(string? fileName)
    {
        // Only application-generated names are valid. Never resolve a user-supplied path from settings.
        if (string.IsNullOrWhiteSpace(fileName) || !IsSupported(Path.GetExtension(fileName))
            || !Guid.TryParseExact(fileName.AsSpan(0, fileName.LastIndexOf('.')), "N", out _))
        {
            return null;
        }
        return Path.Combine(DirectoryPath, fileName);
    }

    private static bool IsSupported(string extension) => extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".mp4";

    private static void ValidateImage(string path, string extension)
    {
        using var file = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var formatMatches = extension switch
        {
            ".png" => decoder is PngBitmapDecoder,
            ".jpg" or ".jpeg" => decoder is JpegBitmapDecoder,
            ".gif" => decoder is GifBitmapDecoder,
            _ => false
        };
        if (!formatMatches || decoder.Frames.Count == 0)
        {
            throw new InvalidDataException("图片内容与扩展名不匹配。");
        }
        if (decoder.Frames.Any(frame => frame.PixelWidth > MaxImageDimension || frame.PixelHeight > MaxImageDimension))
        {
            throw new InvalidDataException("图片宽度和高度均不可超过 4096 像素。");
        }
    }

    private static async Task ValidateVideoAsync(string path, CancellationToken cancellationToken)
    {
        // Require a local MP4 container before handing the file to the Windows media stack.
        using (var file = File.OpenRead(path))
        {
            var header = new byte[12];
            if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length
                || !header.AsSpan(4, 4).SequenceEqual("ftyp"u8))
            {
                throw new InvalidDataException("请选择有效的 MP4 短视频。");
            }
        }

        var player = new MediaPlayer { IsMuted = true, Volume = 0 };
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => opened.TrySetResult();
        player.MediaFailed += (_, _) => opened.TrySetException(new InvalidDataException("无法读取视频，请使用 H.264 编码的 MP4。"));
        try
        {
            player.Open(new Uri(path));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellationToken);
            var duration = player.NaturalDuration;
            if (!player.HasVideo || !duration.HasTimeSpan || duration.TimeSpan <= TimeSpan.Zero
                || duration.TimeSpan > TimeSpan.FromSeconds(30))
            {
                throw new InvalidDataException("请选择包含画面的 MP4，时长不可超过 30 秒。");
            }
            if (player.NaturalVideoWidth > MaxImageDimension || player.NaturalVideoHeight > MaxImageDimension)
            {
                throw new InvalidDataException("视频宽度和高度均不可超过 4096 像素。");
            }
        }
        catch (TimeoutException ex)
        {
            throw new InvalidDataException("视频读取超时，请使用 H.264 编码的 MP4。", ex);
        }
        finally
        {
            player.Close();
        }
    }
}
