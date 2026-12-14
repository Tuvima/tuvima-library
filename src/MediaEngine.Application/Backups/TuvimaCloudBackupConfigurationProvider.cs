using System.Text.Json;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Backups;

/// <summary>
/// Supplies the Tuvima Cloud backup settings from <c>config/tuvima_cloud_backup.json</c>, re-read when the file changes. A missing or broken
/// file falls back to the built-in values (store off, proposed limits), so a fresh install never reaches for storage that does not exist.
/// </summary>
public sealed class TuvimaCloudBackupConfigurationProvider
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<string?> _configDirectory;
    private readonly object _gate = new();
    private TuvimaCloudBackupConfiguration _current = new();
    private DateTime _loadedWriteTimeUtc = DateTime.MinValue;
    private string? _loadedPath;

    public TuvimaCloudBackupConfigurationProvider(IConfigurationLoader loader)
        : this(() => loader.ConfigDirectoryPath)
    {
    }

    public TuvimaCloudBackupConfigurationProvider(Func<string?> configDirectory) => _configDirectory = configDirectory;

    public TuvimaCloudBackupConfiguration Current
    {
        get
        {
            var directory = _configDirectory();
            var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "tuvima_cloud_backup.json");
            var writeTime = path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            lock (_gate)
            {
                if (path == _loadedPath && writeTime == _loadedWriteTimeUtc)
                {
                    return _current;
                }

                _current = Load(path, writeTime);
                _loadedPath = path;
                _loadedWriteTimeUtc = writeTime;
                return _current;
            }
        }
    }

    private static TuvimaCloudBackupConfiguration Load(string? path, DateTime writeTime)
    {
        if (path is null || writeTime == DateTime.MinValue)
        {
            return new TuvimaCloudBackupConfiguration();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<TuvimaCloudBackupConfiguration>(File.ReadAllText(path), Json);
            return loaded is not null && IsUsable(loaded) ? loaded : new TuvimaCloudBackupConfiguration();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"config/tuvima_cloud_backup.json could not be read ({ex.GetType().Name}); using the built-in values.");
            return new TuvimaCloudBackupConfiguration();
        }
    }

    private static bool IsUsable(TuvimaCloudBackupConfiguration value) =>
        value.KeepLast is >= 1 and <= 50
        && value.MaxBackupBytes > 0
        && value.MaxAccountBytes >= value.MaxBackupBytes
        && value.EveryDays is >= 1 and <= 365
        && value.RetryAfterHours is >= 1 and <= 24 * 30
        && value.RestoreRetryBaseSeconds is >= 1 and <= 3600
        && value.RestoreRetryMaxSeconds >= value.RestoreRetryBaseSeconds && value.RestoreRetryMaxSeconds <= 24 * 3600;
}
