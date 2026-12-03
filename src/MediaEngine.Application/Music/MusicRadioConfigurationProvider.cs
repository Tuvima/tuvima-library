using System.Text.Json;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Music;

/// <summary>
/// Supplies similar songs and radio settings from <c>config/music-radio.json</c>, re-read when the file changes, so a value can be tuned without
/// a rebuild or a restart. A missing or broken file, or a value out of range, falls back to the built-in values.
/// </summary>
public sealed class MusicRadioConfigurationProvider
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<string?> _configDirectory;
    private readonly object _gate = new();
    private MusicRadioConfiguration _current = new();
    private DateTime _loadedWriteTimeUtc = DateTime.MinValue;
    private string? _loadedPath;

    public MusicRadioConfigurationProvider(IConfigurationLoader loader)
        : this(() => loader.ConfigDirectoryPath)
    {
    }

    public MusicRadioConfigurationProvider(Func<string?> configDirectory) => _configDirectory = configDirectory;

    public MusicRadioConfiguration Current
    {
        get
        {
            var directory = _configDirectory();
            var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "music-radio.json");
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

    private static MusicRadioConfiguration Load(string? path, DateTime writeTime)
    {
        if (path is null || writeTime == DateTime.MinValue)
        {
            return new MusicRadioConfiguration();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<MusicRadioConfiguration>(File.ReadAllText(path), Json);
            return loaded is not null && IsUsable(loaded) ? loaded : new MusicRadioConfiguration();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken file never stops the extras from working: the built-in values apply until it is fixed.
            System.Diagnostics.Trace.TraceWarning($"config/music-radio.json could not be read ({ex.GetType().Name}); using the built-in values.");
            return new MusicRadioConfiguration();
        }
    }

    private static bool IsUsable(MusicRadioConfiguration configuration) =>
        configuration.Similarity is { MinimumScore: >= 0 and <= 1, SoundWeight: >= 0 and <= 1 } similarity
        && similarity.Weights is { Genre: >= 0, Mood: >= 0, Artist: >= 0, Era: >= 0, Album: >= 0, Total: > 0 }
        && configuration.Analysis is { BatchSize: >= 1 and <= 500, PauseSeconds: >= 0 and <= 3600, ListeningPauseSeconds: >= 0 and <= 7200, IdleMinutes: >= 1 and <= 1440 }
        && configuration.Radio is { BatchSize: >= 1 and <= 50, SessionHours: >= 1 and <= 168, MaxSessions: >= 1 and <= 5000, NeverRepeatLast: >= 0 and <= 500 }
        && configuration.InternetRadio is { DirectoryUrls.Count: > 0, SearchLimit: >= 1 and <= 200, TimeoutSeconds: >= 1 and <= 120 }
        && configuration.InternetRadio.DirectoryUrls.All(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps);
}
