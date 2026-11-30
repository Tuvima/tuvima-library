using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Api.Services;

/// <summary>
/// What a worker asks the shared task list (<c>media_operations</c>) for in one claim.
/// </summary>
/// <param name="Owner">Who is claiming. Written to each claimed task as its lease owner, so the text is a stored name and never changes.</param>
/// <param name="Types">The kinds of task this worker takes.</param>
/// <param name="BatchSize">How many tasks one claim takes at most.</param>
/// <param name="Lease">How long a claim lasts before the Engine's rescue of lost tasks may hand the task back.</param>
public readonly record struct OperationClaim(string Owner, IReadOnlyList<string> Types, int BatchSize, TimeSpan Lease)
{
    /// <summary>The owner text for a worker's own suffix: the machine name, a colon, then the suffix (for example <c>:text-tracks</c>).</summary>
    public static string OwnerFor(string suffix) => Environment.MachineName + ":" + suffix;
}

/// <summary>
/// Owns the lifecycle every worker over the shared task list has in common: the loop of claim, work, finish and wait, the way an
/// unexpected failure is logged and waited out, and the helpers for claiming, keeping a batch's claims alive and finishing a task. A
/// worker supplies only its own work (<see cref="PollAsync"/>) and its own numbers, the way the identity pipeline's stages do with
/// <see cref="PipelineStageHostedService{TWorker}"/>. A worker that takes tasks from <c>media_operations</c> derives from this class; a
/// guardrail fails a new one that does not.
/// </summary>
public abstract class MediaOperationWorker : BackgroundService
{
    protected MediaOperationWorker(IMediaOperationRepository operations, ILogger logger)
    {
        Operations = operations;
        Logger = logger;
    }

    /// <summary>The shared task list.</summary>
    protected IMediaOperationRepository Operations { get; }

    protected ILogger Logger { get; }

    /// <summary>How long to wait after a pass failed unexpectedly.</summary>
    protected abstract TimeSpan FailureWait { get; }

    /// <summary>
    /// One pass: claim, work, finish. Returns how long to wait before the next pass (zero when there may be more to do now).
    /// A failure thrown from here is logged and waited out; the queued work is retried.
    /// </summary>
    protected abstract Task<TimeSpan> PollAsync(CancellationToken ct);

    /// <summary>Writes the worker's own line when a pass failed unexpectedly.</summary>
    protected abstract void LogPollFailure(Exception exception);

    /// <summary>Work done once before the first pass.</summary>
    protected virtual Task StartingAsync(CancellationToken ct) => Task.CompletedTask;

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await StartingAsync(stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var wait = await PollAsync(stoppingToken).ConfigureAwait(false);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogPollFailure(ex);
                await Task.Delay(FailureWait, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Claims up to a batch of tasks.</summary>
    protected Task<IReadOnlyList<MediaOperation>> ClaimAsync(OperationClaim claim, CancellationToken ct) =>
        Operations.LeaseNextAsync(claim.Owner, claim.Types, claim.BatchSize, claim.Lease, ct);

    /// <summary>
    /// Works through a claimed batch one task at a time, keeping the claim on every task not yet finished alive while it does, so the
    /// Engine's rescue of lost tasks never takes one from a worker that is still going (<see cref="LeasedBatchRunner"/>).
    /// </summary>
    protected Task WorkBatchAsync(OperationClaim claim, IReadOnlyList<MediaOperation> leased, Func<MediaOperation, Task> work, CancellationToken ct) =>
        LeasedBatchRunner.RunAsync(Operations, Logger, claim.Owner, leased, claim.Lease, work, ct);

    /// <summary>Claims a batch and works through it with the claims kept alive. Returns how many tasks were handled.</summary>
    protected async Task<int> ClaimAndWorkBatchAsync(OperationClaim claim, Func<MediaOperation, Task> work, CancellationToken ct)
    {
        var leased = await ClaimAsync(claim, ct).ConfigureAwait(false);
        await WorkBatchAsync(claim, leased, work, ct).ConfigureAwait(false);
        return leased.Count;
    }

    /// <summary>
    /// The task's target, or <see langword="null"/> after the task was finished for good because it names none.
    /// </summary>
    protected async Task<Guid?> TargetOrFailAsync(MediaOperation operation, string noTargetMessage, CancellationToken ct)
    {
        if (operation.EntityId is { } target)
        {
            return target;
        }

        await Operations.MarkFailedTerminalAsync(operation.Id, noTargetMessage, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>Puts the task back to wait, to be claimed again once <paramref name="after"/> has passed.</summary>
    protected Task RetryLaterAsync(MediaOperation operation, string error, TimeSpan after, CancellationToken ct) =>
        Operations.MarkFailedRetryableAsync(operation.Id, error, DateTimeOffset.UtcNow.Add(after), ct);

    /// <summary>
    /// Records a failed try: the task waits to be tried again, unless this was the last try its worker allows, when it ends for good.
    /// The queue counts a claim and a retry as two tries each and a wait for a missing tool as one too; the poison count only grows
    /// when the work really ran and failed, so it is the count of real tries already made.
    /// </summary>
    protected async Task FailOrGiveUpAsync(MediaOperation operation, string error, TimeSpan retryAfter, int giveUpAfterAttempts, CancellationToken ct)
    {
        if (operation.PoisonAttemptCount + 1 >= giveUpAfterAttempts)
        {
            await Operations.MarkFailedTerminalAsync(operation.Id, error, ct).ConfigureAwait(false);
        }
        else
        {
            await RetryLaterAsync(operation, error, retryAfter, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The Engine is stopping while a task is running: hands it back so the next start picks it up. A task a person paused or
    /// cancelled meanwhile keeps that state.
    /// </summary>
    protected Task InterruptOnStopAsync(MediaOperation operation, string reason) =>
        Operations.InterruptIfRunningAsync(operation.Id, reason, CancellationToken.None);
}
