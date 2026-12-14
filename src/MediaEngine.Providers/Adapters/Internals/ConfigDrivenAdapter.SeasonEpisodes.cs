using System.Globalization;
using System.Text.Json.Nodes;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Providers.Models;

namespace MediaEngine.Providers.Adapters;

public sealed partial class ConfigDrivenAdapter
{
    // Season catalogues contain many episodes. Never use the first entry as a candidate for an owned file.
    private Task<IReadOnlyList<ProviderClaim>>? TryFetchSeasonEpisodeAsync(
        ProviderLookupRequest request, IReadOnlyList<SearchStrategyConfig> strategies, CancellationToken ct)
    {
        if (request.MediaType == MediaType.TV
            && (!string.IsNullOrWhiteSpace(request.EpisodeNumber) || !string.IsNullOrWhiteSpace(request.SeasonNumber))
            && strategies.FirstOrDefault(strategy => strategy.Name == "tv_season_episodes") is { } seasonLookup
            && strategies.FirstOrDefault(strategy => strategy.Name == "tv_search") is { } showSearch)
        {
            return FetchSeasonEpisodeAsync(request, showSearch, seasonLookup, ct);
        }
        return null;
    }

    private Task<JsonNode?> CatalogueReadAsync(string url, CancellationToken ct) =>
        FetchJsonAsync(url, useResponseCache: true, notFoundIsError: false, ct);

