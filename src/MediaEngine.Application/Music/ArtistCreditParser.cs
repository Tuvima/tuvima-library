using System.Text.RegularExpressions;

namespace MediaEngine.Application.Music;

/// <summary>
/// Reads who a song is credited to (spec music-similar-songs-and-radio D6). A song can carry several artists, as several entries of its artist
/// field or as one text such as "Daft Punk feat. Pharrell Williams &amp; Nile Rodgers". Names after "feat.", "ft." or "featuring" are featured;
/// every other name is a main artist. Band names that contain "&amp;", "and" or a comma ("Simon &amp; Garfunkel", "Earth, Wind &amp; Fire") are
/// never split in the main part; only a semicolon or a slash with spaces separates main artists written in one text, because those are never
/// part of a name.
/// </summary>
public static partial class ArtistCreditParser
{
    [GeneratedRegex(@"\s+(?:feat\.?|ft\.?|featuring)\s+|\s*[\(\[]\s*(?:feat\.?|ft\.?|featuring)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeatureMarker();

    [GeneratedRegex(@"\s*;\s*|\s+/\s+")]
    private static partial Regex MainSeparator();

    [GeneratedRegex(@"\s*;\s*|\s*,\s+|\s+&\s+|\s+and\s+|\s+\+\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeaturedSeparator();

    /// <summary>The credits of one artist field: every entry is read in turn, and a name is listed once (its first role wins).</summary>
    public static IReadOnlyList<ArtistCredit> Parse(IEnumerable<string?> artistEntries)
    {
        var credits = new List<ArtistCredit>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in artistEntries)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                continue;
            }

            var marker = FeatureMarker().Match(entry);
            var mainText = marker.Success ? entry[..marker.Index] : entry;
            var featuredText = marker.Success ? entry[(marker.Index + marker.Length)..].TrimEnd(')', ']', ' ') : string.Empty;

            foreach (var name in MainSeparator().Split(mainText))
            {
                Add(credits, seen, name, ArtistCreditRole.Main);
            }

            foreach (var name in FeaturedSeparator().Split(featuredText))
            {
                Add(credits, seen, name, ArtistCreditRole.Featured);
            }
        }

        return credits;
    }

    /// <summary>The credits of one text.</summary>
    public static IReadOnlyList<ArtistCredit> Parse(string? artistText) => Parse([artistText]);

    /// <summary>
    /// The credit line a person reads: "Artist", "Artist &amp; Artist", "A, B &amp; C" and "Artist feat. Artist". Empty when nobody is credited.
    /// </summary>
    public static string FormatDisplay(IReadOnlyList<ArtistCredit> credits)
    {
        var main = credits.Where(credit => credit.Role == ArtistCreditRole.Main).Select(credit => credit.Name).ToList();
        var featured = credits.Where(credit => credit.Role == ArtistCreditRole.Featured).Select(credit => credit.Name).ToList();
        if (main.Count == 0 && featured.Count > 0)
        {
            return JoinNames(featured);
        }

        var line = JoinNames(main);
        return featured.Count == 0 ? line : $"{line} feat. {JoinNames(featured)}";
    }

    /// <summary>Every credited name, main artists first, with no role.</summary>
    public static IReadOnlyList<string> Names(IReadOnlyList<ArtistCredit> credits) =>
        [.. credits.OrderBy(credit => credit.Role).Select(credit => credit.Name)];

    private static string JoinNames(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        2 => $"{names[0]} & {names[1]}",
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} & {names[^1]}",
    };

    private static void Add(List<ArtistCredit> credits, HashSet<string> seen, string name, ArtistCreditRole role)
    {
        var trimmed = name.Trim();
        if (trimmed.Length > 0 && seen.Add(trimmed))
        {
            credits.Add(new ArtistCredit(trimmed, role));
        }
    }
}
