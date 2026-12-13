using MediaEngine.Domain.Services;
using System.Globalization;
using MediaEngine.Application.Libraries.Moves;
using MediaEngine.Application.Matching;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Services;

namespace MediaEngine.Api.Services.Matching;

/// <inheritdoc cref="IEpisodeSiblingMatcher"/>
public sealed class EpisodeSiblingMatcher(
    IItemCanonicalRepository items,
    IWorkRepository works,
    ICanonicalValueRepository canonicals,
    IMediaEditorOwnedChildReadService ownedChildren,
    ProviderApiClient tvdb,
    IRetailMatchWriter writer,
    ILogger<EpisodeSiblingMatcher> logger) : IEpisodeSiblingMatcher
{
    public async Task<EpisodeSiblingMatchPreviewDto?> PreviewAsync(
        Guid entityId, string seriesId, int seasonNumber, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var context = await items.ResolveWorkAssetContextAsync(entityId, ct).ConfigureAwait(false);
        if (context is null || !string.Equals(context.MediaType, "TV", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var lineage = await works.GetLineageByAssetAsync(context.AssetId, ct).ConfigureAwait(false);
        if (lineage is null)
        {
            return null;
        }

        var preview = new EpisodeSiblingMatchPreviewDto { EntityId = entityId, SeriesId = seriesId, SeasonNumber = seasonNumber };
        var show = await tvdb.GetAsync("tvdb", "series_extended", ProviderApiClient.Args(("id", seriesId)), ct).ConfigureAwait(false);
        var order = await TvMatchOrderReader.ReadAsync(canonicals, lineage.RootParentWorkId, seriesId, ct);
        var season = TvMatchBrowserMapper.MapSeasons(show, seriesId, null, order).FirstOrDefault(item => item.SeasonNumber == seasonNumber);
        if (show is null || season is null)
        {
            return preview;
        }

        var english = await tvdb.GetAsync("tvdb", "series_translation", ProviderApiClient.Args(("id", seriesId)), ct).ConfigureAwait(false);
        var showName = Text(english, "name") ?? Text(show, "name") ?? $"TheTVDB series {seriesId}";
        preview.ShowName = showName;

        var ordered = await tvdb.GetAllPagesAsync("tvdb", "series_episodes",
            ProviderApiClient.Args(("id", seriesId), ("season_type", order), ("lang", "eng")), ct).ConfigureAwait(false);
        var episodes = TvMatchBrowserMapper.MapEpisodes(
            TvMatchBrowserMapper.SelectSeasonEpisodes(ordered, season), seriesId, showName, season, null, new Dictionary<string, Guid>());
        var byNumber = episodes.GroupBy(episode => episode.EpisodeNumber).ToDictionary(group => group.Key, group => group.First());

        var siblings = lineage.ParentWorkId is { } parent
            ? await ownedChildren.SearchAsync(parent, null, 1, EpisodeSiblingMatchPlan.MaxSiblings, null, null, null, null, null, ct, null, true)
                .ConfigureAwait(false)
            : null;
        var candidates = (siblings?.Items ?? [])
            .Where(item => item.WorkId != lineage.WorkId && item.WorkId != entityId)
            .Select(item => new EpisodeSiblingMatchPlan.Sibling(item.WorkId, item.SourceFileName, item.MatchedNumber))
            .ToList();

        foreach (var row in EpisodeSiblingMatchPlan.Pair(entityId, candidates, byNumber))
        {
            // A file the person may not change is left out, as the save would leave it out.
            if (!await canEdit(row.EntityId, LibraryMoveRight.Match, ct).ConfigureAwait(false))
            {
                continue;
            }

            preview.Rows.Add(row);
        }

        preview.MatchableCount = preview.Rows.Count(row => row.Found);
        return preview;
    }

    public async Task<string?> CheckAsync(Guid entityId, EpisodeSiblingMatchTarget target, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        if (!tvdb.IsConfigured("tvdb"))
        {
            return "Connect TheTVDB in Settings before matching the other episodes.";
        }

        var preview = await PreviewAsync(entityId, target.SeriesId, target.SeasonNumber, canEdit, ct).ConfigureAwait(false);
        return preview is null ? "This item is not a TV episode." : null;
    }

    public async Task ApplyAsync(Guid entityId, EpisodeSiblingMatchTarget target, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var preview = await PreviewAsync(entityId, target.SeriesId, target.SeasonNumber, canEdit, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This item is not a TV episode.");
        var episodes = await ReadSeasonEpisodesAsync(preview, ct).ConfigureAwait(false);

        var matched = 0;
        var failures = new List<string>();
        foreach (var row in preview.Rows.Where(row => row.Found && row.TargetEpisodeId is not null))
        {
            if (!episodes.TryGetValue(row.EpisodeNumber, out var episode) || episode.EpisodeId != row.TargetEpisodeId)
            {
                continue;
            }

            var outcome = IdentityEditSessionChangeHandlerOutcome(
                await writer.ReplaceWithoutMovingAsync(row.EntityId, EpisodeSiblingMatchPlan.RequestFor(episode), ct).ConfigureAwait(false));
            if (outcome is null)
            {
                matched++;
            }
            else
            {
                logger.LogWarning("Episode {EntityId} could not be matched by number to episode {Number}: {Reason}", row.EntityId, row.EpisodeNumber, outcome);
                failures.Add($"{row.SourceFileName}: {outcome}");
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException($"Matched {matched} of {matched + failures.Count} other episodes. {failures[0]}");
        }
    }

    // The same episode records the preview paired, read again for the save so each request carries the full identity.
    private async Task<IReadOnlyDictionary<int, TvMatchBrowserEpisodeDto>> ReadSeasonEpisodesAsync(EpisodeSiblingMatchPreviewDto preview, CancellationToken ct)
    {
        var show = await tvdb.GetAsync("tvdb", "series_extended", ProviderApiClient.Args(("id", preview.SeriesId)), ct).ConfigureAwait(false);
        var order = await TvMatchOrderReader.ForItemAsync(items, works, canonicals, preview.EntityId, preview.SeriesId, ct);
        var season = TvMatchBrowserMapper.MapSeasons(show, preview.SeriesId, null, order).FirstOrDefault(item => item.SeasonNumber == preview.SeasonNumber);
        if (season is null)
        {
            return new Dictionary<int, TvMatchBrowserEpisodeDto>();
        }

        var ordered = await tvdb.GetAllPagesAsync("tvdb", "series_episodes",
            ProviderApiClient.Args(("id", preview.SeriesId), ("season_type", order), ("lang", "eng")), ct).ConfigureAwait(false);
        return TvMatchBrowserMapper.MapEpisodes(
                TvMatchBrowserMapper.SelectSeasonEpisodes(ordered, season), preview.SeriesId, preview.ShowName, season, null, new Dictionary<string, Guid>())
            .GroupBy(episode => episode.EpisodeNumber)
            .ToDictionary(group => group.Key, group => group.First());
    }

    private static string? IdentityEditSessionChangeHandlerOutcome(IResult result)
    {
        var (ok, reason) = EditSession.IdentityEditSessionChangeHandler.ReadOutcome(result);
        return ok ? null : reason;
    }

    private static string? Text(System.Text.Json.Nodes.JsonNode? node, string key) =>
        string.IsNullOrWhiteSpace(node?[key]?.ToString()) ? null : node![key]!.ToString().Trim();
}
