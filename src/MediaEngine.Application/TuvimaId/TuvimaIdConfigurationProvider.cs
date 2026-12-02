using System.Text.Json;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// Supplies Tuvima ID's address and client id from <c>config/tuvima-id.json</c>, re-read when the file changes. A missing or broken file means
/// the feature is off: the built-in issuer is empty, so nothing is ever sent to Tuvima.
/// </summary>
public sealed class TuvimaIdConfigurationProvider
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<string?> _configDirectory;
    private readonly object _gate = new();
    private TuvimaIdConfiguration _current = new();
    private DateTime _loadedWriteTimeUtc = DateTime.MinValue;
    private string? _loadedPath;

    public TuvimaIdConfigurationProvider(IConfigurationLoader loader)
        : this(() => loader.ConfigDirectoryPath)
    {
    }

    public TuvimaIdConfigurationProvider(Func<string?> configDirectory) => _configDirectory = configDirectory;

    public TuvimaIdConfiguration Current
    {
        get
        {
            var directory = _configDirectory();
            var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "tuvima-id.json");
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

    private static TuvimaIdConfiguration Load(string? path, DateTime writeTime)
    {
        if (path is null || writeTime == DateTime.MinValue)
        {
            return new TuvimaIdConfiguration();
        }

        try
        {
            return JsonSerializer.Deserialize<TuvimaIdConfiguration>(File.ReadAllText(path), Json) ?? new TuvimaIdConfiguration();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken file switches the feature off (no address, nothing sent) until it is fixed.
            System.Diagnostics.Trace.TraceWarning($"config/tuvima-id.json could not be read ({ex.GetType().Name}); Tuvima ID stays off.");
            return new TuvimaIdConfiguration();
        }
    }
}
