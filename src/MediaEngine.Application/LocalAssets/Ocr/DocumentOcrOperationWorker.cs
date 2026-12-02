using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;

namespace MediaEngine.Application.LocalAssets.Ocr;

/// <summary>
/// Waiting times for the text recognition worker. Shortened in tests. <c>IdleDelay</c> is the safety timer of an idle worker: a queued
/// file wakes it at once, so it only looks again by itself that often.
/// </summary>
public sealed record DocumentOcrWorkerTiming(
    TimeSpan PlaybackPollInterval,
    TimeSpan IdleDelay,
    TimeSpan UnavailableDelay,
    TimeSpan LowEffortPause)
{
    public static DocumentOcrWorkerTiming Default { get; } = new(
        TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(3));
}

/// <summary>
/// Reads scanned documents and photos from the durable media-operation queue, one file at a time,
/// and steps aside while anyone is watching or listening. Queued work survives an Engine restart.
/// </summary>
public sealed class DocumentOcrOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    DocumentOcrService reader,
    DocumentOcrQueue queue,
    IPlaybackActivityProbe playback,
    IConfigurationLoader configuration,
    ILogger<DocumentOcrOperationWorker> logger,
    DocumentOcrWorkerTiming? timing = null) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly string[] OcrTypes = [MediaOperationType.ViewDocumentOcr];
    private static readonly TimeSpan FailedFileRetryWait = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan UnavailableRetryWait = TimeSpan.FromMinutes(5);

    private readonly DocumentOcrWorkerTiming _timing = timing ?? DocumentOcrWorkerTiming.Default;

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(5);

    protected override IReadOnlyList<string> OperationTypes => OcrTypes;

    protected override TimeSpan SafetyNet => _timing.IdleDelay;

    protected override Task StartingAsync(CancellationToken ct)
    {
        reader.CleanTemporaryFolders();
        return Task.CompletedTask;
    }

    protected override async Task<TimeSpan> PollAsync(CancellationToken ct) =>
        await RunOnceAsync(ct).ConfigureAwait(false) switch
        {
            WorkerStep.Worked => TimeSpan.Zero,
            WorkerStep.Unavailable => _timing.UnavailableDelay,
            _ => UntilWork,
        };

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "Text recognition worker failed; queued work will be retried.");

    public enum WorkerStep
    {
        /// <summary>One file was handled.</summary>
        Worked,

        /// <summary>The queue was empty.</summary>
        Idle,

        /// <summary>Recognition is off or not installed, so queued files are left alone.</summary>
        Unavailable,
    }

    /// <summary>Waits while media is playing, then handles at most one queued file.</summary>
    public async Task<WorkerStep> RunOnceAsync(CancellationToken ct)
    {
        if (!await queue.IsReadyAsync(ct).ConfigureAwait(false))
        {
            return WorkerStep.Unavailable;
        }

        await WaitWhilePlayingAsync(ct).ConfigureAwait(false);
        var settings = configuration.LoadOcr();
        var leased = await ClaimAsync(
            new OperationClaim(
                OperationClaim.OwnerFor("document-ocr"),
                OcrTypes,
                BatchSize: 1,
                Lease: TimeSpan.FromSeconds(Math.Max(60, settings.PerFileTimeoutSeconds) + 120)),
            ct).ConfigureAwait(false);
        if (leased.Count == 0)
        {
            return WorkerStep.Idle;
        }

        await ProcessAsync(leased[0], ct).ConfigureAwait(false);
        if (OcrEffort.Normalize(settings.Effort) == OcrEffort.Low && _timing.LowEffortPause > TimeSpan.Zero)
        {
            await Task.Delay(_timing.LowEffortPause, ct).ConfigureAwait(false);
        }

        return WorkerStep.Worked;
    }

    private async Task WaitWhilePlayingAsync(CancellationToken ct)
    {
        while (await playback.IsAnyonePlayingAsync(ct).ConfigureAwait(false))
        {
            await Task.Delay(_timing.PlaybackPollInterval, ct).ConfigureAwait(false);
        }
    }

    private async Task ProcessAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The queued operation has no document target.", ct).ConfigureAwait(false) is not { } itemId)
        {
            return;
        }

        try
        {
            await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.Analyzing, 5, ct).ConfigureAwait(false);
            var outcome = await reader.ReadItemAsync(
                itemId,
                (percent, token) => Operations.HeartbeatAsync(operation.Id, Math.Clamp(percent, 5, 95), token),
                ct).ConfigureAwait(false);
            switch (outcome.Status)
            {
                case DocumentOcrStatus.Read:
                    await Operations.MarkSucceededAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
                    break;
                case DocumentOcrStatus.NoText:
                    await Operations.MarkNoResultAsync(operation.Id, "no_text", outcome.Summary, ct).ConfigureAwait(false);
                    break;
                case DocumentOcrStatus.Missing:
                    await Operations.MarkMissingConfirmedAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
                    break;
                case DocumentOcrStatus.Unavailable:
                    await RetryLaterAsync(operation, outcome.Summary, UnavailableRetryWait, ct).ConfigureAwait(false);
                    break;
                default:
                    await Operations.MarkFailedTerminalAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // One bad file must not stop the rest of the queue; the job is retried later.
            Logger.LogWarning(ex, "Text recognition {OperationId} failed for item {ItemId}.", operation.Id, itemId);
            await RetryLaterAsync(operation, ex.GetType().Name, FailedFileRetryWait, ct).ConfigureAwait(false);
        }
    }
}
