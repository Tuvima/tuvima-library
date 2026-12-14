using System.Text.Json.Nodes;
using MediaEngine.Domain;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Adapters;

internal static class ComicAppearances
{
    // Comic Vine's volume and issue records can both mention characters. Only an issue
    // response with its own number and volume can attest to an appearance in this file.
    internal static IReadOnlyList<ProviderClaim> AddToIssue(IReadOnlyList<ProviderClaim> claims, JsonNode result)
    {
        if (result is not JsonObject issue || issue["character_credits"] is not JsonArray credits
            || string.IsNullOrWhiteSpace(issue["issue_number"]?.ToString())
            || issue["volume"] is not JsonObject volume || !PositiveId(volume["id"], out _)
            || !PositiveId(issue["id"], out _))
        {
            return claims;
        }

        var output = claims.ToList();
        var seen = new HashSet<long>();
        foreach (var character in credits.OfType<JsonObject>())
        {
            // Explicitly limited references do not establish a story appearance.
            if (character["role"]?.ToString().Trim().ToLowerInvariant() is "cover" or "cover only"
                or "cover-only" or "mention" or "mentioned" or "uncertain")
            {
                continue;
            }

            if (character["name"] is not JsonValue label || !label.TryGetValue<string>(out var text)
                || text?.Trim() is not { Length: > 0 and <= 200 } name)
            {
                continue;
            }

            if (PositiveId(character["id"], out var id) && seen.Add(id))
            {
                output.Add(new ProviderClaim(MetadataFieldConstants.ComicCharacterId, $"{id}|{name}", 0.9));
            }

            if (!output.Any(c => c.Key == "characters" && c.Value == name))
            {
                output.Add(new ProviderClaim("characters", name, 0.82));
            }
        }
        return output;
    }

    internal static bool NeedsCredits(JsonNode result) =>
        result is JsonObject issue && PositiveId(issue["id"], out _)
            && issue["volume"] is JsonObject volume && PositiveId(volume["id"], out _)
            && !string.IsNullOrWhiteSpace(issue["issue_number"]?.ToString())
            && (issue["person_credits"] is not JsonArray || issue["character_credits"] is not JsonArray);

    internal static bool SameIssue(JsonNode result, JsonObject detail) =>
        result is JsonObject issue && PositiveId(issue["id"], out var id)
            && PositiveId(detail["id"], out var returned) && id == returned
            && issue["volume"] is JsonObject volume && PositiveId(volume["id"], out var parent)
            && detail["volume"] is JsonObject returnedVolume && PositiveId(returnedVolume["id"], out var actual)
            && parent == actual && !string.IsNullOrWhiteSpace(issue["issue_number"]?.ToString())
            && issue["issue_number"]?.ToString().Trim() == detail["issue_number"]?.ToString().Trim();

    private static bool PositiveId(JsonNode? node, out long id) =>
        long.TryParse(node?.ToString(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out id) && id > 0;
}
