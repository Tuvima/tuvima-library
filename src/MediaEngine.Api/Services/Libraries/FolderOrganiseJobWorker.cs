using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion.Organise;
using MediaEngine.Storage;

namespace MediaEngine.Api.Services.Libraries;

/// <summary>
/// Runs the folder jobs (organising a folder, merging a folder, changing what a folder is) on the <c>folder_jobs</c> queue, one at a time, from the
/// durable operation table. A job that was running when the Engine stopped is picked up again on the next start: its ledger
/// says which files are done.
/// </summary>
public sealed class FolderOrganiseJobWorker : MediaOperationWorker
{
    private static readonly string[] JobTypes = [MediaOperationType.OrganiseFolder, MediaOperationType.MergeFolder, MediaOperationType.ChangeFolderKind];
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ReconcileEvery = TimeSpan.FromSeconds(30);

    private readonly IMediaOperationTracker _tracker;
    private readonly FolderOrganiseRunner _runner;
    private readonly FolderMergeRunner _mergeRunner;
    private readonly FolderJobService _jobs;
    private readonly FolderKindChangeRunner? _kindChangeRunner;
    private readonly OperationClaim _claim = new(OperationClaim.OwnerFor("folder-jobs"), JobTypes, BatchSize: 1, Lease: Lease);
    private DateTimeOffset _nextReconcile = DateTimeOffset.MinValue;

    public FolderOrganiseJobWorker(
        IMediaOperationRepository operations,
        WorkSignal signals,
        IMediaOperationTracker tracker,
        FolderOrganiseRunner runner,
        FolderMergeRunner mergeRunner,
        FolderJobService jobs,
        ILogger<FolderOrganiseJobWorker> logger,
        FolderKindChangeRunner? kindChangeRunner = null)
        : base(operations, signals, logger)
    {
        _tracker = tracker;
        _runner = runner;
        _mergeRunner = mergeRunner;
        _jobs = jobs;
        _kindChangeRunner = kindChangeRunner;
    }

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(5);

    protected override IReadOnlyList<string> OperationTypes => JobTypes;

    /// <summary>An idle worker still looks again when the periodic reconcile of the folder jobs is due.</summary>
    protected override TimeSpan SafetyNet
    {
        get
        {
            var untilReconcile = _nextReconcile - DateTimeOffset.UtcNow;
            return untilReconcile > TimeSpan.FromSeconds(1) ? untilReconcile : TimeSpan.FromSeconds(1);
        }
    }

    protected override async Task StartingAsync(CancellationToken ct)
    {
        try
        {
            await ReleaseAbandonedJobsAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The Engine is stopping: the loop does not start.
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not check for folder jobs left running by an earlier start.");
        }
    }

    protected override async Task<TimeSpan> PollAsync(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow >= _nextReconcile)
        {
            _nextReconcile = DateTimeOffset.UtcNow + ReconcileEvery;
            await _jobs.ReconcileAsync(ct).ConfigureAwait(false);
        }

        var leased = await ClaimAsync(_claim, ct).ConfigureAwait(false);
        if (leased.Count == 0)
        {
            return UntilWork;
        }

