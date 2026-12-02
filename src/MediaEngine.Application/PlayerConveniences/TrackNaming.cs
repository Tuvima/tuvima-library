using System.Globalization;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>
/// The plain words for audio and subtitle tracks (spec player-conveniences D6): language, channel layout and role, from the file
/// ("English, 5.1, Commentary"). The Engine serves these words so every client shows the same ones.
/// </summary>
public static class TrackNaming
{
    private static readonly IReadOnlyDictionary<string, string> Languages = BuildLanguages();

    /// <summary>The plain English name of a language code (two or three letters, or already a name); null for unknown or undetermined.</summary>
    public static string? LanguageName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var key = code.Trim().ToLowerInvariant();
        if (key is "und" or "zxx" or "mul" or "unknown")
        {
            return null;
        }

        if (Languages.TryGetValue(key, out var name))
        {
            return name;
        }

        // Already a name ("English", "Japanese"): keep it, capitalised.
        return key.Length > 3 && key.All(char.IsLetter) ? char.ToUpper(key[0], CultureInfo.InvariantCulture) + key[1..] : null;
    }

    /// <summary>The name of a code or name in the table of known languages; null for anything else (a word that only looks like a language).</summary>
    public static string? KnownLanguageName(string? code) =>
        !string.IsNullOrWhiteSpace(code) && Languages.TryGetValue(code.Trim(), out var name) ? name : null;

    /// <summary>"Mono", "Stereo", "5.1", "7.1" or "N channels"; null when the file does not say.</summary>
    public static string? ChannelLayout(int? channels) => channels switch
    {
        null or <= 0 => null,
        1 => "Mono",
        2 => "Stereo",
        3 => "2.1",
        6 => "5.1",
        7 => "6.1",
        8 => "7.1",
        var other => $"{other} channels",
    };

    /// <summary>The role words of a track: <c>commentary</c> or <c>description</c>, or null for an ordinary track.</summary>
    public static string? RoleOf(string? title, bool commentaryFlag = false, bool descriptionFlag = false)
    {
        if (commentaryFlag || title?.Contains("commentary", StringComparison.OrdinalIgnoreCase) == true)
        {
            return "commentary";
        }

        return descriptionFlag
            || title?.Contains("audio description", StringComparison.OrdinalIgnoreCase) == true
            || title?.Contains("descriptive", StringComparison.OrdinalIgnoreCase) == true
            || title?.Contains("described", StringComparison.OrdinalIgnoreCase) == true
                ? "description"
                : null;
    }

    /// <summary>"English, 5.1, Commentary", or "Audio 2, Stereo" when the language is not known.</summary>
    public static string AudioName(string? language, int? channels, string? role, bool isExternal, int ordinal)
    {
        var parts = new List<string> { LanguageName(language) ?? $"Audio {ordinal + 1}" };
        if (ChannelLayout(channels) is { } layout)
        {
            parts.Add(layout);
        }

        if (RoleWords(role) is { } words)
        {
            parts.Add(words);
        }

        if (isExternal)
        {
            parts.Add("Separate file");
        }

        return string.Join(", ", parts);
    }

    /// <summary>"English", "English, Forced", "English, Hearing impaired" or "English, Picture".</summary>
    public static string SubtitleName(string? language, bool forced, bool hearingImpaired, bool isPicture, int ordinal)
    {
        var parts = new List<string> { LanguageName(language) ?? $"Subtitles {ordinal + 1}" };
        if (forced)
        {
            parts.Add("Forced");
        }

        if (hearingImpaired)
        {
            parts.Add("Hearing impaired");
        }

        if (isPicture)
        {
            parts.Add("Picture");
        }

        return string.Join(", ", parts);
    }

    private static string? RoleWords(string? role) => role switch
    {
        "commentary" => "Commentary",
        "description" => "Audio description",
        _ => null,
    };

    private static IReadOnlyDictionary<string, string> BuildLanguages()
    {
        // (name, every code that means it): two-letter, ISO 639-2 and the alternate bibliographic spelling.
        (string Name, string[] Codes)[] table =
        [
            ("English", ["en", "eng"]), ("Japanese", ["ja", "jpn"]), ("French", ["fr", "fre", "fra"]), ("German", ["de", "ger", "deu"]),
            ("Spanish", ["es", "spa"]), ("Italian", ["it", "ita"]), ("Portuguese", ["pt", "por"]), ("Russian", ["ru", "rus"]),
            ("Chinese", ["zh", "chi", "zho"]), ("Korean", ["ko", "kor"]), ("Dutch", ["nl", "dut", "nld"]), ("Swedish", ["sv", "swe"]),
            ("Danish", ["da", "dan"]), ("Norwegian", ["no", "nor", "nb", "nob"]), ("Finnish", ["fi", "fin"]), ("Polish", ["pl", "pol"]),
            ("Turkish", ["tr", "tur"]), ("Arabic", ["ar", "ara"]), ("Hebrew", ["he", "heb"]), ("Hindi", ["hi", "hin"]),
            ("Czech", ["cs", "cze", "ces"]), ("Greek", ["el", "gre", "ell"]), ("Hungarian", ["hu", "hun"]), ("Thai", ["th", "tha"]),
            ("Ukrainian", ["uk", "ukr"]), ("Vietnamese", ["vi", "vie"]), ("Indonesian", ["id", "ind"]), ("Romanian", ["ro", "rum", "ron"]),
        ];
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, codes) in table)
        {
            foreach (var code in codes)
            {
                map[code] = name;
            }

            map[name] = name;
        }

        return map;
    }
}