    /// <summary>Match show and episode separately. The position in a chosen group is local to that group.</summary>
    private async Task<IReadOnlyList<ProviderClaim>> FetchSeasonEpisodeAsync(
        ProviderLookupRequest request, SearchStrategyConfig search, SearchStrategyConfig seasonLookup, CancellationToken ct)
    {
        var hints = request.Hints;
        var pinned = hints?.GetValueOrDefault("identity_provider");
        if ((!string.IsNullOrWhiteSpace(pinned) && !string.Equals(pinned, Name, StringComparison.OrdinalIgnoreCase))
            || !string.IsNullOrWhiteSpace(hints?.GetValueOrDefault(BridgeIdKeys.TvdbEpisodeId))
            || !string.IsNullOrWhiteSpace(hints?.GetValueOrDefault(MetadataFieldConstants.TvdbSeasonType))
            || !int.TryParse(request.SeasonNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var season) || season < 0
            || !int.TryParse(request.EpisodeNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var episode) || episode < 1)
        {
            return [];
        }

        var baseUrl = _config.Endpoints["api"];
        var detail = _config.FollowUps?.SingleOrDefault(item => item.Name == "tv_detail");
        if (detail is null || string.IsNullOrWhiteSpace(EffectiveApiKey))
        {
            return [];
        }

        var showName = CleanTitleForSearch(request.ShowName ?? request.Series ?? request.Title);
        var showId = ResolveRequestField(request, BridgeIdKeys.TmdbId);
        if (string.IsNullOrWhiteSpace(showId))
        {
            if (string.IsNullOrWhiteSpace(showName))
            {
                return [];
            }

            var results = await CatalogueReadAsync(BuildUrl(search, request), ct).ConfigureAwait(false);
            if (results is null)
            {
                return [];
            }

            if (results["results"] is not JsonArray list)
            {
                throw new ProviderUnavailableException("The show search returned no results list.");
            }

            var exact = list.OfType<JsonObject>()
                .Where(candidate => string.Equals(candidate["name"]?.ToString(), showName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate["original_name"]?.ToString(), showName, StringComparison.OrdinalIgnoreCase))
                .Where(candidate => string.IsNullOrWhiteSpace(request.Year)
                    || candidate["first_air_date"]?.ToString().StartsWith(request.Year + "-", StringComparison.Ordinal) == true)
                .ToList();
            if (exact.Count != 1)
            {
                return [];
            }

            showId = exact[0]["id"]?.ToString();
        }

        if (!int.TryParse(showId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
        {
            return [];
        }

        var showVariables = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = showId! };
        var showUrl = BuildLookupUrl(detail, showVariables, request);
        if (showUrl is null)
        {
            return [];
        }

        var show = await CatalogueReadAsync(showUrl, ct).ConfigureAwait(false);
        if (show is null || show["id"]?.ToString() != showId || string.IsNullOrWhiteSpace(show["name"]?.ToString()))
        {
            return [];
        }

        var groupId = hints?.GetValueOrDefault(MetadataFieldConstants.EpisodeGroupId);
        JsonObject? selected;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            var variables = new Dictionary<string, string>
            {
                [BridgeIdKeys.TmdbId] = showId!,
                ["season_number"] = season.ToString(CultureInfo.InvariantCulture),
                ["lang"] = request.Language.ToLowerInvariant(),
                ["country"] = request.Country.ToUpperInvariant(),
            };
            var url = ExpandUrlTemplate(seasonLookup.UrlTemplate, baseUrl, variables);
            var page = await CatalogueReadAsync(url, ct).ConfigureAwait(false);
            if (page is null)
            {
                return [];
            }

            if (page["episodes"] is not JsonArray episodes)
            {
                throw new ProviderUnavailableException("The season response did not contain an episode list.");
            }

            if (NumberAt(page, "season_number") != season)
            {
                return [];
            }

            selected = Unique(episodes, entry => NumberAt(entry, "season_number") == season && NumberAt(entry, "episode_number") == episode);
        }
        else
        {
            if (!TvOrderSelectors.IsEpisodeGroupId(groupId)
                || !_config.Endpoints.TryGetValue("tv_groups", out var listPath)
                || !_config.Endpoints.TryGetValue("tv_group", out var detailPath))
            {
                return [];
            }

            showVariables["group_id"] = groupId;
            // Only send credentials to this adapter's configured API origin.
            if (!listPath.StartsWith(baseUrl.TrimEnd('/') + "/", StringComparison.Ordinal)
                || !detailPath.StartsWith(baseUrl.TrimEnd('/') + "/", StringComparison.Ordinal))
            {
                return [];
            }

            string GroupUrl(string path) => ExpandUrlTemplate(path + "?api_key={api_key}", baseUrl, showVariables);
            var groups = await CatalogueReadAsync(GroupUrl(listPath), ct).ConfigureAwait(false);
            if (groups?["results"] is not JsonArray available || Unique(available, entry => entry["id"]?.ToString() == groupId) is null)
            {
                return [];
            }

            var page = await CatalogueReadAsync(GroupUrl(detailPath), ct).ConfigureAwait(false);
            if (page?["id"]?.ToString() != groupId || page?["groups"] is not JsonArray sections)
            {
                return [];
            }

            var section = Unique(sections, entry => NumberAt(entry, "order") == season);
            if (section?["episodes"] is not JsonArray episodes)
            {
                return [];
            }

            selected = Unique(episodes, entry => NumberAt(entry, "order") == episode - 1);
        }

        var expected = hints?.GetValueOrDefault(BridgeIdKeys.TmdbEpisodeId);
        if (selected is null || NumberAt(selected, "id") is not > 0
            || (selected["show_id"] is not null && NumberAt(selected, "show_id") != id)
            || (!string.IsNullOrWhiteSpace(expected) && selected["id"]!.ToString() != expected))
        {
            return [];
        }

        var claims = ExtractClaims(show, request.MediaType).ToList();
        var context = new ClaimRuleContext(Name, request.MediaType, showVariables);
        foreach (var rule in detail.Rules)
        {
            ClaimRuleEngine.Apply(claims, show, rule, detail.Add, context);
        }

        claims.RemoveAll(c => c.Key is MetadataFieldConstants.Title or "description" or "short_description");
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                claims.Add(new ProviderClaim(key, value, 1));
            }
        }
        Add(MetadataFieldConstants.ShowName, show["name"]!.ToString());
        Add(MetadataFieldConstants.ShowDescription, show["overview"]?.ToString());
        Add(MetadataFieldConstants.SeasonNumber, season.ToString(CultureInfo.InvariantCulture));
        Add(MetadataFieldConstants.EpisodeNumber, episode.ToString(CultureInfo.InvariantCulture));
        Add(MetadataFieldConstants.Title, selected["name"]?.ToString());
        Add(MetadataFieldConstants.EpisodeTitle, selected["name"]?.ToString());
        Add(MetadataFieldConstants.EpisodeDescription, selected["overview"]?.ToString());
        Add(BridgeIdKeys.TmdbEpisodeId, selected["id"]!.ToString());
        Add(MetadataFieldConstants.EpisodeStillPath, selected["still_path"]?.ToString());
        Add("air_date", selected["air_date"]?.ToString());
        Add(MetadataFieldConstants.EpisodeGroupId, groupId);
        return claims;
    }

    private static int? NumberAt(JsonNode node, string key) =>
        int.TryParse(node[key]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var result) ? result : null;

    private static JsonObject? Unique(JsonArray items, Func<JsonObject, bool> matches)
    {
        var selected = items.OfType<JsonObject>().Where(matches).Take(2).ToList();
        return selected.Count == 1 ? selected[0] : null;
    }
}
