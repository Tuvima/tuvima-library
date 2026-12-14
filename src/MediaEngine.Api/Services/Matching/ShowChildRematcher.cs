using System.Globalization;
using MediaEngine.Application.Libraries.Moves;
using MediaEngine.Application.Matching;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Services;

namespace MediaEngine.Api.Services.Matching;

/// <inheritdoc cref="IShowChildRematcher"/>
public sealed class ShowChildRematcher(
    IMediaEditorOwnedChildReadService ownedChildren,
    ProviderApiClient tvdb,
    IRetailMatchWriter writer,
    IReviewQueueRepository reviews,
    ICanonicalValueRepository canonicals,
    ILogger<ShowChildRematcher> logger) : IShowChildRematcher
{
    public async Task<ShowChildRematchPreviewDto?> PreviewAsync(Guid showEntityId, string seriesId, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var plan = await PlanAsync(showEntityId, seriesId, canEdit, ct).ConfigureAwait(false);
        if (plan is null)
        {
            return null;
        }

        return new ShowChildRematchPreviewDto
        {
            EntityId = showEntityId,
            SeriesId = seriesId,
            ShowName = plan.ShowName,
            EpisodeCount = plan.Rows.Count,
            MatchableCount = plan.Rows.Count(row => row.Found),
            NotFoundCount = plan.Rows.Count(row => !row.Found),
        };
    }

    public async Task<string?> CheckAsync(Guid showEntityId, ShowChildRematchTarget target, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        if (!tvdb.IsConfigured("tvdb"))
        {
            return "Connect TheTVDB in Settings before re-matching the seasons and episodes.";
        }

        return await PlanAsync(showEntityId, target.SeriesId, canEdit, ct).ConfigureAwait(false) is null ? "This item is not a TV show." : null;
    }

    public async Task ApplyAsync(Guid showEntityId, ShowChildRematchTarget target, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var plan = await PlanAsync(showEntityId, target.SeriesId, canEdit, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This item is not a TV show.");

        var matched = 0;
        var sentToReview = 0;
        var failures = new List<string>();
        foreach (var row in plan.Rows)
        {
            if (row.Target is { } slot)
            {
                var (ok, reason) = Api.Services.EditSession.IdentityEditSessionChangeHandler.ReadOutcome(
                    await writer.ReplaceWithoutMovingAsync(row.Child.WorkId, EpisodeSiblingMatchPlan.RequestFor(slot), ct).ConfigureAwait(false));
                if (ok)
                {
                    matched++;
                }
                else
                {
                    logger.LogWarning("Episode {EntityId} could not be re-matched to season {Season} episode {Episode}: {Reason}", row.Child.WorkId, row.Season, row.Episode, reason);
                    failures.Add($"{row.Child.SourceFileName}: {reason}");
                }
            }
            else if (await SendToReviewAsync(row, plan.ShowName, ct).ConfigureAwait(false))
            {
                sentToReview++;
            }
        }

        logger.LogInformation("Show {EntityId} re-matched against TheTVDB {SeriesId}: {Matched} episodes matched, {Review} sent to Needs Review.",
            showEntityId, target.SeriesId, matched, sentToReview);
        if (failures.Count > 0)
        {
            throw new InvalidOperationException($"Re-matched {matched} of {matched + failures.Count} episodes. {failures[0]}");
        }
    }

    private async Task<bool> SendToReviewAsync(ShowChildRematchPlan.Row row, string showName, CancellationToken ct)
    {
        try
        {
            var existing = await reviews.GetByEntityAsync(row.Child.AssetId, ct).ConfigureAwait(false);
            if (existing.Any(item => item.Status == ReviewStatus.Pending && item.Trigger == ReviewTrigger.RetailMatchFailed))
            {
                return false;
            }

            var now = DateTimeOffset.UtcNow;
            await reviews.InsertAsync(new ReviewQueueEntry
            {
                Id = Guid.NewGuid(),
                EntityId = row.Child.AssetId,
                EntityType = "MediaAsset",
                Trigger = ReviewTrigger.RetailMatchFailed,
                ConfidenceScore = 0.0,
                Detail = ShowChildRematchPlan.MissingSlotDetail(showName, row.Season, row.Episode),
                CreatedAt = now,
                ReviewReadyAt = now,
                AutomationCompletedAt = now,
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The episode keeps its old match either way; the save is not failed over the note that it needs a look.
            logger.LogWarning(ex, "Episode {EntityId} could not be sent to Needs Review after the show was re-matched.", row.Child.AssetId);
            return false;
        }
    }

    private sealed record Plan(string ShowName, IReadOnlyList<ShowChildRematchPlan.Row> Rows);

    private async Task<Plan?> PlanAsync(Guid showEntityId, string seriesId, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var children = new List<ShowChildRematchPlan.Child>();
        for (var page = 1; children.Count < ShowChildRematchPlan.MaxEpisodes; page++)
        {
            var found = await ownedChildren.SearchAsync(showEntityId, null, page, 100, null, null, null, null, null, ct).ConfigureAwait(false);
            if (found is null)
            {
                return null;
            }

            children.AddRange(found.Items.Select(item => new ShowChildRematchPlan.Child(item.WorkId, item.AssetId, item.SourceFileName, item.SeasonNumber, item.MatchedNumber)));
            if (found.Items.Count == 0 || page * 100 >= found.TotalCount)
            {
                break;
            }
        }

        var show = await tvdb.GetAsync("tvdb", "series_extended", ProviderApiClient.Args(("id", seriesId)), ct).ConfigureAwait(false);
        var english = await tvdb.GetAsync("tvdb", "series_translation", ProviderApiClient.Args(("id", seriesId)), ct).ConfigureAwait(false);
        var showName = Text(english, "name") ?? Text(show, "name") ?? $"TheTVDB series {seriesId}";
        var order = await TvMatchOrderReader.ReadAsync(canonicals, showEntityId, seriesId, ct);
        var ordered = await tvdb.GetAllPagesAsync("tvdb", "series_episodes",
            ProviderApiClient.Args(("id", seriesId), ("season_type", order), ("lang", "eng")), ct).ConfigureAwait(false);

        var slots = new Dictionary<(int Season, int Episode), TvMatchBrowserEpisodeDto>();
        foreach (var season in TvMatchBrowserMapper.MapSeasons(show, seriesId, null, order))
        {
            foreach (var episode in TvMatchBrowserMapper.MapEpisodes(
                         TvMatchBrowserMapper.SelectSeasonEpisodes(ordered, season), seriesId, showName, season, null, new Dictionary<string, Guid>()))
            {
                slots.TryAdd((episode.SeasonNumber, episode.EpisodeNumber), episode);
            }
        }

        var rows = new List<ShowChildRematchPlan.Row>();
        foreach (var row in ShowChildRematchPlan.Pair(children.Take(ShowChildRematchPlan.MaxEpisodes), slots))
        {
            // A file the person may not change is left out, as the save would leave it out.
            if (!await canEdit(row.Child.WorkId, LibraryMoveRight.Match, ct).ConfigureAwait(false))
            {
                continue;
            }

            rows.Add(row);
        }

        return new Plan(showName, rows);
    }

    private static string? Text(System.Text.Json.Nodes.JsonNode? node, string key) =>
        string.IsNullOrWhiteSpace(node?[key]?.ToString()) ? null : node![key]!.ToString().Trim();
}
