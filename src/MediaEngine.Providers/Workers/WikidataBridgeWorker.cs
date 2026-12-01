using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Workers.WikidataBridge;

namespace MediaEngine.Providers.Workers;

/// <summary>
/// Stage 2: Wikidata Bridge Resolution.
/// Leases jobs in <see cref="IdentityJobState.RetailMatched"/> or
/// <see cref="IdentityJobState.RetailMatchedNeedsReview"/> state.
/// Never processes <see cref="IdentityJobState.RetailNoMatch"/> — the strict retail gate.
///
/// Uses bridge IDs from Stage 1 to find the canonical Wikidata entity (QID).
/// If bridge IDs do not resolve, the item keeps retail metadata and remains
/// eligible for review or later recheck.
///
/// This is a plain service — the Api layer wraps it in a <c>BackgroundService</c>.
/// Each step of the stage is its own part in <c>Workers/WikidataBridge</c> (health pass WP20); this class
/// is the public surface that hands a poll, a single job, a manual fetch or a preview to the part that owns it.
/// </summary>
public sealed class WikidataBridgeWorker
{
    private readonly IEnrichmentConcurrencyLimiter _concurrency;
    private readonly BridgeBatchPoller _poller;
    private readonly BridgeSingleJobResolver _singleJob;
    private readonly BridgeManualPropertyFetch _propertyFetch;
    private readonly BridgeMatchPreview _preview;

    public WikidataBridgeWorker(
        IEnrichmentConcurrencyLimiter concurrencyLimiter,
        BridgeBatchPoller poller,
        BridgeSingleJobResolver singleJob,
        BridgeManualPropertyFetch propertyFetch,
        BridgeMatchPreview preview)
    {
        _concurrency = concurrencyLimiter;
        _poller = poller;
        _singleJob = singleJob;
        _propertyFetch = propertyFetch;
        _preview = preview;
    }

    /// <summary>
    /// Polls for <see cref="IdentityJobState.RetailMatched"/> and
    /// <see cref="IdentityJobState.RetailMatchedNeedsReview"/> jobs.
    /// Returns the number of jobs processed.
    ///
    /// PollAsync runs in six phases so that N jobs produce far fewer than N Wikidata calls:
    ///
    ///   Phase 1 — Lease: lease up to the configured batch size.
    ///   Phase 2 — Load context: batch-fetch bridge IDs and canonical values
    ///             for all jobs in two SQL queries (vs N×2 previously).
    ///   Phase 3 — Build job contexts: assemble per-job working DTOs and
    ///             compute the grouping key (bridge signature or title+author).
    ///   Phase 4 — Resolve QIDs: a single
    ///             <see cref="Adapters.ReconciliationAdapter.ResolveBatchAsync"/> call.
    ///             The adapter internally groups by music album, primary bridge
    ///             ID, and text signature so N jobs produce far fewer than N
    ///             Wikidata calls.
    ///   Phase 5 — Distribute results: propagate each group's resolved QID and
    ///             claims to all sibling jobs in that group.
    ///   Phase 6 — Per-job finalisation: persist candidates, update job state,
    ///             and trigger full property fetch (FetchAsync with PreResolvedQid).
    ///             The adapter's response cache ensures jobs sharing a QID hit the
    ///             cache on the second and subsequent FetchAsync calls.
    /// </summary>
    public Task<int> PollAsync(CancellationToken ct) =>
        _concurrency.RunAsync(
            EnrichmentWorkKind.Wikidata,
            _poller.PollCoreAsync,
            ct);

    /// <summary>
    /// Processes a single identity job synchronously — used by
    /// <see cref="Services.SynchronousIdentityPipelineService"/> when a single asset needs
    /// Stage 2 resolution without waiting for the next background poll.
    /// </summary>
    internal Task ProcessJobAsync(IdentityJob job, CancellationToken ct) => _singleJob.ProcessJobAsync(job, ct);

    /// <summary>
    /// Fetches full Wikidata properties for an already-resolved QID and persists
    /// claims + canonical values. Called by the synchronous pipeline when the
    /// user manually selects a QID (bypassing normal Stage 2 resolution).
    /// </summary>
    internal Task FetchAndPersistPropertiesAsync(Guid entityId, string qid, string mediaTypeStr, CancellationToken ct) =>
        _propertyFetch.FetchAndPersistPropertiesAsync(entityId, qid, mediaTypeStr, ct);

    /// <summary>Runs an entity-scoped, read-only preview through the exact Stage 2 resolver used by automatic ingestion.</summary>
    internal Task<SearchUniverseResult> PreviewCandidatesAsync(
        Guid entityId,
        string requestedMediaType,
        string? queryOverride,
        IReadOnlyDictionary<string, string>? evidenceOverrides,
        int maxCandidates,
        CancellationToken ct = default) =>
        _preview.PreviewCandidatesAsync(entityId, requestedMediaType, queryOverride, evidenceOverrides, maxCandidates, ct);
}
