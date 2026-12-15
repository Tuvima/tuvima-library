using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Finishes each job of a batch, one at a time, and stops waiting for a job that never completes.</summary>
public sealed class BridgeBatchFinisher
{
    private readonly BridgeJobFinalizer _finalizer;
    private readonly BridgeResolutionSettings _settings;
    private readonly BridgeOperationRecorder _operations;
    private readonly IIdentityJobRepository _jobRepo;
    private readonly IWikidataCandidateRepository _candidateRepo;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeBatchFinisher(
        BridgeJobFinalizer finalizer,
        BridgeResolutionSettings settings,
        BridgeOperationRecorder operations,
        IIdentityJobRepository jobRepo,
        IWikidataCandidateRepository candidateRepo,
        ILogger<WikidataBridgeWorker> logger)
    {
        _finalizer = finalizer;
        _settings = settings;
        _operations = operations;
        _jobRepo = jobRepo;
        _candidateRepo = candidateRepo;
        _logger = logger;
    }

    /// <summary>Phase 6 of a batch: fetches each resolved ID once, finishes every job and writes the batch's candidates together.</summary>
    internal async Task FinishAsync(
        List<BridgeJobContext> contexts,
        ReconciliationAdapter reconAdapter,
        CancellationToken ct)
    {
        // ── Phase 6: Per-job finalisation ─────────────────────────────────────
        // E1 — QID dedup: group resolved non-music contexts by (QID, MediaType)
        // and call FetchAsync once per unique group. The fetched claims are stored
        // on all sibling contexts so the per-job finalisation path can apply them
        // without a second HTTP call (even if the adapter's response cache would
        // have served it from memory, this makes the dedup explicit and measurable).
        var resolvedContextsNeedingFetch = contexts
            .Where(ctx => ctx.ResolvedQid is not null
                && (ctx.MediaType != MediaType.Music || ctx.MatchedBy == "music_album"))
            .ToList();

        var qidGroups = resolvedContextsNeedingFetch
            .GroupBy(ctx => (ctx.ResolvedQid!, ctx.MediaType, ctx.LanguageHint, ctx.FileIsbn, ctx.NarratorHint))
            .ToList();

        var dedupSavings = 0;
        foreach (var group in qidGroups)
        {
            var siblings = group.ToList();
            var representative = siblings[0];

            IReadOnlyList<ProviderClaim>? sharedClaims = null;
            try
            {
                sharedClaims = await reconAdapter.FetchAsync(
                    new ProviderLookupRequest
                    {
                        EntityId = representative.Job.EntityId,
                        EntityType = EntityType.MediaAsset,
                        MediaType = representative.MediaType,
                        Title = representative.TitleHint,
                        Year = representative.YearHint,
                        PreResolvedQid = representative.ResolvedQid,
                        FileLanguage = representative.LanguageHint,
                        Isbn = representative.FileIsbn,
                        Narrator = representative.NarratorHint,
                    }, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "Wikidata QID dedup: FetchAsync failed for QID {Qid} ({MediaType})",
                    representative.ResolvedQid, representative.MediaType);
            }

            // Fan out the pre-fetched claims to all siblings. The representative gets
            // them too, so FinaliseJobAsync skips its own FetchAsync call for all
            // members of the group.
            foreach (var sibling in siblings)
            {
                sibling.PreFetchedClaims = sharedClaims;
            }

            if (siblings.Count > 1)
            {
                dedupSavings += siblings.Count - 1;
            }
        }

        if (dedupSavings > 0)
        {
            _logger.LogInformation(
                "Wikidata: QID dedup saved {Savings} FetchAsync call(s) across {Groups} unique QID group(s)",
                dedupSavings, qidGroups.Count(g => g.Count() > 1));
        }

        var allCandidates = new List<WikidataBridgeCandidate>();

        // A retail-matched book can still inherit its audiobook's confirmed identity and vice versa.
        // Commit successful matches before the finalizer checks the repository for a sibling. Keep
        // the existing validation, user vetoes and retry path, and never copy an uncommitted ID.
        foreach (var ctx in contexts.OrderBy(ctx => ctx.LookupFailure is null && !ctx.LookupSkipped
            && BridgeJobRules.ShouldAttemptSiblingVariantQid(ctx)))
        {
            try
            {
                if (ctx.LookupFailure is { } failure)
                {
                    throw failure;
                }

                await FinaliseJobWithWatchdogAsync(ctx, reconAdapter, allCandidates, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "WikidataBridgeWorker finalisation failed for job {JobId}", ctx.Job.Id);
                await IdentityJobRetryPolicy.ScheduleRetryOrDeadLetterAsync(
                        _jobRepo,
                        ctx.Job,
                        ctx.Job.State == nameof(IdentityJobState.RetailMatchedNeedsReview)
                            ? IdentityJobState.RetailMatchedNeedsReview : IdentityJobState.RetailMatched,
                        ex,
                        _settings.GetExecutionSnapshot().Hydration,
                        ct)
                    .ConfigureAwait(false);
                await _operations.MarkBridgeFailedAsync(ctx.Operation, ctx.Job, ex, terminal: !IdentityJobRetryPolicy.IsTransient(ex), ct).ConfigureAwait(false);
            }
        }

        // Batch-insert all candidates in one call.
        if (allCandidates.Count > 0)
        {
            await _candidateRepo.InsertBatchAsync(allCandidates, ct);
        }
    }

