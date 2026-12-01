using System.Text.Json;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The record of each file as it moves through the ingestion pipeline: its durable operation, the progress shown, the activity line and the live message.</summary>
public sealed class IngestionOperations
{
    private readonly IMediaOperationTracker _operationTracker;
    private readonly IMediaOperationRepository _operationRepository;
    private readonly IMediaAssetRepository _assetRepo;
    private readonly HashDedupeStageDependencies _hashStageDependencies;
    private readonly IngestionVaultGuard _vaultGuard;
    private readonly IIngestionLogScribe _ingestionLogScribe;
    private readonly IEventPublisher _publisher;
    private readonly ISystemActivityRepository _activityRepo;
    private readonly IngestionIntakeState _state;
    private readonly ILogger<IngestionEngine> _logger;

    public IngestionOperations(
        IMediaOperationTracker operationTracker,
        IMediaOperationRepository operationRepository,
        IMediaAssetRepository assetRepo,
        HashDedupeStageDependencies hashStageDependencies,
        IngestionVaultGuard vaultGuard,
        IIngestionLogScribe ingestionLogScribe,
        IEventPublisher publisher,
        ISystemActivityRepository activityRepo,
        IngestionIntakeState state,
        ILogger<IngestionEngine> logger)
    {
        _operationTracker = operationTracker;
        _operationRepository = operationRepository;
        _assetRepo = assetRepo;
        _hashStageDependencies = hashStageDependencies;
        _vaultGuard = vaultGuard;
        _ingestionLogScribe = ingestionLogScribe;
        _publisher = publisher;
        _activityRepo = activityRepo;
        _state = state;
        _logger = logger;
    }

    /// <summary>The one intake decision every way in shares (start-up scan, live events, sweep, Scan now); see <see cref="IntakeDecider"/>.</summary>
    internal Task<IntakeDecision> DecideIntakeAsync(string path, CancellationToken ct) =>
        new IntakeDecider(_operationRepository, _assetRepo, _hashStageDependencies.FileHashCache, _logger).DecideAsync(path, ct);

