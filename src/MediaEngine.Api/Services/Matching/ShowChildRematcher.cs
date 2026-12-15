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
            Revision = plan.Revision,
            Blocked = plan.Blocked,
            Files = plan.Files,
            EpisodeCount = plan.EpisodeCount,
            MatchableCount = plan.Rows.Count(row => row.Found),
            NotFoundCount = plan.EpisodeCount - plan.Rows.Count(row => row.Found),
        };
    }

    public async Task<string?> CheckAsync(Guid showEntityId, ShowChildRematchTarget target, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        if (!tvdb.IsConfigured("tvdb"))
        {
            return "Connect TheTVDB in Settings before re-matching the seasons and episodes.";
        }

        var plan = await PlanAsync(showEntityId, target.SeriesId, canEdit, ct).ConfigureAwait(false);
        return Validate(plan, target);
    }

    private static string? Validate(Plan? plan, ShowChildRematchTarget target)
    {
        if (plan is null || plan.Blocked)
        {
            return "Review the unresolved episode mappings before changing the show.";
        }

        return plan.Revision == target.Revision ? null : "Episode mappings changed. Preview the show again.";
    }

    public async Task ApplyAsync(Guid showEntityId, ShowChildRematchTarget target, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var plan = await PlanAsync(showEntityId, target.SeriesId, canEdit, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("This item is not a TV show.");

        if (Validate(plan, target) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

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

    private sealed record Plan(string ShowName, IReadOnlyList<ShowChildRematchPlan.Row> Rows,
        IReadOnlyList<ShowChildFileDto> Files, int EpisodeCount, bool Blocked, string Revision);

    private async Task<Plan?> PlanAsync(Guid showEntityId, string seriesId, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var children = new List<ShowChildRematchPlan.Child>();
        var seen = new HashSet<(Guid Work, Guid Asset)>();
        int? expected = null;
        var blocked = false;
        for (var page = 1; ; page++)
        {
            var found = await ownedChildren.SearchAsync(showEntityId, null, page, 100, null, null, null, null, null, ct).ConfigureAwait(false);
            if (found is null)
            {
                return null;
            }

            expected ??= found.TotalCount;
            if (found.TotalCount != expected || found.Items.Count == 0 && seen.Count < expected)
            {
                return null;
            }

            foreach (var item in found.Items)
            {
                if (!seen.Add((item.WorkId, item.AssetId))) return null;
                if (!await canEdit(item.WorkId, LibraryMoveRight.Match, ct).ConfigureAwait(false))
                {
                    blocked = true;
                    continue;
                }

                children.Add(new(item.WorkId, item.AssetId, item.SourceFileName, item.SeasonNumber, item.MatchedNumber));
            }
            if (seen.Count >= expected) break;
        }

        var show = await tvdb.GetAsync("tvdb", "series_extended", ProviderApiClient.Args(("id", seriesId)), ct).ConfigureAwait(false);
        var english = await tvdb.GetAsync("tvdb", "series_translation", ProviderApiClient.Args(("id", seriesId)), ct).ConfigureAwait(false);
        var showName = Text(english, "name") ?? Text(show, "name") ?? $"TheTVDB series {seriesId}";
        var order = await TvMatchOrderReader.ReadAsync(canonicals, showEntityId, seriesId, ct);
        var ordered = await tvdb.GetAllPagesAsync("tvdb", "series_episodes",
            ProviderApiClient.Args(("id", seriesId), ("season_type", order), ("lang", "eng")), ct).ConfigureAwait(false);

        if (show is null || ordered.Count == 0) return null;
        var ambiguous = new HashSet<(int Season, int Episode)>();
        var slots = new Dictionary<(int Season, int Episode), TvMatchBrowserEpisodeDto>();
        foreach (var season in TvMatchBrowserMapper.MapSeasons(show, seriesId, null, order))
        {
            foreach (var episode in TvMatchBrowserMapper.MapEpisodes(
                         TvMatchBrowserMapper.SelectSeasonEpisodes(ordered, season), seriesId, showName, season, null, new Dictionary<string, Guid>()))
            {
                var key = (episode.SeasonNumber, episode.EpisodeNumber);
                if (!slots.TryAdd(key, episode) && slots[key].EpisodeId != episode.EpisodeId)
                {
                    ambiguous.Add(key);
                }
            }
        }

        var saved = await canonicals.GetByEntitiesAsync(children.Select(child => child.WorkId).Distinct().ToArray(), ct);
        var pairs = ShowChildRematchPlan.Pair(children, slots);
        var byChild = pairs.ToDictionary(row => row.Child);
        var duplicates = pairs.GroupBy(row => (row.Season, row.Episode))
            .Where(group => group.Select(row => row.Child.WorkId).Distinct().Count() > 1)
            .Select(group => group.Key).ToHashSet();
        var files = new List<ShowChildFileDto>();
        var rows = new List<ShowChildRematchPlan.Row>();
        foreach (var work in children.GroupBy(child => child.WorkId))
        {
            var positions = work.Select(child => (child.Season, child.Number)).Distinct().Count();
            foreach (var child in work)
            {
                byChild.TryGetValue(child, out var row);
                var range = EpisodeRangeParser.Parse(child.SourceFileName);
                var identity = saved.GetValueOrDefault(child.WorkId);
                var currentSeries = identity?.FirstOrDefault(value => value.Key == BridgeIdKeys.TvdbId)?.Value;
                var currentEpisode = identity?.FirstOrDefault(value => value.Key == BridgeIdKeys.TvdbEpisodeId)?.Value;
                string? problem = null;
                if (row is null) problem = "Missing or invalid numbering";
                else if (currentSeries == seriesId && !string.IsNullOrEmpty(currentEpisode) && row.Target?.EpisodeId != currentEpisode)
                    problem = "Saved episode ID differs";
                else if (positions > 1 || ambiguous.Contains((row.Season, row.Episode)) || duplicates.Contains((row.Season, row.Episode)))
                    problem = "Ambiguous episode";
                else if (range is not null && (range.IsUnresolvedRange || range.LastEpisode != range.FirstEpisode))
                    problem = "Multiple episodes in this file";
                else if (range is not null && (range.Season != row.Season || range.FirstEpisode != row.Episode))
                    problem = "File numbering differs";
                blocked |= problem is not null;
                files.Add(new(child.SourceFileName, child.Season, child.Number, row?.Target?.Title,
                    problem ?? (row?.Target is null ? "Needs Review" : null)));
            }
            if (byChild.TryGetValue(work.First(), out var first)) rows.Add(first);
        }

        var snapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            seriesId, order, children, targets = pairs.Select(row => row.Target?.EpisodeId),
            identities = saved.OrderBy(pair => pair.Key).Select(pair => new
            {
                pair.Key,
                ids = pair.Value.Where(value => value.Key == BridgeIdKeys.TvdbEpisodeId).Select(value => value.Value)
            })
        });
        var revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(snapshot)));
        return new Plan(showName, rows, files, children.Select(child => child.WorkId).Distinct().Count(), blocked, revision);
    }

    private static string? Text(System.Text.Json.Nodes.JsonNode? node, string key) =>
        string.IsNullOrWhiteSpace(node?[key]?.ToString()) ? null : node![key]!.ToString().Trim();
}