        await RunJobAsync(leased[0], ct).ConfigureAwait(false);
        return TimeSpan.Zero;
    }

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "The folder job worker hit an unexpected error and will try again.");

    /// <summary>
    /// Only this process runs folder jobs, so any job still marked leased or running when the Engine starts belongs to a
    /// run that no longer exists. It goes back in the queue and resumes from its ledger.
    /// </summary>
    private async Task ReleaseAbandonedJobsAsync(CancellationToken ct)
    {
        foreach (var operation in await Operations.GetQueueAsync(MediaOperationQueue.FolderJobs, 1000, ct).ConfigureAwait(false))
        {
            if (operation.OperationType is MediaOperationType.OrganiseFolder or MediaOperationType.MergeFolder or MediaOperationType.ChangeFolderKind
                && operation.Status is MediaOperationStatus.Leased or MediaOperationStatus.Running)
            {
                await Operations.InterruptIfRunningAsync(operation.Id, "The Engine restarted; resuming from where it stopped.", ct)
                    .ConfigureAwait(false);
                Logger.LogInformation("Folder job {OperationId} was running when the Engine stopped; it will resume.", operation.Id);
            }
        }
    }

    private async Task RunJobAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The job has no folder.", ct).ConfigureAwait(false) is not { } sourceId)
        {
            return;
        }

        var merging = operation.OperationType == MediaOperationType.MergeFolder;
        var changing = operation.OperationType == MediaOperationType.ChangeFolderKind;
        Logger.LogInformation("{Verb} folder {SourceId} (job {OperationId})", changing ? "Changing the kind of" : merging ? "Merging" : "Organising", sourceId, operation.Id);
        await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.Organising, operation.ProgressPercent, ct).ConfigureAwait(false);
        var host = new JobHost(operation, Operations, _tracker);
        try
        {
            var result = changing
                ? await RequireKindChangeRunner().RunAsync(operation.Id, sourceId, host, ct).ConfigureAwait(false)
                : merging
                ? await _mergeRunner.RunAsync(new FolderMergeJob(operation.Id, sourceId), host, ct).ConfigureAwait(false)
                : await _runner.RunAsync(new FolderOrganiseJob(operation.Id, sourceId), host, ct).ConfigureAwait(false);
            await SettleAsync(operation, sourceId, result, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The Engine is stopping. The ledger keeps the place; the job continues on the next start.
            // Only a job still running is released: one the person paused or cancelled meanwhile keeps that state.
            await InterruptOnStopAsync(operation, "The Engine stopped; the job resumes on the next start.").ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Verb} folder {SourceId} failed", changing ? "Changing the kind of" : merging ? "Merging" : "Organising", sourceId);
            await Operations.MarkFailedTerminalAsync(
                operation.Id,
                changing
                    ? "Changing what this folder is stopped because of an unexpected error. Files already changed stay changed; start the change again to finish the rest. See the Engine log."
                    : merging
                    ? "Merging stopped because of an unexpected error. What was already copied stays where it is. See the Engine log."
                    : "Organising stopped because of an unexpected error. See the Engine log.",
                ct).ConfigureAwait(false);
            await FinishAsync(operation, sourceId, completed: false, ct).ConfigureAwait(false);
        }
    }

    /// <summary>A job is over: the folder stops saying it is converting or merging.</summary>
    private Task FinishAsync(MediaOperation operation, Guid sourceId, bool completed, CancellationToken ct) =>
        operation.OperationType == MediaOperationType.ChangeFolderKind
            ? Task.CompletedTask // A kind change leaves no state on the folder row; its progress is the job's own.
            : operation.OperationType == MediaOperationType.MergeFolder
            ? _jobs.FinishMergeAsync(sourceId, operation.Id, completed, ct)
            : _jobs.FinishConversionAsync(sourceId, operation.Id, ct);

    private FolderKindChangeRunner RequireKindChangeRunner() =>
        _kindChangeRunner ?? throw new InvalidOperationException("The folder worker was built without the runner that changes what a folder is.");

    private async Task SettleAsync(MediaOperation operation, Guid sourceId, FolderOrganiseRunResult result, CancellationToken ct)
    {
        var merging = operation.OperationType == MediaOperationType.MergeFolder;
        switch (result.Stop)
        {
            case FolderOrganiseStop.Finished when operation.OperationType == MediaOperationType.ChangeFolderKind && result.Failed > 0:
                // Files that could not be changed are not a plain success: the job says so, and starting the change again retries them.
                await Operations.RecordProgressAsync(
                    operation.Id, result.Total, result.Completed, result.Failed, 100, ct: ct).ConfigureAwait(false);
                await Operations.MarkFailedTerminalAsync(
                    operation.Id,
                    await RequireKindChangeRunner().CompletionMessageAsync(operation.Id, result, ct).ConfigureAwait(false),
                    ct).ConfigureAwait(false);
                break;

            case FolderOrganiseStop.Finished:
                await Operations.RecordProgressAsync(
                    operation.Id, result.Total, result.Completed, result.Failed, 100, ct: ct).ConfigureAwait(false);
                await _tracker.MarkSucceededAsync(
                    operation.Id,
                    operation.OperationType == MediaOperationType.ChangeFolderKind
                        ? await RequireKindChangeRunner().CompletionMessageAsync(operation.Id, result, ct).ConfigureAwait(false)
                        : merging ? FolderJobService.MergeCompletionMessage(result) : FolderJobService.CompletionMessage(result),
                    ct: ct).ConfigureAwait(false);
                await FinishAsync(operation, sourceId, completed: true, ct).ConfigureAwait(false);
                break;

            case FolderOrganiseStop.Paused:
                // Pausing already set the status; nothing to settle.
                break;

            case FolderOrganiseStop.Cancelled:
                await FinishAsync(operation, sourceId, completed: false, ct).ConfigureAwait(false);
                break;

            case FolderOrganiseStop.TargetUnavailable:
                await Operations.MarkCancelledAsync(
                    operation.Id,
                    "The folder being merged into is no longer there or no longer managed, so Library stopped. What was already copied stays where it is; the log lists what remains in the source folder.",
                    ct).ConfigureAwait(false);
                await FinishAsync(operation, sourceId, completed: false, ct).ConfigureAwait(false);
                break;

            case FolderOrganiseStop.SourceNotManaged:
                await Operations.MarkCancelledAsync(
                    operation.Id,
                    merging
                        ? "The folder was switched to Read-only, so Library stopped moving its files. What was already moved stays in the target; the log lists what remains."
                        : "The folder was switched to Read-only, so Library stopped organising it. Nothing was undone.",
                    ct).ConfigureAwait(false);
                if (merging)
                {
                    await FinishAsync(operation, sourceId, completed: false, ct).ConfigureAwait(false);
                }

                break;

            default:
                await Operations.MarkFailedTerminalAsync(
                    operation.Id, "The folder is no longer part of your libraries.", ct).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>The runner's window onto the operation row: control in, progress out.</summary>
    private sealed class JobHost : IFolderOrganiseHost
    {
        private readonly MediaOperation _operation;
        private readonly IMediaOperationRepository _operations;
        private readonly IMediaOperationTracker _tracker;
        private int _lastTotal;

        public JobHost(MediaOperation operation, IMediaOperationRepository operations, IMediaOperationTracker tracker)
        {
            _operation = operation;
            _operations = operations;
            _tracker = tracker;
        }

        public async Task<FolderJobSignal> GetSignalAsync(CancellationToken ct)
        {
            var current = await _operations.GetByIdAsync(_operation.Id, ct).ConfigureAwait(false);
            return current?.Status switch
            {
                MediaOperationStatus.Leased or MediaOperationStatus.Running => FolderJobSignal.Continue,
                MediaOperationStatus.Cancelled => FolderJobSignal.Cancel,
                null => FolderJobSignal.Cancel,
                // Paused, or put back in the queue after being resumed too quickly: stop and let the queue decide.
                _ => FolderJobSignal.Pause,
            };
        }

        public async Task ReportProgressAsync(FolderOrganiseProgress progress, CancellationToken ct)
        {
            _lastTotal = progress.Total;
            var percent = progress.Total <= 0 ? 0 : (int)Math.Clamp(progress.Completed * 100L / progress.Total, 0, 99);
            await _tracker.ReportProgressAsync(
                _operation.Id, progress.Total, progress.Completed, progress.Failed, percent, Lease, ct).ConfigureAwait(false);
        }
    }
}
