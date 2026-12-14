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
/// The provider attempts of one retail job: the search, the scoring and the claim writes of each provider, including the configured hand-over and the book retries.
/// </summary>
public sealed class RetailProviderAttempts
{
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly IRetailMatchScoringService _retailScoring;
    private readonly RetailCandidateScorer _candidateScorer;
    private readonly RetailClaimWriter _claimWriter;
    private readonly RetailExecutionSettings _settings;
    private readonly ILogger<RetailMatchWorker> _logger;

    public RetailProviderAttempts(
        IEnumerable<IExternalMetadataProvider> providers,
        IRetailMatchScoringService retailScoring,
        RetailCandidateScorer candidateScorer,
        RetailClaimWriter claimWriter,
        RetailExecutionSettings settings,
        ILogger<RetailMatchWorker> logger)
    {
        _providers = providers;
        _retailScoring = retailScoring;
        _candidateScorer = candidateScorer;
        _claimWriter = claimWriter;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>
    /// Asks the enabled providers in turn (or in a waterfall) about the file, scores each answer, writes the claims of the accepted ones
    /// and keeps every candidate. A provider that fails is rolled back and counted, never fatal.
    /// </summary>
    internal async Task<RetailAttemptOutcome> RunAsync(
        IdentityJob job,
        MediaType mediaType,
        WorkLineage? lineage,
        PipelineExecutionSnapshot executionConfig,
        MediaTypePipeline pipeline,
        IReadOnlyList<string> enabledProviders,
        Dictionary<string, string> hints,
        CancellationToken ct,
        MusicAlbumManifestWriter? manifests = null)
    {
        var strategy = pipeline.Strategy;
        var hydrationConfig = executionConfig.Hydration;

        var retailAcceptThreshold = pipeline.Scoring.AutoAcceptThreshold
            ?? hydrationConfig.RetailAutoAcceptThreshold;
        var retailAmbiguousThreshold = pipeline.Scoring.AmbiguousThreshold
            ?? hydrationConfig.RetailAmbiguousThreshold;

        var allCandidates = new List<RetailMatchCandidate>();
        var tvdbSeriesIdByCandidate = new Dictionary<Guid, string>();
        RetailMatchCandidate? bestCandidate = null;
        var bestScore = 0.0;
        var providerRank = 0;
        var providerFailures = 0;
        DateTimeOffset? retryAt = null;
        var pauses = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        // Failures where the provider rejected our request (HTTP 4xx). When these are the only
        // failures the job consumes its poison budget instead of waiting for a provider forever.
        var rejectedProviderFailures = 0;
        var sequentialBridgeIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var acceptedIdentity = false;
        var reusedCompleteRelease = false;
        var acceptedEnrichmentProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var acceptedProviders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (configuredLanguage, configuredCountry, _) = _settings.GetConfiguredLocale();
        var fileLanguage = hints.GetValueOrDefault(MetadataFieldConstants.Language);
        var providerAttempts = enabledProviders
            .Select(providerName => new ProviderAttempt(
                pipeline.Providers.FirstOrDefault(entry =>
                    string.Equals(entry.Name, providerName, StringComparison.OrdinalIgnoreCase))
                    ?? new PipelineProviderEntry
                    {
                        Name = providerName,
                        Purpose = "identity"
                    },
                BuildSearchHints(mediaType, hints),
                AllowAcceptedTransition: true,
                HintSource: "file-hints"))
            .ToList();
        var attemptBudget = Math.Max(1, pipeline.MaxProviderAttempts);

        // Iterate providers per strategy
        for (var attemptIndex = 0;
             attemptIndex < providerAttempts.Count && providerRank < attemptBudget;
             attemptIndex++)
        {
            var attempt = providerAttempts[attemptIndex];
            if (attempt.HintSource == TitleAuthorRetryHintSource && acceptedIdentity)
            {
                continue;
            }

            var pipelineEntry = attempt.Entry;
            var providerName = pipelineEntry.Name;
            if (reusedCompleteRelease && IsEnrichmentPurpose(pipelineEntry.Purpose)
                && string.Equals(providerName, "apple_api", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var attemptHints = attempt.Hints;
            providerRank++;
            var isFallbackIdentityAttempt = pipelineEntry.UseAsIdentityFallback
                && !acceptedIdentity;
            if (pipelineEntry.RequiresIdentity
                && !acceptedIdentity
                && !isFallbackIdentityAttempt)
            {
                _logger.LogInformation(
                    "Provider {Provider} skipped for entity {EntityId} because its configured enrichment role requires an accepted identity",
                    providerName,
                    job.EntityId);
                continue;
            }

            var provider = _providers.FirstOrDefault(p =>
                string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));

            if (provider is null)
            {
                continue;
            }

            // A provider attempt only counts once its claims are persisted. If anything
            // after candidate selection fails (e.g. claim persistence), roll the attempt
            // back so the job retries instead of reporting a match that was never saved.
            RetailMatchCandidate? attemptCandidate = null;
            var bestCandidateBeforeAttempt = bestCandidate;
            var bestScoreBeforeAttempt = bestScore;
            var acceptedIdentityBeforeAttempt = acceptedIdentity;
            var acceptedProviderAddedByAttempt = false;
            var enrichmentProviderAddedByAttempt = false;

            try
            {
                var authorHint = attemptHints.GetValueOrDefault(MetadataFieldConstants.Author);
                var artistHint = attemptHints.GetValueOrDefault(MetadataFieldConstants.Artist);
                var composerHint = attemptHints.GetValueOrDefault(MetadataFieldConstants.Composer);
                if (mediaType == MediaType.Music)
                {
                    var creatorHint = GetMusicCreatorHint(attemptHints);
                    artistHint = creatorHint;
                    authorHint = StringHelpers.FirstNonBlank(authorHint, creatorHint);
                }

                // Build lookup request
                var lookupRequest = new ProviderLookupRequest
                {
                    EntityId = job.EntityId,
                    EntityType = EntityType.MediaAsset,
                    MediaType = mediaType,
                    Title = attemptHints.GetValueOrDefault(MetadataFieldConstants.Title),
                    Author = authorHint,
                    Year = attemptHints.GetValueOrDefault(MetadataFieldConstants.Year),
                    Narrator = attemptHints.GetValueOrDefault(MetadataFieldConstants.Narrator),
                    ShowName = attemptHints.GetValueOrDefault(MetadataFieldConstants.ShowName)
                        ?? attemptHints.GetValueOrDefault(MetadataFieldConstants.Series),
                    Album = attemptHints.GetValueOrDefault(MetadataFieldConstants.Album),
                    Artist = artistHint,
                    Composer = composerHint,
                    Director = attemptHints.GetValueOrDefault(MetadataFieldConstants.Director),
                    SeasonNumber = attemptHints.GetValueOrDefault(MetadataFieldConstants.SeasonNumber)
                        ?? attemptHints.GetValueOrDefault("season"),
                    EpisodeNumber = attemptHints.GetValueOrDefault(MetadataFieldConstants.EpisodeNumber)
                        ?? attemptHints.GetValueOrDefault("episode"),
                    TrackNumber = attemptHints.GetValueOrDefault(MetadataFieldConstants.TrackNumber),
                    Series = attemptHints.GetValueOrDefault(MetadataFieldConstants.Series),
                    Genre = attemptHints.GetValueOrDefault(MetadataFieldConstants.Genre),
                    Isbn = attemptHints.GetValueOrDefault(BridgeIdKeys.Isbn),
                    Asin = attemptHints.GetValueOrDefault(BridgeIdKeys.Asin),
                    Hints = attemptHints,
                    PriorProviderBridgeIds = strategy == ProviderStrategy.Sequential
                        ? sequentialBridgeIds : null,
                    Language = configuredLanguage,
                    FileLanguage = fileLanguage,
                    Country = configuredCountry,
                };

                _logger.LogInformation(
                    "Retail search: {Provider} for entity {EntityId} ({MediaType}) with title '{Title}', show '{ShowName}', season {Season}, episode {Episode}",
                    providerName, job.EntityId, mediaType, lookupRequest.Title, lookupRequest.ShowName,
                    lookupRequest.SeasonNumber, lookupRequest.EpisodeNumber);

                var reusedTrack = mediaType == MediaType.Music && manifests is not null && lineage is not null
                    && string.Equals(providerName, "musicbrainz", StringComparison.OrdinalIgnoreCase)
                    ? await manifests.TryReadTrackAsync(lineage, attemptHints, ct).ConfigureAwait(false)
                    : null;
                // Only the configured return to a provider after accepting a fallback needs
                // this wait. A cached release can still answer at once. Do not tie up a
                // worker for a long outage when the fallback already identified this file.
                if (reusedTrack is null && acceptedIdentity && !attempt.AllowAcceptedTransition
                    && pauses.TryGetValue(providerName, out var deadline))
                {
                    var remaining = deadline - DateTimeOffset.UtcNow;
                    if (remaining > TimeSpan.FromSeconds(5))
                    {
                        continue;
                    }

                    while (remaining > TimeSpan.Zero)
                    {
                        await Task.Delay((int)Math.Ceiling(remaining.TotalMilliseconds), ct).ConfigureAwait(false);
                        remaining = deadline - DateTimeOffset.UtcNow;
                    }
                }
                var claims = reusedTrack ?? await provider.FetchAsync(lookupRequest, ct);
                if (claims.Count == 0)
                {
                    continue;
                }

                // Extract candidate metadata from claims
                var candidateTitle = claims
                    .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Title,
                        StringComparison.OrdinalIgnoreCase))?.Value;
                var candidateAuthor = claims
                    .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Author,
                        StringComparison.OrdinalIgnoreCase))?.Value;
                var candidateYear = claims
                    .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Year,
                        StringComparison.OrdinalIgnoreCase))?.Value;

                var (structuralBonus, structuralEvidence) = ComputeSingleItemStructuralSignal(
                    mediaType, attemptHints, claims);
                structuralEvidence["provider_attempt"] = providerRank;
                structuralEvidence["provider_role"] = pipelineEntry.Purpose;
                structuralEvidence["hint_source"] = attempt.HintSource;
                var extendedMetadata = BuildCandidateExtendedMetadata(claims);

                // Score candidate
                var retailScore = _retailScoring.ScoreCandidate(
                    attemptHints, candidateTitle, candidateAuthor, candidateYear, mediaType,
                    extendedMetadata: extendedMetadata,
                    structuralBonus: structuralBonus);

                var decision = _candidateScorer.EvaluateDecision(
                    attemptHints,
                    candidateTitle,
                    candidateAuthor,
                    candidateYear,
                    retailScore,
                    retailScore.CompositeScore,
                    retailAcceptThreshold,
                    retailAmbiguousThreshold,
                    "single_item",
                    mediaType: mediaType,
                    extendedMetadata: extendedMetadata);

                // Extract bridge IDs from claims
                var bridgeIdsJson = BuildBridgeIdsJson(claims);

                // Build candidate record
                var candidate = new RetailMatchCandidate
                {
                    JobId = job.Id,
                    ProviderId = provider.ProviderId,
                    ProviderName = provider.Name,
                    ProviderItemId = claims
                        .FirstOrDefault(c => string.Equals(c.Key, "provider_item_id",
                            StringComparison.OrdinalIgnoreCase))?.Value,
                    Rank = providerRank,
                    Title = candidateTitle ?? "(unknown)",
                    Creator = candidateAuthor,
                    Year = candidateYear,
                    ScoreTotal = decision.FinalScore,
                    ScoreBreakdownJson = _candidateScorer.BuildScoreBreakdownJson(
                        retailScore,
                        decision,
                        "single_item",
                        structuralEvidence,
                        structuralBonus),
                    BridgeIdsJson = bridgeIdsJson,
                    Description = claims
                        .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.Description,
                            StringComparison.OrdinalIgnoreCase))?.Value,
                    ImageUrl = claims
                        .FirstOrDefault(c => string.Equals(c.Key, MetadataFieldConstants.CoverUrl,
                            StringComparison.OrdinalIgnoreCase))?.Value,
                    Outcome = decision.Outcome,
                };

                allCandidates.Add(candidate);
                attemptCandidate = candidate;
                if (claims.FirstOrDefault(c => string.Equals(c.Key, BridgeIdKeys.TvdbId, StringComparison.OrdinalIgnoreCase))
                    is { Value: { Length: > 0 } tvdbSeriesId })
                {
                    tvdbSeriesIdByCandidate[candidate.Id] = tvdbSeriesId;
                }

                var fallbackIdentityAccepted = isFallbackIdentityAttempt
                    && decision.Outcome == "AutoAccepted";
                if ((IsIdentityPurpose(pipelineEntry.Purpose) || isFallbackIdentityAttempt)
                    && decision.Outcome == "AutoAccepted")
                {
                    acceptedIdentity = true;
                }
                if (decision.Outcome == "AutoAccepted")
                {
                    acceptedProviderAddedByAttempt = acceptedProviders.Add(provider.Name);
                }

                // Track best candidate
                if (IsBetterCandidate(candidate, bestCandidate))
                {
                    bestScore = candidate.ScoreTotal;
                    bestCandidate = candidate;
                }

                claims = DropPeopleFromDoubtfulMusicAnswer(mediaType, decision.Outcome, claims);

                var shouldPersistProviderClaims = ShouldPersistProviderClaims(
                    decision,
                    pipelineEntry,
                    acceptedIdentity,
                    retailScore,
                    claims);

                // Persist claims if candidate is accepted/ambiguous, or if a configured
                // enrichment provider safely corroborates the accepted identity.
                if (shouldPersistProviderClaims)
                {
                    if (!isFallbackIdentityAttempt
                        && IsEnrichmentPurpose(pipelineEntry.Purpose))
                    {
                        enrichmentProviderAddedByAttempt = acceptedEnrichmentProviders.Add(provider.Name);
                    }

                    claims = await _claimWriter.PersistAttemptClaimsAsync(
                        job,
                        claims,
                        provider,
                        lineage,
                        strategy == ProviderStrategy.Sequential ? sequentialBridgeIds : null,
                        ct).ConfigureAwait(false);
                }

                if (reusedTrack is not null && acceptedIdentity && decision.Outcome == "AutoAccepted"
                    && reusedTrack.Any(c => c.Key == MetadataFieldConstants.CoverUrl))
                {
                    reusedCompleteRelease = true;
                    _logger.LogDebug("Music: reused the exact release and recording for {EntityId}", job.EntityId);
                }

                if (attempt.AllowAcceptedTransition
                    && fallbackIdentityAccepted
                    && pipelineEntry.AcceptedTransition is { } transition
                    && TransitionMatches(transition.When, fallbackIdentityAccepted))
                {
                    var targetEntry = pipeline.Providers.FirstOrDefault(entry =>
                        string.Equals(entry.Name, transition.Provider, StringComparison.OrdinalIgnoreCase));
                    var targetEnabled = targetEntry is not null
                        && enabledProviders.Contains(targetEntry.Name, StringComparer.OrdinalIgnoreCase);
                    if (targetEnabled)
                    {
                        var transitionHints = BuildTransitionHints(
                            attemptHints,
                            claims,
                            transition.HintFields);
                        var transitionAttempts = Math.Min(
                            transition.MaxAttempts,
                            Math.Max(0, attemptBudget - providerRank));
                        for (var transitionIndex = 0; transitionIndex < transitionAttempts; transitionIndex++)
                        {
                            providerAttempts.Insert(
                                attemptIndex + 1 + transitionIndex,
                                new ProviderAttempt(
                                    targetEntry!,
                                    new Dictionary<string, string>(transitionHints, StringComparer.OrdinalIgnoreCase),
                                    AllowAcceptedTransition: false,
                                    HintSource: $"accepted-candidate:{providerName}"));
                        }

                        _logger.LogInformation(
                            "Provider {Provider} accepted identity fallback for {EntityId}; scheduled {Count} configured reconciliation attempt(s) with {TargetProvider}",
                            providerName,
                            job.EntityId,
                            transitionAttempts,
                            transition.Provider);
                    }
                }

                // A store can answer an ISBN lookup with the wrong book (Apple does this for
                // some series). When that answer is rejected, search the same provider again
                // by title, author and series instead of giving up on the file.
                if (ShouldRetryWithoutIsbn(mediaType, attempt, decision.Outcome)
                    && providerRank < attemptBudget)
                {
                    var retryHints = new Dictionary<string, string>(attemptHints, StringComparer.OrdinalIgnoreCase);
                    retryHints.Remove(BridgeIdKeys.Isbn);
                    providerAttempts.Insert(
                        attemptIndex + 1,
                        new ProviderAttempt(
                            pipelineEntry,
                            retryHints,
                            attempt.AllowAcceptedTransition,
                            IsbnRejectedHintSource));

                    _logger.LogInformation(
                        "Provider {Provider} returned a rejected book for the file's ISBN on entity {EntityId} (title score {Score:F2}); retrying by title and author",
                        providerName,
                        job.EntityId,
                        retailScore.TitleScore);
                }

                // A book that was still not accepted gets one more search by title and author alone, so a wrong series name or ISBN in
                // the tags cannot keep a plain title from matching. It uses one attempt of the pipeline's own budget.
                else if (providerRank < attemptBudget
                    && BuildTitleAuthorRetryHints(mediaType, attempt.HintSource, attemptHints, decision.Outcome) is { } titleAuthorHints
                    && !providerAttempts.Any(other => other.HintSource == TitleAuthorRetryHintSource
                        && string.Equals(other.Entry.Name, pipelineEntry.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    // Added last, so every configured provider is still tried first; it is skipped if one of them accepted the book.
                    providerAttempts.Add(
                        new ProviderAttempt(
                            pipelineEntry,
                            titleAuthorHints,
                            attempt.AllowAcceptedTransition,
                            TitleAuthorRetryHintSource));

                    _logger.LogInformation(
                        "Provider {Provider} did not accept the book for entity {EntityId} ({Outcome}); retrying by title and author alone",
                        providerName,
                        job.EntityId,
                        decision.Outcome);
                }

                // Waterfall: stop after first accepted candidate
                if (strategy == ProviderStrategy.Waterfall && decision.Outcome == "AutoAccepted")
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                providerFailures++;
                if (ex is RateLimitedDependencyException { RetryAfter: { } pause })
                {
                    var until = DateTimeOffset.UtcNow.Add(pause);
                    pauses[providerName] = until;
                    if (retryAt is null || until > retryAt)
                    {
                        retryAt = until;
                    }
                }
                // Only genuine provider-side outages wait without consuming the poison
                // budget. Rejected requests and local faults (e.g. a claim write that
                // fails every time) must eventually stop retrying.
                var isTransientProviderFailure = ex is ProviderUnavailableException
                    or RateLimitedDependencyException
                    or TimeoutException
                    || (ex is HttpRequestException && ex is not ProviderRequestRejectedException);
                if (!isTransientProviderFailure)
                {
                    rejectedProviderFailures++;
                }

                if (attemptCandidate is not null)
                {
                    attemptCandidate.Outcome = "Rejected";
                    bestCandidate = bestCandidateBeforeAttempt;
                    bestScore = bestScoreBeforeAttempt;
                    acceptedIdentity = acceptedIdentityBeforeAttempt;
                    if (acceptedProviderAddedByAttempt)
                    {
                        acceptedProviders.Remove(provider.Name);
                    }

                    if (enrichmentProviderAddedByAttempt)
                    {
                        acceptedEnrichmentProviders.Remove(provider.Name);
                    }
                }

                _logger.LogWarning(ex,
                    "Provider {Provider} failed for entity {EntityId}; the attempt was rolled back and will be retried",
                    providerName, job.EntityId);
            }
        }

        return new RetailAttemptOutcome(
            allCandidates,
            tvdbSeriesIdByCandidate,
            bestCandidate,
            providerFailures,
            rejectedProviderFailures,
            sequentialBridgeIds,
            acceptedEnrichmentProviders,
            acceptedProviders, retryAt);
    }
}

/// <summary>What the provider attempts of one retail job found: every candidate, the best one and the failures, for the steps that settle the job.</summary>
internal sealed record RetailAttemptOutcome(
    List<RetailMatchCandidate> AllCandidates,
    Dictionary<Guid, string> TvdbSeriesIdByCandidate,
    RetailMatchCandidate? BestCandidate,
    int ProviderFailures,
    int RejectedProviderFailures,
    Dictionary<string, string> SequentialBridgeIds,
    HashSet<string> AcceptedEnrichmentProviders,
    HashSet<string> AcceptedProviders,
    DateTimeOffset? RetryAt = null);
