using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The first step: opens the file's record, retries a locked file later, and closes a file that was deleted or has vanished.</summary>
public sealed class SettleDetectStage
{
    private readonly IngestionOperations _ops;
    private readonly IIngestionLogScribe _ingestionLogScribe;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionVaultGuard _vaultGuard;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly LockProbeRetries _lockProbe;

    public SettleDetectStage(
        IngestionOperations ops,
        IIngestionLogScribe ingestionLogScribe,
        IOptions<IngestionOptions> options,
        ILogger<IngestionEngine> logger,
        IngestionVaultGuard vaultGuard,
        IngestionFileMaintenance fileMaintenance,
        LockProbeRetries lockProbe)
    {
        _ops = ops;
        _ingestionLogScribe = ingestionLogScribe;
        _options = options.Value;
        _logger = logger;
        _vaultGuard = vaultGuard;
        _fileMaintenance = fileMaintenance;
        _lockProbe = lockProbe;
    }

    internal async Task RunSettleAndDetectStageAsync(IngestionPipelineContext context, CancellationToken ct)
    {
        var candidate = context.Candidate;
        var durableOperation = context.DurableOperation = await _ops.EnsureIngestionOperationAsync(candidate, MediaOperationStage.Queued, ct).ConfigureAwait(false);
        await _ops.UpdateOperationStageAsync(durableOperation, MediaOperationStage.Queued, 0, "Queued for ingestion.", ct).ConfigureAwait(false);

        // Step 2: skip failed probe candidates. A file that is gone is not a lock problem to retry; the missing-file step
        // below closes it.
        if (candidate.IsFailed && File.Exists(candidate.Path))
        {
            var reason = candidate.FailureReason ?? "Lock probe exhausted";
            var attempt = durableOperation?.AttemptCount ?? 0;
            var maxAttempts = Math.Max(0, _options.LockProbeRetryMaxAttempts);
            if (attempt < maxAttempts)
            {
                var nextRetryAt = DateTimeOffset.UtcNow.Add(_lockProbe.ComputeLockProbeRetryDelay(attempt));
                _logger.LogWarning(
                    "Lock probe failed for \"{FileName}\" ({Attempt}/{MaxAttempts}); retrying at {NextRetryAt}: {Reason}",
                    Path.GetFileName(candidate.Path),
                    attempt + 1,
                    maxAttempts,
                    nextRetryAt,
                    reason);

                await _ops.MarkRetryableOperationAsync(durableOperation, reason, nextRetryAt, ct).ConfigureAwait(false);
                _lockProbe.ScheduleLockProbeRetry(candidate, nextRetryAt);
                context.Complete();
                return;
            }

            _logger.LogWarning(
                "Lock probe retry cap reached for \"{FileName}\"; leaving operation interrupted for the next scan/manual retry: {Reason}",
                Path.GetFileName(candidate.Path), reason);

            await _ops.SafePublishAsync(SignalREvents.IngestionFailed, new IngestionFailedEvent(
                candidate.Path,
                reason,
                DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
            await _ops.MarkInterruptedOperationAsync(durableOperation, reason, ct).ConfigureAwait(false);
            context.Complete();
            return;
        }

        // Step 3: handle deletion.
        if (candidate.EventType == FileEventType.Deleted)
        {
            await _fileMaintenance.HandleDeletedAsync(candidate, ct).ConfigureAwait(false);
            await _ops.NoResultOperationAsync(durableOperation, "File deletion event handled.", ct).ConfigureAwait(false);
            context.Complete();
            return;
        }

        if (!File.Exists(candidate.Path))
        {
            var reason = IngestionOperations.VanishedFileReason;
            _logger.LogWarning("Ingestion skipped - file missing: \"{FileName}\"", Path.GetFileName(candidate.Path));
            await _ingestionLogScribe.RecordTerminalAsync(
                candidate,
                "missing",
                reason,
                ct,
                quiet: await _vaultGuard.IsVaultPathAsync(candidate, ct).ConfigureAwait(false)).ConfigureAwait(false);
            await _ops.NoResultOperationAsync(durableOperation, reason, ct).ConfigureAwait(false);

            // The job opened when the file was first noticed has a different key (it includes the file's size and time,
            // which are gone now), so it would otherwise stay waiting for ever.
            await _ops.CloseWaitingFileOperationAsync(candidate.Path, ct).ConfigureAwait(false);
            context.Complete();
            return;
        }

        _logger.LogInformation("Detected: \"{FileName}\" — queued for ingestion", Path.GetFileName(candidate.Path));

        await _ops.SafePublishAsync(SignalREvents.IngestionStarted, new IngestionStartedEvent(
            candidate.Path, DateTimeOffset.UtcNow), ct).ConfigureAwait(false);

        // Lifecycle log: create entry at detection.
        var logEntryId = context.LogEntryId = await _ingestionLogScribe.InsertDetectedAsync(candidate, ct, quiet: context.IsVault)
            .ConfigureAwait(false);

        context.PipelineStopwatch = System.Diagnostics.Stopwatch.StartNew();

    }
}
