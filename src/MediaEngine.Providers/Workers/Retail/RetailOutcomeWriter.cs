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
/// Settles a retail job once its providers have answered: matched, needing review, waiting for a provider or no match.
/// </summary>
public sealed class RetailOutcomeWriter
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly StageOutcomeFactory _outcomeFactory;
    private readonly TimelineRecorder _timeline;
    private readonly PostPipelineService _postPipeline;
    private readonly CoverArtWorker _coverArtWorker;
    private readonly RetailClaimWriter _claimWriter;
    private readonly OwnedBookFallbackLinker _ownedBookFallback;
    private readonly RetailPeopleEnrichment _people;
    private readonly MovieAsTvSuggester _tvSuggester;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailOutcomeWriter(
        IIdentityJobRepository jobRepo,
        StageOutcomeFactory outcomeFactory,
        TimelineRecorder timeline,
        PostPipelineService postPipeline,
        CoverArtWorker coverArtWorker,
        RetailClaimWriter claimWriter,
        OwnedBookFallbackLinker ownedBookFallback,
        RetailPeopleEnrichment people,
        MovieAsTvSuggester tvSuggester,
        ILogger<RetailMatchWorker> logger)
    {
        _jobRepo = jobRepo;
        _outcomeFactory = outcomeFactory;
        _timeline = timeline;
        _postPipeline = postPipeline;
        _coverArtWorker = coverArtWorker;
        _claimWriter = claimWriter;
        _ownedBookFallback = ownedBookFallback;
        _people = people;
        _tvSuggester = tvSuggester;
        _logger = logger;
    }

    /// <summary>
    /// Settles the job from the best candidate: matched (then organised and given its cover), matched but needing review, waiting for a
    /// provider, or no match.
    /// </summary>
    internal async Task SettleAsync(
        IdentityJob job,
        MediaType mediaType,
        Dictionary<string, string> hints,
        WorkLineage? lineage,
        List<RetailMatchCandidate> allCandidates,
        RetailMatchCandidate? bestCandidate,
        double bestScore,
        string? rangeReviewReason,
        HashSet<string> acceptedEnrichmentProviders,
        int providerFailures,
        int rejectedProviderFailures,
        bool rejectedBudgetExhausted,
        PipelineExecutionSnapshot executionConfig,
        IReadOnlyList<string> enabledProviders,
        CancellationToken ct,
        DateTimeOffset? providerRetryAt = null)
    {
        // Determine final job state based on best candidate
        if (bestCandidate is not null && bestCandidate.Outcome == "AutoAccepted" && rangeReviewReason is null)
        {
            await _jobRepo.SetSelectedCandidateAsync(job.Id, bestCandidate.Id, ct);
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailMatched, ct: ct);
            await _claimWriter.PersistProviderProvenanceAsync(
                job.EntityId,
                bestCandidate.ProviderName,
                acceptedEnrichmentProviders,
                ct).ConfigureAwait(false);
            await _timeline.RecordRetailMatchedAsync(
                job.EntityId, bestCandidate.ProviderName,
                allCandidates.Count, ct);

            _logger.LogInformation(
                "Retail match found for entity {EntityId}: '{Title}' from {Provider} (score: {Score:F2})",
                job.EntityId, bestCandidate.Title, bestCandidate.ProviderName, bestScore);

            try
            {
                await _postPipeline.EvaluateAndOrganizeAsync(
                    job.EntityId, job.Id, wikidataQid: null, ct)
                    .ConfigureAwait(false);
                await _coverArtWorker.DownloadAndPersistAsync(job.EntityId, wikidataQid: null, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception orgEx) when (orgEx is not OperationCanceledException)
            {
                _logger.LogWarning(orgEx,
                    "Post-retail organization failed for entity {EntityId} — pipeline continues",
                    job.EntityId);
            }
        }
        else if (bestCandidate is not null
            && (bestCandidate.Outcome == "Ambiguous" || rangeReviewReason is not null))
        {
            // An audiobook Apple can only half match ("needs confirmation") still belongs to the owned book with the
            // same title and author. That book's Wikidata ID is the better evidence, so the audiobook takes it and no
            // Needs Review item is raised for the guess. The half match is not selected, so the hand-off stays valid.
            if (mediaType == MediaType.Audiobooks
                && bestCandidate.Outcome == "Ambiguous"
                && rangeReviewReason is null
                && await _ownedBookFallback.TryLinkAudiobookToOwnedBookAsync(job, hints, lineage, ct).ConfigureAwait(false))
            {
                return;
            }

            await _jobRepo.SetSelectedCandidateAsync(job.Id, bestCandidate.Id, ct);
            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailMatchedNeedsReview, ct: ct);
            await _outcomeFactory.CreateRetailAmbiguousAsync(
                job.EntityId, job.MediaType, bestScore, ct, allCandidates, bestCandidate);
            await _timeline.RecordRetailMatchedAsync(
                job.EntityId, bestCandidate.ProviderName,
                allCandidates.Count, ct);

            _logger.LogInformation(
                "Retail match ambiguous for entity {EntityId}: '{Title}' (score: {Score:F2})",
                job.EntityId, bestCandidate.Title, bestScore);
        }
        else if (providerFailures > 0 && !rejectedBudgetExhausted)
        {
            // Provider unavailable (down, timeout, 5xx, 429) or a mixed failure: wait without consuming
            // the poison budget. Only rejected requests (non-429 4xx) count against it.
            var rejectedOnly = rejectedProviderFailures == providerFailures;
            var message = rejectedOnly
                ? $"Retail lookup failed for {providerFailures} provider(s) (request rejected or local error); retrying before no-match classification."
                : $"Waiting for provider: retail lookup failed for {providerFailures} provider(s); retrying before no-match classification.";
            await _jobRepo.ScheduleRetryForOutcomeAsync(
                job.Id,
                IdentityJobState.Queued,
                providerRetryAt ?? DateTimeOffset.UtcNow.AddMinutes(10),
                message,
                rejectedOnly
                    ? BackgroundJobOutcomeCategory.ContentFailure
                    : BackgroundJobOutcomeCategory.TransientDependencyFailure,
                ct).ConfigureAwait(false);

            _logger.LogWarning(
                "RetailMatchWorker: {Message} Entity {EntityId}; candidates evaluated: {CandidateCount}, best score: {Score:F2}",
                message,
                job.EntityId,
                allCandidates.Count,
                bestScore);
        }
        else
        {
            // An audiobook Apple could not match may take the Wikidata ID of an owned, confirmed book with
            // the same title and author. Every other media type, and an audiobook with no such book, goes on
            // to the normal no-match handling below.
            if (mediaType == MediaType.Audiobooks
                && await _ownedBookFallback.TryLinkAudiobookToOwnedBookAsync(job, hints, lineage, ct).ConfigureAwait(false))
            {
                return;
            }

            await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.RetailNoMatch, ct: ct);
            await _people.EnrichPeopleWithoutMediaMatchAsync(job.EntityId, ct).ConfigureAwait(false);

            var titleHint = hints.GetValueOrDefault(MetadataFieldConstants.Title);

            // If the file has a placeholder title with no bridge IDs, route to a
            // dedicated PlaceholderTitle review trigger instead of the generic
            // RetailMatchFailed bucket — these items will never match retail.
            var placeholderTitle = PlaceholderTitleDetector.IsPlaceholder(titleHint)
                && !PlaceholderTitleDetector.HasBridgeId(hints);

            // A film with no movie match may exist on TMDB only as a TV title (miniseries, web series).
            // That is raised as a suggestion for the Review Queue and never applied automatically.
            var tvSuggestion = !placeholderTitle
                && mediaType == MediaType.Movies
                && string.Equals(job.EntityType, "MediaAsset", StringComparison.OrdinalIgnoreCase)
                    ? await _tvSuggester.FindMovieAsTvSuggestionAsync(
                        hints, titleHint, executionConfig, enabledProviders, ct).ConfigureAwait(false)
                    : null;

            if (placeholderTitle)
            {
                await _outcomeFactory.CreatePlaceholderTitleAsync(
                    job.EntityId, titleHint, ct);
            }
            else if (tvSuggestion is not null)
            {
                await _outcomeFactory.CreateMovieMatchedAsTvAsync(
                    job.EntityId, tvSuggestion, ct);
            }
            else
            {
                await _outcomeFactory.RecordRetailNoMatchAsync(
                    job.EntityId, job.MediaType, ct);
            }

            await _timeline.RecordRetailNoMatchAsync(
                job.EntityId, titleHint ?? "(unknown)", ct);

            _logger.LogInformation(
                "No retail match for entity {EntityId} — {CandidateCount} candidates evaluated, best score: {Score:F2}",
                job.EntityId, allCandidates.Count, bestScore);
        }
    }
}