    // -------------------------------------------------------------------------
    // Per-job finalisation (Phase 6)
    // -------------------------------------------------------------------------

    /// <summary>
    /// How long finishing one job may take before the worker stops waiting for it. A job's finishing is database writes and
    /// lookups that normally take seconds; one that never completes used to hold the whole batch, and every job behind it,
    /// until its 60-minute lease ran out (speed: #1360, 58 quiet minutes with 761 jobs waiting).
    /// </summary>
    internal static readonly TimeSpan FinaliseJobTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Finishes one job, but stops waiting after <see cref="FinaliseJobTimeout"/>: the step it was in is logged and the
    /// job goes through the normal retry path, so the jobs behind it keep moving. Its candidates are added only when it
    /// finishes, so a job that is given up on cannot change the batch's list afterwards.
    /// </summary>
    private async Task FinaliseJobWithWatchdogAsync(
        BridgeJobContext ctx,
        ReconciliationAdapter reconAdapter,
        List<WikidataBridgeCandidate> allCandidates,
        CancellationToken ct)
    {
        var jobCandidates = new List<WikidataBridgeCandidate>();
        await RunWithStallWatchdogAsync(
                token => _finalizer.FinaliseJobAsync(ctx, reconAdapter, jobCandidates, token),
                FinaliseJobTimeout,
                () => ctx.Step,
                step => _logger.LogWarning(
                    "Wikidata: finishing job {JobId} ({MediaType}, '{Title}') took longer than {Minutes} minutes and was stopped while {Step}",
                    ctx.Job.Id,
                    ctx.MediaType,
                    ctx.TitleHint ?? ctx.AlbumHint ?? "(unknown)",
                    (int)FinaliseJobTimeout.TotalMinutes,
                    step),
                ct)
            .ConfigureAwait(false);

        allCandidates.AddRange(jobCandidates);
    }

    /// <summary>
    /// Runs <paramref name="work"/> but stops waiting for it after <paramref name="timeout"/>: the work is asked to cancel,
    /// <paramref name="onStalled"/> is told what it was doing, and a <see cref="TimeoutException"/> naming that step is
    /// thrown. Work that ignores cancellation is left to end on its own; any error it ends with is only observed.
    /// </summary>
    internal static async Task RunWithStallWatchdogAsync(
        Func<CancellationToken, Task> work,
        TimeSpan timeout,
        Func<string> currentStep,
        Action<string> onStalled,
        CancellationToken ct)
    {
        using var workCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = work(workCts.Token);

        try
        {
            await running.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) when (!running.IsCompleted)
        {
            var step = currentStep();
            onStalled(step);
            await workCts.CancelAsync().ConfigureAwait(false);

            // Reported above, so a later error from the abandoned work is only observed here.
            _ = running.ContinueWith(
                static finished => _ = finished.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            throw new TimeoutException(
                $"Finishing the Wikidata step took longer than {(int)timeout.TotalMinutes} minutes (stopped while {step}).");
        }
    }
}
