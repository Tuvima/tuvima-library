using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Jobs;
using Microsoft.Extensions.Logging;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Workers.WikidataBridge;

/// <summary>Keeps the Wikidata bridge operation and the capability row for one job up to date as the job moves through the stage.</summary>
public sealed class BridgeOperationRecorder
{
    private readonly IMediaOperationTracker _operationTracker;
    private readonly IEntityCapabilityStateRepository _capabilityStates;
    private readonly ILogger<WikidataBridgeWorker> _logger;

    public BridgeOperationRecorder(
        IMediaOperationTracker operationTracker,
        IEntityCapabilityStateRepository capabilityStates,
        ILogger<WikidataBridgeWorker> logger)
    {
        _operationTracker = operationTracker;
        _capabilityStates = capabilityStates;
        _logger = logger;
    }

    internal async Task<MediaOperation?> EnsureBridgeOperationAsync(IdentityJob job, string stage, CancellationToken ct)
    {
        try
        {
            return await _operationTracker.EnsureQueuedAsync(new MediaOperation
            {
                OperationType = MediaOperationType.IdentityWikidataBridge,
                OperationKind = MediaOperationKind.Identity,
                EntityId = job.EntityId,
                EntityKind = "asset",
                CapabilityId = CapabilityId.IdentityWikidataBridge,
                CapabilityVersion = WikidataLibraryInfo.PackageVersion,
                ProviderId = "wikidata",
                Status = MediaOperationStatus.Queued,
                Stage = stage,
                QueueName = "identity",
                IdempotencyKey = $"identity:{job.EntityId}:wikidata_bridge:{WikidataLibraryInfo.PackageVersion}"
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not ensure Wikidata bridge operation for job {JobId}", job.Id);
            return null;
        }
    }

    internal async Task UpdateBridgeOperationStageAsync(
        MediaOperation? operation,
        string stage,
        int progressPercent,
        string message,
        CancellationToken ct,
        object? detail = null)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await _operationTracker.UpdateStageAsync(operation.Id, stage, progressPercent, message, detail, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not update Wikidata bridge operation {OperationId}", operation.Id);
        }
    }

    internal async Task MarkBridgeSucceededAsync(MediaOperation? operation, IdentityJob job, string qid, CancellationToken ct)
    {
        if (operation is not null)
        {
            try
            {
                await _operationTracker.MarkSucceededAsync(operation.Id, $"Resolved QID {qid}", new { qid }, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not complete Wikidata bridge operation {OperationId}", operation.Id);
            }
        }

        await _capabilityStates.MarkSucceededAsync(job.EntityId, CapabilityId.IdentityWikidataBridge, null,
            new CapabilityStateResult(
                Source: "wikidata",
                Confidence: 1.0,
                ArtifactCount: 1,
                ArtifactSummary: qid,
                ResultSummary: $"Resolved QID {qid}",
                OperationId: operation?.Id), ct).ConfigureAwait(false);
    }

    internal async Task MarkBridgeNoResultAsync(MediaOperation? operation, IdentityJob job, string reason, CancellationToken ct)
    {
        if (operation is not null)
        {
            try { await _operationTracker.MarkNoResultAsync(operation.Id, reason, null, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not mark Wikidata bridge operation no-result {OperationId}", operation.Id);
            }
        }

        await _capabilityStates.MarkNoResultAsync(job.EntityId, CapabilityId.IdentityWikidataBridge, null, reason, ct).ConfigureAwait(false);
    }

    internal async Task MarkBridgeBlockedAsync(MediaOperation? operation, IdentityJob job, string reason, CancellationToken ct)
    {
        if (operation is not null)
        {
            try { await _operationTracker.MarkBlockedAsync(operation.Id, reason, null, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not mark Wikidata bridge operation blocked {OperationId}", operation.Id);
            }
        }

        await _capabilityStates.MarkBlockedAsync(job.EntityId, CapabilityId.IdentityWikidataBridge, null, reason, ct).ConfigureAwait(false);
    }

    internal async Task MarkBridgeFailedAsync(MediaOperation? operation, IdentityJob job, Exception exception, bool terminal, CancellationToken ct)
    {
        var category = BackgroundJobOutcomeClassifier.Classify(exception, ct);
        var policy = BackgroundJobOutcomePolicy.For(category);
        var effectiveTerminal = policy.IsTerminal || (terminal && policy.ConsumesPoisonBudget);
        if (operation is not null)
        {
            try
            {
                await _operationTracker.MarkFailedAsync(operation.Id, exception, terminal, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not mark Wikidata bridge operation failed {OperationId}", operation.Id);
            }
        }

        await _capabilityStates.MarkFailedForOutcomeAsync(
                job.EntityId,
                CapabilityId.IdentityWikidataBridge,
                null,
                exception.Message,
                effectiveTerminal,
                category,
                ct)
            .ConfigureAwait(false);
    }

    internal async Task MarkBridgeCapabilityQueuedAsync(IdentityJob job, MediaOperation? operation, CancellationToken ct)
    {
        await _capabilityStates.EnsureAsync(new EntityCapabilityState
        {
            EntityId = job.EntityId,
            EntityKind = "asset",
            MediaType = job.MediaType,
            CapabilityId = CapabilityId.IdentityWikidataBridge,
            CapabilityKind = MediaOperationKind.Identity,
            CapabilityVersion = WikidataLibraryInfo.PackageVersion,
            Status = EntityCapabilityStatus.Queued,
            Requiredness = CapabilityRequiredness.Optional,
            LastOperationId = operation?.Id
        }, ct).ConfigureAwait(false);

        if (operation is not null)
        {
            await _capabilityStates.MarkQueuedAsync(job.EntityId, CapabilityId.IdentityWikidataBridge, null, operation.Id, ct).ConfigureAwait(false);
        }
    }

    internal async Task MarkBridgeCapabilityRunningAsync(IdentityJob job, MediaOperation? operation, CancellationToken ct)
    {
        if (operation is not null)
        {
            await _capabilityStates.MarkRunningAsync(job.EntityId, CapabilityId.IdentityWikidataBridge, null, operation.Id, ct).ConfigureAwait(false);
        }
    }
}
