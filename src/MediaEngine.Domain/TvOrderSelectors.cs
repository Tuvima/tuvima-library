using System.Text.Json.Nodes;

namespace MediaEngine.Domain;

/// <summary>Allow only known order names and opaque IDs in show-level sidecars and provider paths.</summary>
public static class TvOrderSelectors
{
    public static IReadOnlyList<string> TvdbTypes { get; } =
        ["default", "official", "dvd", "absolute", "alternate", "regional", "altdvd", "alttwo"];

    public static string? ResolveType(JsonNode? season)
    {
        var type = season?["type"];
        var selectors = type is JsonObject
            ? new[] { type["type"]?.ToString(), type["name"]?.ToString() }
            : [type?.ToString()];
        foreach (var selector in selectors)
        {
            var normalized = selector?.Trim().ToLowerInvariant();
            if (normalized is not null && TvdbTypes.Contains(normalized))
            {
                return normalized;
            }
        }
        var id = type is JsonObject ? type["id"]?.ToString() : null;
        return id switch { "1" => "official", "2" => "dvd", "3" => "absolute", _ => null };
    }

    public static bool MatchesOrder(JsonNode? season, JsonNode? show, string order)
    {
        if (order != "default")
        {
            return ResolveType(season) == order;
        }

        var type = season?["type"];
        var typeId = type is JsonObject ? type["id"]?.ToString() : type?.ToString();
        var defaultType = show?["defaultSeasonType"];
        var defaultId = defaultType is JsonObject ? defaultType["id"]?.ToString() : defaultType?.ToString();
        return string.IsNullOrWhiteSpace(defaultId) || typeId == defaultId;
    }

    public static bool IsEpisodeGroupId(string? value) =>
        value is { Length: > 0 and <= 64 } && value.All(char.IsAsciiLetterOrDigit);
}
