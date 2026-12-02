using System.Text.Json;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.SmallExtras;

/// <summary>
/// Supplies the small extras' settings from <c>config/small-extras.json</c>, re-read when the file changes, so a value can be tuned without
/// a rebuild or a restart. A missing or broken file, or a value out of range, falls back to the built-in values.
/// </summary>
public sealed class SmallExtrasConfigurationProvider
{
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<string?> _configDirectory;
    private readonly object _gate = new();
    private SmallExtrasConfiguration _current = new();
    private DateTime _loadedWriteTimeUtc = DateTime.MinValue;
    private string? _loadedPath;

    public SmallExtrasConfigurationProvider(IConfigurationLoader loader)
        : this(() => loader.ConfigDirectoryPath)
    {
    }

    public SmallExtrasConfigurationProvider(Func<string?> configDirectory) => _configDirectory = configDirectory;

    public SmallExtrasConfiguration Current
    {
        get
        {
            var directory = _configDirectory();
            var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "small-extras.json");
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

    private static SmallExtrasConfiguration Load(string? path, DateTime writeTime)
    {
        if (path is null || writeTime == DateTime.MinValue)
        {
            return new SmallExtrasConfiguration();
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<SmallExtrasConfiguration>(File.ReadAllText(path), Json);
            return loaded is not null && IsUsable(loaded) ? loaded : new SmallExtrasConfiguration();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken file never stops the extras from working: the built-in values apply until it is fixed.
            System.Diagnostics.Trace.TraceWarning($"config/small-extras.json could not be read ({ex.GetType().Name}); using the built-in values.");
            return new SmallExtrasConfiguration();
        }
    }

    private static bool IsUsable(SmallExtrasConfiguration configuration) =>
        configuration.HouseholdMessage is { RetentionDays: >= 1 and <= 365, MaxLength: >= 20 and <= 2000 }
        && configuration.ThemeMusic is { FileNames.Count: > 0, Extensions.Count: > 0, Volume: >= 0 and <= 1 }
        && configuration.WeeklyDigest is { CardVisibleDays: >= 1 and <= 7, Hour: >= 0 and <= 23, KeepDays: >= 7 and <= 365 }
        && TryParseDay(configuration.WeeklyDigest.Day, out _);

    /// <summary>The day of the week a name stands for (monday to sunday, any case).</summary>
    public static bool TryParseDay(string? name, out DayOfWeek day)
    {
        if (Enum.TryParse(name?.Trim(), ignoreCase: true, out day) && Enum.IsDefined(day) && name!.Trim().Any(char.IsLetter))
        {
            return true;
        }

        day = DayOfWeek.Monday;
        return false;
    }
}
