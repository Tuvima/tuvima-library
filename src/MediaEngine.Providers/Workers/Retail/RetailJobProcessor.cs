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
/// Runs one retail job from start to finish: finds the providers to ask, has them asked, stores every candidate, links multi-episode files and hands the best answer on to be settled.
/// </summary>
public sealed class RetailJobProcessor
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IRetailCandidateRepository _candidateRepo;
    private readonly IWorkRepository _workRepo;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly RetailExecutionSettings _settings;
    private readonly RetailFileHints _fileHints;
    private readonly RetailProviderAttempts _attempts;
    private readonly MusicAlbumManifestWriter _manifestWriter;
    private readonly TvEpisodeRangeLinker _rangeLinker;
    private readonly RetailOutcomeWriter _outcomeWriter;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailJobProcessor(
        IIdentityJobRepository jobRepo,
        IRetailCandidateRepository candidateRepo,
        IWorkRepository workRepo,
        IEnumerable<IExternalMetadataProvider> providers,
        RetailExecutionSettings settings,
        RetailFileHints fileHints,
        RetailProviderAttempts attempts,
        MusicAlbumManifestWriter manifestWriter,
        TvEpisodeRangeLinker rangeLinker,
        RetailOutcomeWriter outcomeWriter,
        ILogger<RetailMatchWorker> logger)
    {
        _jobRepo = jobRepo;
        _candidateRepo = candidateRepo;
        _workRepo = workRepo;
        _providers = providers;
        _settings = settings;
        _fileHints = fileHints;
        _attempts = attempts;
        _manifestWriter = manifestWriter;
        _rangeLinker = rangeLinker;
        _outcomeWriter = outcomeWriter;
        _logger = logger;
    }

    // Only siblings with the same local album parent wait for its first accepted track list.
    // Remove each gate as soon as that job finishes, including cancellation and provider faults.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, TaskCompletionSource> _albums = new();

    internal async Task ProcessJobAsync(IdentityJob job, CancellationToken ct)
    {
        await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailSearching, ct: ct);

        if (!Enum.TryParse<MediaType>(job.MediaType, true, out var mediaType))
        {
            mediaType = MediaType.Unknown;
        }

        // Look up the asset's work lineage once. Used by the router below to
        // write provider bridge IDs to the correct Work — track-level IDs
        // (apple_music_id, isrc) on the asset's own Work; album-level IDs
        // (apple_music_collection_id, musicbrainz_id) on the parent. Null
        // when the job targets a Work directly (manual flows) — in that case
        // we skip work-level routing entirely.
        WorkLineage? lineage = null;
        if (string.Equals(job.EntityType, "MediaAsset", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                lineage = await _workRepo.GetLineageByAssetAsync(job.EntityId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Lineage lookup failed for asset {EntityId} — work-level external_identifiers writes will be skipped",
                    job.EntityId);
            }
        }

        // Load pipeline configuration for this media type
        var executionConfig = _settings.GetExecutionSnapshot();
        var pipelineConfig = executionConfig.Pipelines;
        var pipeline = pipelineConfig.GetPipelineForMediaType(job.MediaType);
        var hydrationConfig = executionConfig.Hydration;

        // Get ranked providers for this media type
        var providerConfigs = executionConfig.Providers;
        var rankedProviders = pipeline.Providers.Count > 0
            ? pipeline.Providers.OrderBy(p => p.Rank).Select(p => p.Name).ToList()
            : providerConfigs.Select(p => p.Name).ToList();
        var enabledProviders = ProviderExecutionFilter.EnabledProviderNames(
            rankedProviders,
            _providers,
            providerConfigs)
            .Where(name => mediaType != MediaType.TV
                || string.Equals(name, "tvdb", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "tmdb", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (enabledProviders.Count == 0)
        {
            var message = $"No enabled retail provider is configured for media type '{job.MediaType}'.";
            await _jobRepo.ScheduleRetryForOutcomeAsync(
                job.Id,
                IdentityJobState.Queued,
                DateTimeOffset.UtcNow.AddMinutes(30),
                message,
                BackgroundJobOutcomeCategory.UnavailableCapability,
                ct).ConfigureAwait(false);

            _logger.LogWarning(
                "RetailMatchWorker: {Message} Entity {EntityId} will stay queued instead of becoming no-match.",
                message,
                job.EntityId);
            return;
        }

        // Build hints from existing canonicals plus claim fallbacks. Some local
        // processor evidence, especially authors, can be multi-valued and may
        // not have a scalar canonical yet.
        var hints = await _fileHints.BuildFileHintsAsync(job.EntityId, ct);
        TaskCompletionSource? gate = null;
        if (mediaType == MediaType.Music && lineage?.ParentWorkId is not null
            && enabledProviders.Contains("musicbrainz", StringComparer.OrdinalIgnoreCase))
        {
            gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            while (!ReferenceEquals(_albums.GetOrAdd(lineage.TargetForParentScope, gate), gate))
            {
                if (_albums.TryGetValue(lineage.TargetForParentScope, out var current))
                {
                    await current.Task.WaitAsync(ct).ConfigureAwait(false);
                }
            }
        }

        RetailAttemptOutcome attempted;
        try
        {
            attempted = await _attempts.RunAsync(
                job, mediaType, lineage, executionConfig, pipeline, enabledProviders, hints, ct, _manifestWriter).ConfigureAwait(false);
            if (mediaType == MediaType.Music && lineage is not null)
            {
                await _manifestWriter.PersistAcceptedMusicBrainzAlbumManifestAsync(
                    lineage, attempted.SequentialBridgeIds, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (gate is not null)
            {
                _albums.TryRemove(lineage!.TargetForParentScope, out _);
                gate.TrySetResult();
            }
        }
        var allCandidates = attempted.AllCandidates;
        var tvdbSeriesIdByCandidate = attempted.TvdbSeriesIdByCandidate;
        var bestCandidate = attempted.BestCandidate;
        var bestScore = 0.0;
        var providerFailures = attempted.ProviderFailures;
        var rejectedProviderFailures = attempted.RejectedProviderFailures;
        var sequentialBridgeIds = attempted.SequentialBridgeIds;
        var acceptedEnrichmentProviders = attempted.AcceptedEnrichmentProviders;
        var acceptedProviders = attempted.AcceptedProviders;

        if (mediaType == MediaType.Music && lineage is not null)
        {
            foreach (var entry in pipeline.Providers.Where(entry =>
                acceptedProviders.Contains(entry.Name)
                && entry.AcceptedActions.Contains("apple-album-manifest", StringComparer.OrdinalIgnoreCase)))
            {
                await _manifestWriter.PersistAcceptedAppleAlbumManifestAsync(
                        lineage,
                        hints,
                        sequentialBridgeIds,
                        entry.Name,
                        ct)
                    .ConfigureAwait(false);
            }
        }

        // Persist ALL candidates (winners and losers)
        if (allCandidates.Count > 0)
        {
            await _candidateRepo.InsertBatchAsync(allCandidates, ct);
        }

        bestCandidate = SelectIdentityCandidateWhenConfigured(allCandidates, bestCandidate, pipeline);
        bestScore = bestCandidate?.ScoreTotal ?? 0.0;

        // A request the provider keeps rejecting will never succeed on its own. Once this attempt
        // would exhaust the poison budget, stop retrying and let the job end in the normal
        // RetailNoMatch path (the file is marked Unmatched and tried again later) instead of waiting forever.
        var maxPoisonAttempts = hydrationConfig.IdentityRetryMaxAttempts > 0
            ? hydrationConfig.IdentityRetryMaxAttempts
            : IdentityJobRetryPolicy.MaxAttempts;
        var rejectedBudgetExhausted = providerFailures > 0
            && rejectedProviderFailures == providerFailures
            && job.PoisonAttemptCount + 1 >= maxPoisonAttempts;

        // A file naming several episodes (S01E01E02) links to all of them only when the
        // whole run exists at the TV provider; otherwise it goes to Review.
        string? rangeReviewReason = null;
        if (mediaType == MediaType.TV && bestCandidate is { Outcome: "AutoAccepted" })
        {
            rangeReviewReason = await _rangeLinker.LinkEpisodeRangeAsync(
                    job, hints, bestCandidate.ProviderName, tvdbSeriesIdByCandidate.GetValueOrDefault(bestCandidate.Id), lineage, ct)
                .ConfigureAwait(false);
            if (rangeReviewReason is not null)
            {
                _logger.LogInformation(
                    "TV multi-episode file for entity {EntityId} needs review: {Reason}",
                    job.EntityId, rangeReviewReason);
            }
        }
        else if (mediaType == MediaType.TV)
        {
            // An ambiguous or unmatched re-import must not leave episodes from an earlier
            // filename match owned and playable.
            await _rangeLinker.ClearFilenameCoverageAsync(job, ct).ConfigureAwait(false);
        }

        await _outcomeWriter.SettleAsync(
            job,
            mediaType,
            hints,
            lineage,
            allCandidates,
            bestCandidate,
            bestScore,
            rangeReviewReason,
            acceptedEnrichmentProviders,
            providerFailures,
            rejectedProviderFailures,
            rejectedBudgetExhausted,
            executionConfig,
            enabledProviders,
            ct, attempted.RetryAt).ConfigureAwait(false);
    }
}
