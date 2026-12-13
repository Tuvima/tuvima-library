using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaEngine.Contracts.Review;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static MediaEngine.Providers.Workers.Retail.RetailAttemptRules;
using static MediaEngine.Providers.Workers.Retail.RetailCandidateRules;

namespace MediaEngine.Providers.Workers.Retail;

/// <summary>
/// Links a TV file that names several episodes (S01E01E02) to every episode it covers, only when the whole run exists at the TV provider.
/// </summary>
public sealed class TvEpisodeRangeLinker
{
    private readonly IBridgeIdRepository _bridgeIdRepo;
    private readonly IMediaAssetCoverageRepository _coverageRepo;
    private readonly ITvEpisodeRangeCatalogue _rangeCatalogue;
    private readonly IWorkRepository _workRepo;
    private readonly ILogger<RetailMatchWorker> _logger;

    public TvEpisodeRangeLinker(
        IBridgeIdRepository bridgeIdRepo,
        IMediaAssetCoverageRepository coverageRepo,
        ITvEpisodeRangeCatalogue rangeCatalogue,
        IWorkRepository workRepo,
        ILogger<RetailMatchWorker> logger)
    {
        _bridgeIdRepo = bridgeIdRepo;
        _coverageRepo = coverageRepo;
        _rangeCatalogue = rangeCatalogue;
        _workRepo = workRepo;
        _logger = logger;
    }

    /// <summary>
    /// Links a multi-episode file to every episode it covers. The file stays attached to its
    /// first episode; one coverage row per episode is written. Returns null when the file is
    /// a single episode or was linked, otherwise the reason it must go to Review.
    /// </summary>
    internal async Task<string?> LinkEpisodeRangeAsync(
        IdentityJob job,
        IReadOnlyDictionary<string, string> hints,
        string providerName,
        string? tvdbSeriesId,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        // A TMDB match verifies the first episode only. Never expand it via a cached TheTVDB cross-reference.
        var reviewReason = !string.Equals(providerName, "tvdb", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(hints.GetValueOrDefault(MetadataFieldConstants.EpisodeEnd))
            ? "Confirm the episodes in this file against the selected catalogue."
            : await LinkEpisodeRangeCoreAsync(job, hints, tvdbSeriesId, lineage, ct).ConfigureAwait(false);
        if (reviewReason is not null || !hints.ContainsKey(MetadataFieldConstants.EpisodeEnd))
        {
            await ClearFilenameCoverageAsync(job, ct).ConfigureAwait(false);
        }

        return reviewReason;
    }

    /// <summary>
    /// Removes coverage left by an earlier run once the file no longer qualifies, so stale
    /// extra episodes do not linger. Coverage set by a person (manual) is never touched.
    /// </summary>
    internal async Task ClearFilenameCoverageAsync(IdentityJob job, CancellationToken ct)
    {
        if (!string.Equals(job.EntityType, "MediaAsset", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var existing = await _coverageRepo.ListByAssetAsync(job.EntityId, ct).ConfigureAwait(false);
            if (existing.Count > 0
                && existing.All(row => row.Source == MediaAssetCoverage.SourceFilename))
            {
                await _coverageRepo.ReplaceForAssetAsync(job.EntityId, [], ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "TV: could not clear earlier episode coverage for file {EntityId}", job.EntityId);
        }
    }

    private async Task<string?> LinkEpisodeRangeCoreAsync(
        IdentityJob job,
        IReadOnlyDictionary<string, string> hints,
        string? tvdbSeriesId,
        WorkLineage? lineage,
        CancellationToken ct)
    {
        if (!hints.TryGetValue(MetadataFieldConstants.EpisodeEnd, out var episodeEnd)
            || string.IsNullOrWhiteSpace(episodeEnd))
        {
            return null;
        }

        var firstText = hints.GetValueOrDefault(MetadataFieldConstants.EpisodeNumber)
            ?? hints.GetValueOrDefault("episode");
        var seasonText = hints.GetValueOrDefault(MetadataFieldConstants.SeasonNumber)
            ?? hints.GetValueOrDefault("season");
        int? first = int.TryParse(firstText, out var firstValue) ? firstValue : null;

        if (tvdbSeriesId is null && lineage is not null)
        {
            // The winning candidate carried no tvdb_id; fall back to one already recorded for the show.
            try
            {
                var known = await _bridgeIdRepo.FindAsync(lineage.RootParentWorkId, BridgeIdKeys.TvdbId, ct)
                    .ConfigureAwait(false);
                tvdbSeriesId = known is { IdValue: { Length: > 0 } recorded } ? recorded : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "TV: could not look up a recorded TVDB series id (entity {EntityId})", job.EntityId);
            }
        }

        if (tvdbSeriesId is null)
        {
            _logger.LogInformation(
                "TV: multi-episode file {EntityId} has no TheTVDB series id, so its range cannot be verified (only TheTVDB is supported)",
                job.EntityId);
        }

        IReadOnlySet<int>? providerEpisodes = null;
        if (first.HasValue
            && int.TryParse(seasonText, out var season)
            && tvdbSeriesId is { Length: > 0 } seriesId)
        {
            try
            {
                providerEpisodes = await _rangeCatalogue
                    .GetOrderedEpisodeNumbersAsync(seriesId, season, hints.GetValueOrDefault(MetadataFieldConstants.TvdbSeasonType) ?? "default", ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "TV: could not read TheTVDB's season list (selected order) to verify a multi-episode file (entity {EntityId})",
                    job.EntityId);
            }

            if (providerEpisodes is null)
            {
                _logger.LogInformation(
                    "TV: TheTVDB has no episodes in the selected order for series {SeriesId} season {Season}; file {EntityId} goes to review",
                    seriesId, season, job.EntityId);
            }
        }

        var decision = TvEpisodeRangeCoverage.Evaluate(first, episodeEnd, providerEpisodes);
        if (decision.Kind == EpisodeRangeKind.NotARange)
        {
            return null;
        }

        if (decision.Kind == EpisodeRangeKind.NeedsReview)
        {
            return decision.Reason;
        }

        if (lineage is null
            || lineage.ParentWorkId is not { } seasonWorkId
            || !string.Equals(job.EntityType, "MediaAsset", StringComparison.OrdinalIgnoreCase))
        {
            return "The file cannot be linked to its other episodes yet.";
        }

        try
        {
            var rows = new List<MediaAssetCoverage>();
            for (var index = 0; index < decision.Episodes.Count; index++)
            {
                var episode = decision.Episodes[index];
                var workId = await _workRepo.GetOrCreateChildAsync(MediaType.TV, seasonWorkId, episode, episode, ct)
                    .ConfigureAwait(false);
                if (index == 0 && workId != lineage.WorkId)
                {
                    return "The file is attached to a different episode than its filename names.";
                }

                rows.Add(new MediaAssetCoverage(
                    job.EntityId, workId, index + 1, null, null, MediaAssetCoverage.SourceFilename));
            }

            // Episodes a person chose in the editor outrank the filename; a re-match never overwrites them.
            var existing = await _coverageRepo.ListByAssetAsync(job.EntityId, ct).ConfigureAwait(false);
            if (existing.Any(row => row.Source != MediaAssetCoverage.SourceFilename))
            {
                return null;
            }

            await _coverageRepo.ReplaceForAssetAsync(job.EntityId, rows, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "TV: could not record the episodes covered by file {EntityId}", job.EntityId);
            return "The episodes covered by this file could not be recorded.";
        }
    }
}
