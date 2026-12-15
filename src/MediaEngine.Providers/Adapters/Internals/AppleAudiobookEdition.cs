using System.Text.Json.Nodes;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Workers.WikidataBridge;

namespace MediaEngine.Providers.Adapters;

/// <summary>Apple's audiobook storefront mixes recordings in multiple languages, often without a language field.</summary>
internal static class AppleAudiobookEdition
{
    // Null means conflicting evidence. Otherwise use this only to break title and author ties.
    internal static int? Preference(JsonObject item, ProviderLookupRequest request)
    {
        var expected = LanguageCodeNormalizer.ToIso6391(request.FileLanguage)
            ?? LanguageCodeNormalizer.ToIso6391(request.Language);
        var spoken = LanguageCodeNormalizer.ToIso6391(
            (item["language"] ?? item["languageCode"] ?? item["language_code"])?.ToString());
        var prose = DescriptionLanguage(item["description"]?.ToString());
        if (expected is not null && ((spoken is not null && spoken != expected)
            || (prose is not null && prose != expected)))
            return null;

        var score = spoken is not null ? 4 : prose is not null ? 2 : 0;
        var format = request.Hints?.GetValueOrDefault("abridgement") ?? request.Title;
        var title = (item["collectionName"] ?? item["trackName"])?.ToString();
        if (Abridged(title) is { } offered && Abridged(format) is { } wanted)
        {
            if (wanted != offered) return null;
            score += 2;
        }

        if (!string.IsNullOrWhiteSpace(request.Narrator))
        {
            var names = Narrators(item["narrators"] ?? item["narrator"] ?? item["narratorName"]).ToList();
            if (names.Count > 0)
            {
                if (!names.Any(name => BookEvidence.ExactTitle(request.Narrator, name)))
                    return null;
                score += 8;
            }
        }

        if (ResultTextRules.ExtractYear(request.Year) is { } year
            && ResultTextRules.ExtractYear(item["releaseDate"]?.ToString()) == year)
            score++;
        return score;
    }

    private static bool? Abridged(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "abridged" => true,
        "unabridged" => false,
        { } title when title.EndsWith("(abridged)") || title.EndsWith("[abridged]") => true,
        { } title when title.EndsWith("(unabridged)") || title.EndsWith("[unabridged]") => false,
        _ => null,
    };

    private static IEnumerable<string> Narrators(JsonNode? node)
    {
        if (node is JsonArray array)
            return array.SelectMany(Narrators);
        var name = node is JsonObject person ? person["name"]?.ToString() : node?.ToString();
        return string.IsNullOrWhiteSpace(name) ? [] : [name];
    }

    // Conservative evidence for unlabelled editions. Require several distinct function words
    // and a clear lead. Names, short blurbs and ambiguous or unsupported languages abstain.
    private static readonly (string Code, string[] Words)[] Markers =
    [
        ("en", ["the", "and", "that", "with", "his", "her", "from", "for", "this", "what", "when", "he", "she", "of", "to", "is"]),
        ("it", ["che", "gli", "non", "una", "della", "del", "suo", "nel", "dove", "chi", "per", "il", "dei", "con", "di", "si"]),
        ("es", ["que", "los", "las", "una", "del", "para", "por", "con", "como", "pero", "sus", "su", "cuando", "el", "en", "es"]),
        ("fr", ["les", "des", "une", "dans", "est", "pour", "avec", "sur", "mais", "son", "qui", "elle", "aux", "du", "le", "et"]),
        ("de", ["der", "die", "das", "und", "eine", "einem", "einen", "von", "mit", "nicht", "fur", "uber", "ist", "sich", "den", "auf"]),
        ("pt", ["que", "uma", "nao", "dos", "das", "por", "para", "com", "seu", "sua", "quando", "ele", "ela", "um", "os", "em"]),
    ];

    private static string? DescriptionLanguage(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        var sample = description[..Math.Min(description.Length, 4096)];
        var words = ResultTextRules.NormalizeEquivalentText(sample).Split(' ').ToHashSet(StringComparer.Ordinal);
        var scores = Markers.Select(m => (m.Code, Hits: m.Words.Count(words.Contains)))
            .OrderByDescending(m => m.Hits).Take(2).ToArray();
        return scores[0].Hits >= 5 && scores[0].Hits >= scores[1].Hits + 3 ? scores[0].Code : null;
    }
}
