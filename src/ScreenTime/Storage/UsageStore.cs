using System.Text.Json;
using ScreenTime.Models;

namespace ScreenTime.Storage;

public sealed class UsageStore
{
    private readonly AppDataPaths _paths;

    public UsageStore(AppDataPaths paths)
    {
        _paths = paths;
    }

    public Task<DailyUsage> LoadTodayAsync(CancellationToken cancellationToken = default)
    {
        return LoadAsync(DateOnly.FromDateTime(DateTime.Now), cancellationToken);
    }

    public async Task<DailyUsage> LoadAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        _paths.EnsureCreated();
        var file = _paths.GetUsageFile(date);

        if (!File.Exists(file))
        {
            var usage = new DailyUsage { Date = date };
            await SaveAsync(usage, cancellationToken);
            return usage;
        }

        try
        {
            return await ReadDayAsync(file, date, cancellationToken);
        }
        catch (JsonException)
        {
            File.Copy(file, $"{file}.corrupt", overwrite: true);
            var usage = new DailyUsage { Date = date };
            await SaveAsync(usage, cancellationToken);
            return usage;
        }
    }

    public async Task<DailyUsage> LoadExistingOrEmptyAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        _paths.EnsureCreated();
        var file = _paths.GetUsageFile(date);

        if (!File.Exists(file))
        {
            return new DailyUsage { Date = date };
        }

        try
        {
            return await ReadDayAsync(file, date, cancellationToken);
        }
        catch (JsonException)
        {
            return new DailyUsage { Date = date };
        }
    }

    private static async Task<DailyUsage> ReadDayAsync(string file, DateOnly date, CancellationToken cancellationToken)
    {
        var usage = await AtomicFileWriter.ReadJsonAsync<DailyUsage>(file, cancellationToken) ?? new DailyUsage();
        // The requested file owns the date. Restore collection invariants for older or edited profiles.
        usage.Date = date;
        usage.HourlyCategorySeconds ??= [];
        usage.Reminders ??= [];
        var apps = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);
        if (usage.Apps is not null)
        {
            foreach (var (key, app) in usage.Apps)
            {
                if (app is null)
                {
                    continue;
                }
                if (apps.TryGetValue(key, out var previous))
                {
                    // Earlier case-sensitive loads could create two rows for one executable.
                    var latest = app.LastUsedAt > previous.LastUsedAt ? app : previous;
                    latest.ActiveSeconds = app.ActiveSeconds + previous.ActiveSeconds;
                    latest.FirstUsedAt = app.FirstUsedAt < previous.FirstUsedAt ? app.FirstUsedAt : previous.FirstUsedAt;
                    apps[key] = latest;
                }
                else
                {
                    apps.Add(key, app);
                }
            }
        }
        usage.Apps = apps;
        return usage;
    }

    public Task SaveAsync(DailyUsage usage, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(usage, JsonOptions.Default);
        return AtomicFileWriter.WriteTextAsync(_paths.GetUsageFile(usage.Date), json, cancellationToken);
    }
}
