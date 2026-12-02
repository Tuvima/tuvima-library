using System.Text.Json.Nodes;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// The pure rules for reading TheTVDB season orders and numbers, moved out of <c>MetadataEndpoints.TvdbMatching.cs</c>
/// unchanged (health pass WP19) so services and connection points share one copy. Nothing here reads the data store or the network.
/// </summary>
internal static class TvdbShowOrderRules
{
    internal const string TvdbSeasonTypeKey = "tvdb_season_type";
    internal static readonly string[] SupportedTvdbSeasonTypes = ["default", "official", "dvd", "absolute"];

    internal static string? TvdbText(JsonNode? node, string key) =>
        string.IsNullOrWhiteSpace(node?[key]?.ToString()) ? null : node![key]!.ToString().Trim();

    internal static string? ResolveTvdbSeasonType(
        string? requested,
        IReadOnlyDictionary<string, string> seasonScopeValues,
        IReadOnlyDictionary<string, string> rootScopeValues,
        JsonNode? show)
    {
        var type = string.IsNullOrWhiteSpace(requested)
            ? rootScopeValues.GetValueOrDefault(TvdbSeasonTypeKey)
              ?? seasonScopeValues.GetValueOrDefault(TvdbSeasonTypeKey)
              ?? "default"
            : requested.Trim().ToLowerInvariant();
        if (!SupportedTvdbSeasonTypes.Contains(type, StringComparer.Ordinal))
        {
            return null;
        }
        return type == "default" || GetAvailableTvdbSeasonTypes(show).Contains(type, StringComparer.Ordinal)
            ? type : null;
    }

    internal static IReadOnlyList<string> GetAvailableTvdbSeasonTypes(JsonNode? show)
    {
        var available = new HashSet<string>(StringComparer.Ordinal) { "default" };
        foreach (var season in show?["seasons"]?.AsArray() ?? [])
        {
            var type = GetTvdbSeasonType(season);
            if (type is not null)
            {
                available.Add(type);
            }
        }
        return SupportedTvdbSeasonTypes.Where(available.Contains).ToList();
    }

    internal static bool IsTvdbSeasonInOrder(JsonNode? season, JsonNode? show, string seasonType)
    {
        if (string.Equals(seasonType, "default", StringComparison.Ordinal))
        {
            return IsDefaultTvdbSeason(season, show);
        }
        return string.Equals(GetTvdbSeasonType(season), seasonType, StringComparison.Ordinal);
    }

    internal static bool IsTvdbEpisodeInSeason(JsonNode? episode, JsonNode? season)
    {
        var episodeSeasonId = TvdbText(episode, "seasonId");
        var confirmedSeasonId = TvdbText(season, "id");
        if (!string.IsNullOrWhiteSpace(episodeSeasonId) && !string.IsNullOrWhiteSpace(confirmedSeasonId))
        {
            return string.Equals(episodeSeasonId, confirmedSeasonId, StringComparison.Ordinal);
        }

        return ParseTvdbNumber(TvdbText(episode, "seasonNumber")) is { } episodeSeason
            && ParseTvdbNumber(TvdbText(season, "number")) is { } confirmedSeason
            && episodeSeason == confirmedSeason;
    }

    internal static JsonNode? FindDefaultTvdbSeason(JsonNode? show, int ownedSeasonNumber) =>
        show?["seasons"]?.AsArray().FirstOrDefault(node =>
            IsTvdbSeasonInOrder(node, show, "default")
            && ParseTvdbNumber(TvdbText(node, "number")) == ownedSeasonNumber);

    internal static string? GetTvdbSeasonType(JsonNode? season)
    {
        var type = season?["type"];
        var value = type is JsonObject
            ? TvdbText(type, "name") ?? TvdbText(type, "type")
            : type?.ToString();
        if (!string.IsNullOrWhiteSpace(value))
        {
            var normalized = value.Trim().ToLowerInvariant();
            if (SupportedTvdbSeasonTypes.Contains(normalized, StringComparer.Ordinal))
            {
                return normalized;
            }
        }

        var id = type is JsonObject ? TvdbText(type, "id") : null;
        return id switch
        {
            "1" => "official",
            "2" => "dvd",
            "3" => "absolute",
            _ => null,
        };
    }

    internal static int? ParseTvdbNumber(string? value) => int.TryParse(value, out var number) ? number : null;
    internal static string SeasonLabel(int number) => number == 0 ? "Specials" : $"Season {number}";
    internal static int? ParseOwnedSeasonNumber(EditorScopeResolution scope)
    {
        var text = scope.ScopeId == "season" ? scope.DisplayTitle : scope.DisplaySubtitle;
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var match = System.Text.RegularExpressions.Regex.Match(text,
            @"\bSeason\s+(\d+)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? ParseTvdbNumber(match.Groups[1].Value) : null;
    }
    internal static bool IsDefaultTvdbSeason(JsonNode? season, JsonNode? show)
    {
        var type = season?["type"];
        var typeId = type is JsonObject ? TvdbText(type, "id") : type?.ToString();
        var defaultType = show?["defaultSeasonType"];
        var defaultId = defaultType is JsonObject ? TvdbText(defaultType, "id") : defaultType?.ToString();
        return string.IsNullOrWhiteSpace(defaultId) || typeId == defaultId;
    }
}
