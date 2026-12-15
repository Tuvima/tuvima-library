using System.Globalization;
using System.Text.Json.Nodes;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Adapters;

/// <summary>Audnexus only answers for a specific ASIN in one of the documented marketplaces.</summary>
internal static class AudnexusEdition
{
    internal static string? Market(string? country) => country?.Trim().ToLowerInvariant() switch
    {
        "gb" or "uk" => "uk",
        "au" or "ca" or "de" or "es" or "fr" or "in" or "it" or "jp" or "us" => country.Trim().ToLowerInvariant(),
        _ => null,
    };

    internal static bool CanAsk(ProviderLookupRequest request) =>
        request.MediaType == MediaType.Audiobooks && request.Asin is { Length: 10 } id &&
        id.All(char.IsAsciiLetterOrDigit) && Market(request.Country) is not null;

    internal static bool Matches(ProviderLookupRequest request, JsonNode item)
    {
        if (!CanAsk(request) || item is not JsonObject book ||
            !string.Equals(book["asin"]?.ToString(), request.Asin, StringComparison.OrdinalIgnoreCase) ||
            Market(book["region"]?.ToString()) != Market(request.Country) ||
            string.IsNullOrWhiteSpace(book["title"]?.ToString()))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(request.Narrator) &&
            book["narrators"] is JsonArray { Count: > 0 } narrators &&
            !narrators.OfType<JsonObject>().Any(person =>
                string.Equals(person["name"]?.ToString()?.Trim(), request.Narrator.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (request.FileLanguage is { Length: > 0 } language && book["language"]?.ToString() is { Length: > 0 } spoken)
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(language);
                if (!new[] { culture.TwoLetterISOLanguageName, culture.ThreeLetterISOLanguageName,
                    culture.EnglishName.Split(" (")[0], language }.Contains(spoken, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch (CultureNotFoundException) { return false; }
        }

        if (request.Hints?.TryGetValue("abridgement", out var edition) == true && book["formatType"] is { } format
            && !string.Equals(edition, format.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // A single part's length cannot disprove the duration of a whole narration.
        if (double.TryParse(request.Hints?.GetValueOrDefault("edition_duration_seconds"), CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0 && double.TryParse(book["runtimeLengthMin"]?.ToString(), CultureInfo.InvariantCulture, out var minutes)
            && minutes > 0 && Math.Abs(minutes * 60 - seconds) > Math.Max(120, seconds * 0.03))
        {
            return false;
        }
        return true;
    }
}
