using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Jobs;

namespace MediaEngine.Api.Tests;

/// <summary>What one claim on the shared task list asked for.</summary>
internal sealed record RecordedLease(string Owner, string[] Types, int BatchSize, TimeSpan Duration, DateTimeOffset At);

/// <summary>What one renewal of held claims asked for.</summary>
internal sealed record RecordedRenewal(string Owner, Guid[] Ids, TimeSpan Duration);

/// <summary>
/// A hand-written spy over the real task list: every call goes to the real repository, and the calls a worker makes are written down
/// (the claim, each renewal, each finish) so a test can say exactly how a worker used the list. A lease can be made to throw.
/// </summary>
internal sealed class RecordingOperationRepository(IMediaOperationRepository inner, TimeProvider? clock = null) : IMediaOperationRepository
{
    private readonly object _sync = new();
    private int _failLeases;

    public List<RecordedLease> Leases { get; } = [];

    public List<RecordedRenewal> Renewals { get; } = [];

    /// <summary>Every call other than a claim or a renewal, as "Method" in the order made.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>Makes the next <paramref name="count"/> claims throw, the way a broken data store would.</summary>
    public void FailNextLeases(int count) => _failLeases = count;

    public int LeaseCount
    {
        get
        {
            lock (_sync)
            {
                return Leases.Count;
            }
        }
    }

    public RecordedLease[] LeaseSnapshot()
    {
        lock (_sync)
        {
            return [.. Leases];
        }
    }

    public int CallCount(string method)
    {
        lock (_sync)
        {
            return Calls.Count(call => call == method);
        }
    }

    private void Note(string method)
    {
        lock (_sync)
        {
            Calls.Add(method);
        }
    }

    public Task<IReadOnlyList<MediaOperation>> LeaseNextAsync(string workerName, IReadOnlyList<string> operationTypes, int batchSize, TimeSpan leaseDuration, CancellationToken ct = default)
    {
        lock (_sync)
        {
            Leases.Add(new RecordedLease(workerName, [.. operationTypes], batchSize, leaseDuration, (clock ?? TimeProvider.System).GetUtcNow()));
            if (_failLeases > 0)
            {
                _failLeases--;
                throw new InvalidOperationException("The task list could not be reached.");
            }
        }

        return inner.LeaseNextAsync(workerName, operationTypes, batchSize, leaseDuration, ct);
    }

    public Task<int> RenewLeasesAsync(string leaseOwner, IReadOnlyCollection<Guid> ids, TimeSpan leaseDuration, CancellationToken ct = default)
    {
        lock (_sync)
        {
            Renewals.Add(new RecordedRenewal(leaseOwner, [.. ids], leaseDuration));
        }

        return inner.RenewLeasesAsync(leaseOwner, ids, leaseDuration, ct);
    }

    public Task<MediaOperation> EnsureAsync(MediaOperation operation, CancellationToken ct = default) => inner.EnsureAsync(operation, ct);

    public Task<MediaOperation?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

