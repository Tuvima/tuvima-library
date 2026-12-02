using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Jobs;
using MediaEngine.Storage;

namespace MediaEngine.Api.Services.Playback;

/// <summary>
/// Makes scrub previews from the durable media operation queue (Unified player v2 D9a). One worker, one file at a time, the lowest
/// priority: it waits while a transcode is being served (and stops the file it is on when one starts), while the switch is off, and
/// while FFmpeg is missing. It never touches ingestion, and a failure here is recorded on the operation, never thrown.
/// </summary>
public sealed class ScrubPreviewOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    ScrubPreviewGenerator generator,
    ITranscodeActivitySignal transcodes,
    IConfigurationLoader configuration,
    ILogger<ScrubPreviewOperationWorker> logger) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly OperationClaim Claim = new(
        OperationClaim.OwnerFor("scrub-previews"), [MediaOperationType.PlaybackScrubPreviews], BatchSize: 1, Lease: TimeSpan.FromHours(2));
    private static readonly TimeSpan BusyWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GiveUpRetryWait = TimeSpan.FromMinutes(30);
    private const int GiveUpAfterAttempts = 3;

    private bool _loggedFfmpegMissing;

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(30);

    protected override IReadOnlyList<string> OperationTypes => Claim.Types;

    protected override Task<TimeSpan> PollAsync(CancellationToken ct) => RunOnceAsync(ct);

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "The scrub-preview worker failed; queued work will be retried.");

    /// <summary>Does at most one file and returns how long to wait before looking again (zero when there may be more).</summary>
    public async Task<TimeSpan> RunOnceAsync(CancellationToken ct)
    {
        if (!configuration.LoadTranscoding().ScrubPreviews.Enabled)
        {
            return BusyWait;
        }

        if (transcodes.IsBusy)
        {
            return BusyWait;
        }

        var leased = await ClaimAsync(Claim, ct).ConfigureAwait(false);
        if (leased.Count == 0)
        {
            return UntilWork;
        }

        return await ProcessAsync(leased[0], ct).ConfigureAwait(false);
    }

    private async Task<TimeSpan> ProcessAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The queued operation has no media asset target.", ct).ConfigureAwait(false) is not { } assetId)
        {
            return TimeSpan.Zero;
        }

        // Stop the file in hand as soon as a transcode starts being served or the switch is turned off.
        using var yield = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var watcher = new PeriodicTimer(TimeSpan.FromSeconds(5));
        var watching = WatchAsync(watcher, operation.Id, yield, ct);
        try
        {
            await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.WritingArtifact, 10, ct).ConfigureAwait(false);
            var result = await generator.GenerateAsync(assetId, yield.Token).ConfigureAwait(false);
            return await RecordAsync(operation, result, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (yield.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // Stepped aside for a transcode (or the switch): put the file back in the queue for later.
            await Operations.RequeueAsync(operation.Id, ct).ConfigureAwait(false);
            Logger.LogInformation("Scrub previews for asset {AssetId} stepped aside and will resume later.", assetId);
            return BusyWait;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await InterruptOnStopAsync(operation, "The Engine is stopping.").ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Scrub previews for asset {AssetId} failed.", assetId);
            return await FailAsync(operation, ex.Message, ct).ConfigureAwait(false);
        }
        finally
        {
            watcher.Dispose();
            await yield.CancelAsync().ConfigureAwait(false);
            try
            {
                await watching.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The watcher ends with the file; nothing to report.
            }
        }
    }

    private async Task WatchAsync(PeriodicTimer timer, Guid operationId, CancellationTokenSource yield, CancellationToken ct)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                await Operations.HeartbeatAsync(operationId, null, ct).ConfigureAwait(false);
                if (transcodes.IsBusy || !configuration.LoadTranscoding().ScrubPreviews.Enabled)
                {
                    await yield.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // The timer was disposed because the file finished.
        }
    }

    private async Task<TimeSpan> RecordAsync(MediaOperation operation, ScrubPreviewResult result, CancellationToken ct)
    {
        switch (result.Outcome)
        {
            case ScrubPreviewOutcome.Generated:
            case ScrubPreviewOutcome.AlreadyComplete:
                await Operations.MarkSucceededAsync(operation.Id, result.Message, ct).ConfigureAwait(false);
                return TimeSpan.Zero;
            case ScrubPreviewOutcome.Disabled:
                await Operations.RequeueAsync(operation.Id, ct).ConfigureAwait(false);
                return BusyWait;
            case ScrubPreviewOutcome.FfmpegUnavailable:
                // Recorded as "not available", retried in an hour, and quiet: one log line, then the worker backs off.
                if (!_loggedFfmpegMissing)
                {
                    _loggedFfmpegMissing = true;
                    Logger.LogInformation("FFmpeg is not available, so scrub previews are waiting. Install or locate FFmpeg in Settings > Tools and they will be made.");
                }

                await Operations.MarkFailedRetryableForOutcomeAsync(
                    operation.Id, result.Message, DateTimeOffset.UtcNow.AddHours(1), BackgroundJobOutcomeCategory.UnavailableCapability, ct).ConfigureAwait(false);
                return TimeSpan.FromMinutes(5);
            case ScrubPreviewOutcome.SourceMissing:
                await Operations.MarkNoResultAsync(operation.Id, "source_missing", result.Message, ct).ConfigureAwait(false);
                return TimeSpan.Zero;
            case ScrubPreviewOutcome.NotVideo:
                await Operations.MarkNoResultAsync(operation.Id, "not_video", result.Message, ct).ConfigureAwait(false);
                return TimeSpan.Zero;
            default:
                return await FailAsync(operation, result.Message, ct).ConfigureAwait(false);
        }
    }

    private async Task<TimeSpan> FailAsync(MediaOperation operation, string error, CancellationToken ct)
    {
        // A wait for FFmpeg does not count as a try: the poison count only grows when FFmpeg really ran and failed.
        await FailOrGiveUpAsync(operation, error, GiveUpRetryWait, GiveUpAfterAttempts, ct).ConfigureAwait(false);
        return TimeSpan.Zero;
    }
}
