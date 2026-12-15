using System.Globalization;

namespace MediaEngine.Domain.Services;

/// <summary>Match a sidecar to a file in the same directory, allowing only language and accessibility suffixes.</summary>
public static class LocalTrackFile
{
    public static IEnumerable<string> CandidateStems(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".vtt" or ".srt" or ".ass" or ".lrc" or ".txt"))
        {
            yield break;
        }

        var stem = path[..^extension.Length];
        yield return stem;
        if (extension is ".lrc" or ".txt")
        {
            yield break;
        }

        var languageFound = false;
        while (Path.GetExtension(stem) is { Length: > 1 } part)
        {
            if (!IsFlag(part[1..]))
            {
                if (languageFound || !IsLanguage(part[1..]))
                {
                    yield break;
                }

                languageFound = true;
            }
            stem = stem[..^part.Length];
            yield return stem;
        }
    }

    public static bool Matches(string sidecar, string media) =>
        CandidateStems(sidecar).Contains(Path.ChangeExtension(media, null),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static string Language(string path, string basename)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Length <= basename.Length)
        {
            return "und";
        }

        foreach (var part in name[(basename.Length + 1)..].Split('.'))
        {
            if (!IsFlag(part) && IsLanguage(part))
            {
                return part.ToLowerInvariant();
            }
        }
        return "und";
    }

    private static bool IsFlag(string part) =>
        part.ToLowerInvariant() is "forced" or "default" or "sdh" or "cc" or "hearing-impaired";

    private static readonly HashSet<string> LanguageCodes =
        CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .SelectMany(c => new[] { c.TwoLetterISOLanguageName, c.ThreeLetterISOLanguageName })
            .Concat(["und", "fre", "ger", "dut", "chi", "cze", "gre", "rum", "wel"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsLanguage(string part)
    {
        var tokens = part.Split('-');
        return tokens.Length <= 3 && tokens[0].Length is 2 or 3 && LanguageCodes.Contains(tokens[0])
            && tokens.Skip(1).All(token => token.Length is >= 2 and <= 4 && token.All(char.IsAsciiLetterOrDigit));
    }
}
