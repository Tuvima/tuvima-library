using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Jobs;

namespace MediaEngine.Domain.Contracts;

public interface IMediaOperationRepository
{
    Task<MediaOperation> EnsureAsync(MediaOperation operation, CancellationToken ct = default);
    Task<MediaOperation?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<MediaOperation?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<MediaOperation?> GetActiveBySourcePathAsync(string sourcePath, CancellationToken ct = default);
    Task<MediaOperation?> GetLatestBySourcePathAsync(string sourcePath, CancellationToken ct = default);
    Task<IReadOnlyList<MediaOperation>> GetByEntityAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>The newest operation of this type for this entity that has not reached a terminal status (so also interrupted, paused, waiting to retry or failed but retryable);<see langword="null"/> when there is none.</summary>
    Task<MediaOperation?> GetNewestUnfinishedByEntityAsync(Guid entityId, string operationType, CancellationToken ct = default);
    Task<IReadOnlyList<MediaOperation>> GetByPluginAsync(string pluginId, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<MediaOperation>> GetQueueAsync(string? queueName, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<MediaOperation>> LeaseNextAsync(string workerName, IReadOnlyList<string> operationTypes, int batchSize, TimeSpan leaseDuration, CancellationToken ct = default);
    Task UpdateStageAsync(Guid id, string stage, int? progressPercent = null, CancellationToken ct = default);

    /// <summary>Records which entity (for an ingestion file, its media asset) the operation is about, once that is known. The status and stage are not touched.</summary>
    Task AttachEntityAsync(Guid id, Guid entityId, string entityKind, CancellationToken ct = default);

    Task HeartbeatAsync(Guid id, int? progressPercent = null, CancellationToken ct = default);
    Task MarkSucceededAsync(Guid id, string? resultSummary = null, CancellationToken ct = default);
    Task MarkNoResultAsync(Guid id, string? missingReason = null, string? resultSummary = null, CancellationToken ct = default);
    Task MarkMissingConfirmedAsync(Guid id, string? missingReason = null, CancellationToken ct = default);
    Task MarkBlockedAsync(Guid id, string reason, CancellationToken ct = default);
    Task MarkFailedRetryableAsync(Guid id, string error, DateTimeOffset nextRetryAt, CancellationToken ct = default);
    Task MarkFailedRetryableForOutcomeAsync(
        Guid id,
        string error,
        DateTimeOffset nextRetryAt,
        BackgroundJobOutcomeCategory category,
        CancellationToken ct = default)
        => MarkFailedRetryableAsync(id, error, nextRetryAt, ct);
    Task MarkFailedTerminalAsync(Guid id, string error, CancellationToken ct = default);
    Task MarkFailedTerminalForOutcomeAsync(
        Guid id,
        string error,
        BackgroundJobOutcomeCategory category,
        CancellationToken ct = default)
        => MarkFailedTerminalAsync(id, error, ct);
    Task MarkDeadLetteredAsync(Guid id, string error, CancellationToken ct = default);
    Task MarkCancelledAsync(Guid id, string? reason = null, CancellationToken ct = default);
    Task MarkInterruptedAsync(Guid id, string? reason = null, CancellationToken ct = default);
    Task RequeueAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Records how far a long job has got (items done, items that failed, a percentage) and keeps its lease and heartbeat
    /// fresh. It never changes the status, so a pause or cancel a person asked for in the meantime is not overwritten.
    /// </summary>
    Task RecordProgressAsync(
        Guid id,
        int itemsTotal,
        int itemsCompleted,
        int itemsFailed,
        int progressPercent,
        TimeSpan? extendLease = null,
        CancellationToken ct = default);

    /// <summary>Pauses a job that has not finished. Returns <see langword="false"/> when it already finished or is already paused.</summary>
    Task<bool> PauseAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Releases a job that is still running because its worker is stopping, so it is picked up again on the next start. A
    /// job that was paused, cancelled or finished in the meantime is left exactly as it is. Returns whether it was released.
    /// </summary>
    Task<bool> InterruptIfRunningAsync(Guid id, string? reason = null, CancellationToken ct = default);

    /// <summary>Puts a paused job back in the queue. Returns <see langword="false"/> when it was not paused.</summary>
    Task<bool> ResumePausedAsync(Guid id, CancellationToken ct = default);
    Task<int> ReclaimStuckAsync(TimeSpan stuckThreshold, CancellationToken ct = default);

    /// <summary>
    /// Start-up only. Hands back every claimed or running job whose last sign of life (heartbeat or update) is from before this
    /// Engine process started: only one Engine runs at a time, so such a job belongs to the Engine that just stopped, however
    /// fresh its heartbeat or long its lease. A job a worker claimed or updated since <paramref name="engineStartedAt"/> belongs
    /// to a live worker and is never touched. Returns how many were handed back.
    /// </summary>
    Task<int> ReclaimOrphanedByEarlierEngineAsync(DateTimeOffset engineStartedAt, CancellationToken ct = default);

    /// <summary>
    /// Resolves each interrupted Wikidata bridge task whose identity job has already moved past the bridge, which no worker
    /// picks up again because the identity job, not the task, drives that work: succeeded when the job went on with a resolved
    /// identity, no result when it ended without one. A task whose job still has the bridge ahead is left to be reused when
    /// that job runs. Returns how many were resolved.
    /// </summary>
    Task<int> CloseBridgeOperationsOfFinishedJobsAsync(CancellationToken ct = default);

    /// <summary>
    /// Hands back, while the Engine keeps running, a job a worker claimed and then lost: its lease has run out and its
    /// heartbeat is older than <paramref name="heartbeatGrace"/>. A job whose lease is still valid, or whose worker has
    /// reported in recently, is never touched, and neither is work that holds no worker lease. Returns how many were handed back.
    /// </summary>
    Task<int> ReclaimLapsedLeasesAsync(TimeSpan heartbeatGrace, CancellationToken ct = default);

    /// <summary>
    /// Keeps the claim a worker holds on these jobs alive: the lease runs <paramref name="leaseDuration"/> from now and the
    /// heartbeat is fresh. Only jobs still claimed by <paramref name="leaseOwner"/> are touched, so a job that finished, was
    /// paused or was handed to another worker is never revived. Returns how many were renewed.
    /// </summary>
    Task<int> RenewLeasesAsync(string leaseOwner, IReadOnlyCollection<Guid> ids, TimeSpan leaseDuration, CancellationToken ct = default);

    Task<IReadOnlyDictionary<string, int>> GetSummaryAsync(CancellationToken ct = default);
}