    public Task<MediaOperation?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default) => inner.GetByIdempotencyKeyAsync(idempotencyKey, ct);

    public Task<MediaOperation?> GetActiveBySourcePathAsync(string sourcePath, CancellationToken ct = default) => inner.GetActiveBySourcePathAsync(sourcePath, ct);

    public Task<MediaOperation?> GetLatestBySourcePathAsync(string sourcePath, CancellationToken ct = default) => inner.GetLatestBySourcePathAsync(sourcePath, ct);

    public Task<IReadOnlyList<MediaOperation>> GetByEntityAsync(Guid entityId, CancellationToken ct = default) => inner.GetByEntityAsync(entityId, ct);

    public Task<MediaOperation?> GetNewestUnfinishedByEntityAsync(Guid entityId, string operationType, CancellationToken ct = default) =>
        inner.GetNewestUnfinishedByEntityAsync(entityId, operationType, ct);

    public Task<IReadOnlyList<MediaOperation>> GetByPluginAsync(string pluginId, int limit, CancellationToken ct = default) => inner.GetByPluginAsync(pluginId, limit, ct);

    public Task<IReadOnlyList<MediaOperation>> GetQueueAsync(string? queueName, int limit, CancellationToken ct = default) => inner.GetQueueAsync(queueName, limit, ct);

    public Task UpdateStageAsync(Guid id, string stage, int? progressPercent = null, CancellationToken ct = default)
    {
        Note(nameof(UpdateStageAsync));
        return inner.UpdateStageAsync(id, stage, progressPercent, ct);
    }

    public Task AttachEntityAsync(Guid id, Guid entityId, string entityKind, CancellationToken ct = default) => inner.AttachEntityAsync(id, entityId, entityKind, ct);

    public Task HeartbeatAsync(Guid id, int? progressPercent = null, CancellationToken ct = default)
    {
        Note(nameof(HeartbeatAsync));
        return inner.HeartbeatAsync(id, progressPercent, ct);
    }

    public Task MarkSucceededAsync(Guid id, string? resultSummary = null, CancellationToken ct = default)
    {
        Note(nameof(MarkSucceededAsync));
        return inner.MarkSucceededAsync(id, resultSummary, ct);
    }

    public Task MarkNoResultAsync(Guid id, string? missingReason = null, string? resultSummary = null, CancellationToken ct = default)
    {
        Note(nameof(MarkNoResultAsync));
        return inner.MarkNoResultAsync(id, missingReason, resultSummary, ct);
    }

    public Task MarkMissingConfirmedAsync(Guid id, string? missingReason = null, CancellationToken ct = default)
    {
        Note(nameof(MarkMissingConfirmedAsync));
        return inner.MarkMissingConfirmedAsync(id, missingReason, ct);
    }

    public Task MarkBlockedAsync(Guid id, string reason, CancellationToken ct = default)
    {
        Note(nameof(MarkBlockedAsync));
        return inner.MarkBlockedAsync(id, reason, ct);
    }

    public Task MarkFailedRetryableAsync(Guid id, string error, DateTimeOffset nextRetryAt, CancellationToken ct = default)
    {
        Note(nameof(MarkFailedRetryableAsync));
        return inner.MarkFailedRetryableAsync(id, error, nextRetryAt, ct);
    }

    public Task MarkFailedRetryableForOutcomeAsync(Guid id, string error, DateTimeOffset nextRetryAt, BackgroundJobOutcomeCategory category, CancellationToken ct = default)
    {
        Note(nameof(MarkFailedRetryableForOutcomeAsync));
        return inner.MarkFailedRetryableForOutcomeAsync(id, error, nextRetryAt, category, ct);
    }

    public Task MarkFailedTerminalAsync(Guid id, string error, CancellationToken ct = default)
    {
        Note(nameof(MarkFailedTerminalAsync));
        return inner.MarkFailedTerminalAsync(id, error, ct);
    }

    public Task MarkFailedTerminalForOutcomeAsync(Guid id, string error, BackgroundJobOutcomeCategory category, CancellationToken ct = default)
    {
        Note(nameof(MarkFailedTerminalForOutcomeAsync));
        return inner.MarkFailedTerminalForOutcomeAsync(id, error, category, ct);
    }

    public Task MarkDeadLetteredAsync(Guid id, string error, CancellationToken ct = default)
    {
        Note(nameof(MarkDeadLetteredAsync));
        return inner.MarkDeadLetteredAsync(id, error, ct);
    }

    public Task MarkCancelledAsync(Guid id, string? reason = null, CancellationToken ct = default)
    {
        Note(nameof(MarkCancelledAsync));
        return inner.MarkCancelledAsync(id, reason, ct);
    }

    public Task MarkInterruptedAsync(Guid id, string? reason = null, CancellationToken ct = default)
    {
        Note(nameof(MarkInterruptedAsync));
        return inner.MarkInterruptedAsync(id, reason, ct);
    }

    public Task RequeueAsync(Guid id, CancellationToken ct = default)
    {
        Note(nameof(RequeueAsync));
        return inner.RequeueAsync(id, ct);
    }

    public Task RecordProgressAsync(Guid id, int itemsTotal, int itemsCompleted, int itemsFailed, int progressPercent, TimeSpan? extendLease = null, CancellationToken ct = default) =>
        inner.RecordProgressAsync(id, itemsTotal, itemsCompleted, itemsFailed, progressPercent, extendLease, ct);

    public Task<bool> PauseAsync(Guid id, CancellationToken ct = default) => inner.PauseAsync(id, ct);

    public Task<bool> InterruptIfRunningAsync(Guid id, string? reason = null, CancellationToken ct = default)
    {
        Note(nameof(InterruptIfRunningAsync));
        return inner.InterruptIfRunningAsync(id, reason, ct);
    }

    public Task<bool> ResumePausedAsync(Guid id, CancellationToken ct = default) => inner.ResumePausedAsync(id, ct);

    public Task<int> ReclaimStuckAsync(TimeSpan stuckThreshold, CancellationToken ct = default) => inner.ReclaimStuckAsync(stuckThreshold, ct);

    public Task<int> ReclaimOrphanedByEarlierEngineAsync(DateTimeOffset engineStartedAt, CancellationToken ct = default) => inner.ReclaimOrphanedByEarlierEngineAsync(engineStartedAt, ct);

    public Task<int> CloseBridgeOperationsOfFinishedJobsAsync(CancellationToken ct = default) => inner.CloseBridgeOperationsOfFinishedJobsAsync(ct);

    public Task<int> ReclaimLapsedLeasesAsync(TimeSpan heartbeatGrace, CancellationToken ct = default) => inner.ReclaimLapsedLeasesAsync(heartbeatGrace, ct);

    public Task<IReadOnlyDictionary<string, int>> GetSummaryAsync(CancellationToken ct = default) => inner.GetSummaryAsync(ct);
}