    internal async Task RequeueTrackedIngestionOperationAsync(MediaOperation operation, CancellationToken ct)
    {
        if (IsTerminalMediaOperation(operation))
        {
            return;
        }

        try
        {
            await _operationRepository.RequeueAsync(operation.Id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable ingestion operation requeue failed for {OperationId}", operation.Id);
        }
    }

    internal static bool IsTerminalMediaOperation(MediaOperation operation) => IntakeDecider.IsTerminal(operation);

    internal async Task<MediaOperation?> EnsureIngestionOperationAsync(
        FileEvent evt,
        string stage,
        CancellationToken ct)
    {
        try
        {
            // No work row is made for a file in a Vault library: such rows feed the live ingestion numbers and the activity strip,
            // which would otherwise show that a private file was found (Videos spec D17, D32).
            if (await _vaultGuard.IsVaultFilePathAsync(evt.Path, ct).ConfigureAwait(false))
            {
                return null;
            }

            return await _operationTracker.EnsureQueuedAsync(new MediaOperation
            {
                OperationType = MediaOperationType.IngestionFile,
                OperationKind = MediaOperationKind.Ingestion,
                SourcePath = Path.GetFullPath(evt.Path),
                Status = stage == MediaOperationStage.Discovered ? MediaOperationStatus.Pending : MediaOperationStatus.Queued,
                Stage = stage,
                QueueName = "ingestion",
                IdempotencyKey = BuildIngestionOperationKey(evt.Path)
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable ingestion operation ensure failed for {Path}", evt.Path);
            return null;
        }
    }

    internal async Task<MediaOperation?> EnsureIngestionOperationAsync(
        IngestionCandidate candidate,
        string stage,
        CancellationToken ct)
    {
        try
        {
            if (await _vaultGuard.IsVaultPathAsync(candidate, ct).ConfigureAwait(false))
            {
                return null;
            }

            return await _operationTracker.EnsureQueuedAsync(new MediaOperation
            {
                OperationType = MediaOperationType.IngestionFile,
                OperationKind = MediaOperationKind.Ingestion,
                SourcePath = Path.GetFullPath(candidate.Path),
                Status = MediaOperationStatus.Queued,
                Stage = stage,
                QueueName = "ingestion",
                IdempotencyKey = BuildIngestionOperationKey(candidate.Path)
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable ingestion operation ensure failed for {Path}", candidate.Path);
            return null;
        }
    }

    internal async Task UpdateOperationStageAsync(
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
            _logger.LogDebug(ex, "Durable operation stage update failed for {OperationId}", operation.Id);
        }
    }

    /// <summary>
    /// Links the file's durable operation to its media asset the moment the asset is known (newly registered, or the
    /// existing asset a duplicate or same-path re-detection resolves to), so the live ingestion numbers can follow the
    /// file from intake into identity.
    /// </summary>
    internal async Task AttachOperationAssetAsync(MediaOperation? operation, Guid assetId, CancellationToken ct)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await _operationRepository
                .AttachEntityAsync(operation.Id, assetId, EntityType.MediaAsset.ToString(), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Durable operation asset link failed for {OperationId}", operation.Id);
        }
    }

    internal async Task CompleteOperationAsync(MediaOperation? operation, string? summary, CancellationToken ct)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await _operationTracker.MarkSucceededAsync(operation.Id, summary, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable operation completion failed for {OperationId}", operation.Id);
        }
    }

    internal async Task NoResultOperationAsync(MediaOperation? operation, string reason, CancellationToken ct)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await _operationTracker.MarkNoResultAsync(operation.Id, reason, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable operation no-result update failed for {OperationId}", operation.Id);
        }
    }

    /// <summary>The reason shown when a file the Engine had noticed was gone before its intake could read it.</summary>
    internal const string VanishedFileReason =
        "The file was detected but is no longer available. It may have been moved, deleted, or locked before ingestion could read it.";

    /// <summary>
    /// A file that is gone before the pipeline could read it: closes its waiting intake job (see
    /// <see cref="CloseWaitingFileOperationAsync"/>) and, when there was one, settles the file in the ingestion log
    /// the same way the pipeline does for a file it finds missing.
    /// </summary>
    internal async Task CloseVanishedFileOperationAsync(IngestionCandidate candidate, CancellationToken ct)
    {
        _state.ReleaseActivePath(candidate.Path);

        if (!await CloseWaitingFileOperationAsync(candidate.Path, ct).ConfigureAwait(false))
        {
            return;
        }

        _logger.LogInformation(
            "Ingestion closed - file vanished before it could be read: \"{FileName}\"",
            Path.GetFileName(candidate.Path));
        await _ingestionLogScribe.RecordTerminalAsync(
            candidate,
            "missing",
            VanishedFileReason,
            ct,
            quiet: await _vaultGuard.IsVaultPathAsync(candidate, ct).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes the file's open intake job as <c>missing_confirmed</c> with a plain reason, through the tracker (so a history
    /// entry is written and the change is published). Only a job still waiting for the pipeline (just noticed, or waiting
    /// for a lock retry) is closed; a job the pipeline is already running is left to it. A job is found by the file's path,
    /// because its key includes the file's size and time, which change once the file is gone.
    /// Returns whether a job was closed.
    /// </summary>
    internal async Task<bool> CloseWaitingFileOperationAsync(string path, CancellationToken ct)
    {
        try
        {
            var open = await _operationRepository
                .GetActiveBySourcePathAsync(Path.GetFullPath(path), ct)
                .ConfigureAwait(false);
            if (open is null || !IsWaitingForPipeline(open))
            {
                return false;
            }

            await _operationTracker.MarkMissingConfirmedAsync(open.Id, VanishedFileReason, null, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable operation close-out failed for vanished file {Path}", path);
            return false;
        }
    }

    internal static bool IsWaitingForPipeline(MediaOperation operation) =>
        string.Equals(operation.Stage, MediaOperationStage.Discovered, StringComparison.Ordinal)
        || string.Equals(operation.Status, MediaOperationStatus.FailedRetryable, StringComparison.Ordinal);

    internal async Task MarkRetryableOperationAsync(
        MediaOperation? operation,
        string reason,
        DateTimeOffset nextRetryAt,
        CancellationToken ct)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await _operationRepository.MarkFailedRetryableAsync(operation.Id, reason, nextRetryAt, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable operation retry update failed for {OperationId}", operation.Id);
        }
    }

    internal async Task MarkInterruptedOperationAsync(
        MediaOperation? operation,
        string reason,
        CancellationToken ct)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await _operationRepository.MarkInterruptedAsync(operation.Id, reason, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable operation interrupted update failed for {OperationId}", operation.Id);
        }
    }

    internal static string BuildIngestionOperationKey(string path) => IntakeDecider.BuildKey(path);

    /// <summary>
    /// Records a terminal failure when an unexpected exception escapes the per-file pipeline.
    /// </summary>
    internal async Task RecordUnhandledCandidateFailureAsync(
        IngestionCandidate candidate,
        Exception exception,
        CancellationToken ct)
    {
        if (await _vaultGuard.IsVaultPathAsync(candidate, ct).ConfigureAwait(false))
        {
            // A Vault file's failure is kept quiet (Videos spec D32): no file name in the log text, the Activity log or an event.
            const string vaultReason = "Ingestion failed for a file in the Vault.";
            _logger.LogError("Ingestion failed for a file in the Vault ({Type})", exception.GetType().Name);
            await _ingestionLogScribe.RecordTerminalAsync(candidate, "failed", vaultReason, ct, quiet: true).ConfigureAwait(false);
            await CloseFailedOperationAsync(candidate, vaultReason, ct).ConfigureAwait(false);
            return;
        }

        var reason = $"Ingestion failed while processing {Path.GetFileName(candidate.Path)}: {exception.Message}";
        _logger.LogError(exception, "Ingestion failed for {Path}", candidate.Path);

        await _ingestionLogScribe.RecordTerminalAsync(
            candidate,
            "failed",
            reason,
            ct).ConfigureAwait(false);

        await CloseFailedOperationAsync(candidate, reason, ct).ConfigureAwait(false);

        await SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.MediaFailed,
            EntityType = "MediaAsset",
            CollectionName = Path.GetFileName(candidate.Path),
            // The Activity log shows this line as it is, so it stays plain: the error itself goes to the technical log.
            Detail = "Something went wrong while reading this file. The technical log has the details.",
            ChangesJson = JsonSerializer.Serialize(new
            {
                source_path = candidate.Path,
                source_file = Path.GetFileName(candidate.Path),
                error_type = exception.GetType().Name,
                message = exception.Message,
            }),
        }, ct).ConfigureAwait(false);

        await SafePublishAsync(SignalREvents.IngestionFailed, new IngestionFailedEvent(
            candidate.Path,
            reason,
            DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Closes the file's durable operation as a terminal failure, so a file that failed is never left "running" for ever.
    /// </summary>
    internal async Task CloseFailedOperationAsync(IngestionCandidate candidate, string reason, CancellationToken ct)
    {
        try
        {
            var operation = await _operationRepository
                .GetByIdempotencyKeyAsync(BuildIngestionOperationKey(candidate.Path), ct)
                .ConfigureAwait(false);
            if (operation is { CompletedAt: null })
            {
                await _operationRepository.MarkFailedTerminalAsync(operation.Id, reason, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Durable operation failure close failed for {Path}", candidate.Path);
        }
    }

    internal Task PublishItemProgressAsync(
        IngestionCandidate candidate,
        Guid logEntryId,
        string stage,
        int progressPercent,
        bool isTerminal,
        CancellationToken ct,
        Guid? mediaAssetId = null,
        string? title = null,
        string? mediaType = null)
    {
        return SafePublishAsync(
            SignalREvents.IngestionItemProgress,
            new IngestionItemProgressEvent(
                logEntryId,
                mediaAssetId,
                candidate.Path,
                Path.GetFileName(candidate.Path),
                stage,
                ResolveItemStageOrder(stage),
                Math.Clamp(progressPercent, 0, 100),
                isTerminal,
                title,
                mediaType),
            ct);
    }

    internal static int ResolveItemStageOrder(string stage) => stage switch
    {
        "detected" => 0,
        "hashing" => 1,
        "processed" => 2,
        "scored" => 3,
        "registered" => 4,
        "queued_identity" => 5,
        "hydrating" => 6,
        "complete" => 7,
        "needs_review" => 7,
        "duplicate" => 7,
        "same_path_redetected" => 7,
        "missing" => 7,
        "skipped_non_media" => 7,
        "failed" => 7,
        _ => 0,
    };

    internal async Task SafeActivityLogAsync(
        Domain.Entities.SystemActivityEntry entry,
        CancellationToken ct)
    {
        try
        {
            await _activityRepo.LogAsync(entry, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Activity log write failed for action '{Action}' — pipeline continues",
                entry.ActionType);
        }
    }

    /// <summary>
    /// Publishes an event without propagating exceptions to the calling pipeline.
    /// A publish failure (e.g. transient SignalR error) must never abort file ingestion.
    /// </summary>
    internal async Task SafePublishAsync<TPayload>(
        string eventName, TPayload payload, CancellationToken ct)
        where TPayload : notnull
    {
        // Nothing about a file in a Vault library is announced to open screens (Videos spec D17, D32): its progress is shown only
        // in the quiet Vault activity list.
        if (_vaultGuard.IsAboutVaultFile(payload))
        {
            return;
        }

        try
        {
            await _publisher.PublishAsync(eventName, payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Event publish failed for '{Event}' — pipeline continues", eventName);
        }
    }
}
