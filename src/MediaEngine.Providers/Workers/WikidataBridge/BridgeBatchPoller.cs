using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Phase 1 of a batch (lease the jobs and mark them searching), then each later phase in turn; a batch that fails is reset for another try.</summary>
public sealed class BridgeBatchPoller
{
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IExternalLookupGuard _lookupGuard;
    private readonly IEnumerable<IExternalMetadataProvider> _providers;
    private readonly BridgeOperationRecorder _operations;
    private readonly BridgeResolutionSettings _settings;
    private readonly BridgeContextLoader _contextLoader;
    private readonly BridgeBatchResolver _batchResolver;
    private readonly BridgeBatchFinisher _batchFinisher;
    private readonly BridgeRetainedIdentity _retainedIdentity;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeBatchPoller(
        IIdentityJobRepository jobRepo,
        IExternalLookupGuard lookupGuard,
        IEnumerable<IExternalMetadataProvider> providers,
        BridgeOperationRecorder operations,
        BridgeResolutionSettings settings,
        BridgeContextLoader contextLoader,
        BridgeBatchResolver batchResolver,
        BridgeBatchFinisher batchFinisher,
        BridgeRetainedIdentity retainedIdentity,
        ILogger<WikidataBridgeWorker> logger)
    {
        _jobRepo = jobRepo;
        _lookupGuard = lookupGuard;
        _providers = providers;
        _operations = operations;
        _settings = settings;
        _contextLoader = contextLoader;
        _batchResolver = batchResolver;
        _batchFinisher = batchFinisher;
        _retainedIdentity = retainedIdentity;
        _logger = logger;
    }

    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(60);

    internal static bool ShouldResetBatchAfterFailure(Exception exception, CancellationToken ct) =>
        exception is not OperationCanceledException || !ct.IsCancellationRequested;

    internal async Task<int> PollCoreAsync(CancellationToken ct)
    {
        // ── Phase 1: Lease ────────────────────────────────────────────────────
        // Strict retail gate: only RetailMatched or RetailMatchedNeedsReview.
        // RetailNoMatch is NEVER included — enforced at the SQL level.

        var leased = await _jobRepo.LeaseNextAsync(
            $"WikidataBridgeWorker/{Guid.NewGuid():N}",
            [IdentityJobState.RetailMatched, IdentityJobState.RetailMatchedNeedsReview],
            _settings.GetBatchSize(),
            LeaseDuration,
            ct: ct);

        if (leased.Count == 0)
        {
            return 0;
        }

        // A file in a library that never looks anything up is closed here, before Wikidata is asked (Library setup D38).
        var jobs = await _lookupGuard.SettleBlockedJobsAsync(_jobRepo, leased, _logger, ct).ConfigureAwait(false);
        if (jobs.Count == 0)
        {
            return leased.Count;
        }

        _logger.LogInformation("Wikidata: leased {JobCount} job(s) for bridge resolution", jobs.Count);

        var operationByJobId = new Dictionary<Guid, MediaOperation?>();
        foreach (var job in jobs)
        {
            var operation = await _operations.EnsureBridgeOperationAsync(job, MediaOperationStage.Queued, ct).ConfigureAwait(false);
            operationByJobId[job.Id] = operation;
            await _operations.MarkBridgeCapabilityQueuedAsync(job, operation, ct).ConfigureAwait(false);
        }

        var reconAdapter = _providers
            .OfType<ReconciliationAdapter>()
            .FirstOrDefault();

        if (reconAdapter is null)
        {
            _logger.LogWarning("No ReconciliationAdapter available — cannot resolve bridge IDs");
            foreach (var j in jobs)
            {
                await _jobRepo.UpdateStateAsync(j.Id, IdentityJobState.QidNoMatch,
                    "No reconciliation adapter configured", ct);
                await _operations.MarkBridgeBlockedAsync(operationByJobId.GetValueOrDefault(j.Id), j, "No reconciliation adapter configured", ct).ConfigureAwait(false);
                await _retainedIdentity.TryOrganizeRetainedRetailIdentityAsync(j, ct);
            }

            return jobs.Count;
        }

        // An album is independent of the books, episodes and editions in this reservation.
        // Keep siblings together, with one shared host limiter and the same total lease budget.
        await Task.WhenAll(jobs.GroupBy(j => string.Equals(j.MediaType, nameof(MediaType.Music), StringComparison.OrdinalIgnoreCase))
            .Select(group => ResolveGroupAsync(group.ToList(), operationByJobId, reconAdapter, ct)));
        return jobs.Count;
    }

    private async Task ResolveGroupAsync(
        IReadOnlyList<IdentityJob> jobs,
        IReadOnlyDictionary<Guid, MediaOperation?> operationByJobId,
        ReconciliationAdapter reconAdapter,
        CancellationToken ct)
    {
        var searching = new List<IdentityJob>(jobs.Count);
        foreach (var job in jobs)
        {
            try { await _jobRepo.UpdateStateAsync(job.Id, IdentityJobState.BridgeSearching, ct: ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not transition job {JobId} to BridgeSearching", job.Id);
                continue;
            }
            searching.Add(job);
            await _operations.UpdateBridgeOperationStageAsync(operationByJobId.GetValueOrDefault(job.Id), MediaOperationStage.ProviderLookup, 10, BridgeIdentityDecisions.FindOwnedBookHandoffQid(job) is null ? "Searching Wikidata bridge IDs." : "Using the Wikidata identity from the owned book.", ct).ConfigureAwait(false);
            await _operations.MarkBridgeCapabilityRunningAsync(job, operationByJobId.GetValueOrDefault(job.Id), ct).ConfigureAwait(false);
        }

        if (searching.Count == 0)
        {
            return;
        }

        List<BridgeJobContext> contexts;

        try
        {
            var loaded = await _contextLoader.LoadAsync(searching, operationByJobId, ct);
            contexts = loaded.Contexts;
            await _batchResolver.ResolveAsync(contexts, loaded.LineagesByEntity, reconAdapter, ct);
        }
        catch (Exception ex) when (ShouldResetBatchAfterFailure(ex, ct))
        {
            _logger.LogError(ex,
                "Wikidata: batch resolution failed for {Count} job(s) — resetting for retry",
                searching.Count);

            // Reset all jobs from BridgeSearching back to their pre-lease state
            // so the next poll cycle can retry them.
            foreach (var job in searching)
            {
                try
                {
                    // job.State still holds the pre-BridgeSearching value (RetailMatched
                    // or RetailMatchedNeedsReview) because UpdateStateAsync only writes
                    // to the DB, not the in-memory IdentityJob object.
                    var resetState = Enum.TryParse<IdentityJobState>(job.State, true, out var s)
                        ? s
                        : IdentityJobState.RetailMatched;
                    await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                        _jobRepo,
                        job,
                        resetState,
                        ex,
                        _settings.GetExecutionSnapshot().Hydration,
                        ct);
                }
                catch (Exception resetEx)
                {
                    _logger.LogWarning(resetEx,
                        "Could not reset job {JobId} after batch failure", job.Id);
                }
            }

            return;
        }

        await _batchFinisher.FinishAsync(contexts, reconAdapter, ct);
    }
}
