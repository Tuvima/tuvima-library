using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>Queues a source refresh as a durable task (the shared task list), so it survives an Engine restart and never runs twice at once for one source.</summary>
public sealed class LiveTvRefreshQueue(IMediaOperationRepository operations)
{
    /// <summary>Queues a refresh unless one for this source is already waiting or running. Returns the task and whether it already existed.</summary>
    public async Task<(Guid OperationId, bool AlreadyQueued)> QueueAsync(Guid sourceId, CancellationToken ct)
    {
        var open = await operations.GetNewestUnfinishedByEntityAsync(sourceId, MediaOperationType.LiveTvSourceRefresh, ct).ConfigureAwait(false);
        if (open is not null)
        {
            return (open.Id, true);
        }

        var queued = await operations.EnsureAsync(new MediaOperation
        {
            OperationType = MediaOperationType.LiveTvSourceRefresh,
            OperationKind = MediaOperationKind.Maintenance,
            EntityId = sourceId,
            EntityKind = "LiveTvSource",
            Status = MediaOperationStatus.Queued,
            Stage = MediaOperationStage.Queued,
            QueueName = MediaOperationQueue.LiveTv,
            IdempotencyKey = $"{MediaOperationType.LiveTvSourceRefresh}:{sourceId:N}:{Guid.NewGuid():N}",
        }, ct).ConfigureAwait(false);
        return (queued.Id, false);
    }

    public async Task<bool> IsQueuedOrRunningAsync(Guid sourceId, CancellationToken ct) =>
        await operations.GetNewestUnfinishedByEntityAsync(sourceId, MediaOperationType.LiveTvSourceRefresh, ct).ConfigureAwait(false) is not null;
}
