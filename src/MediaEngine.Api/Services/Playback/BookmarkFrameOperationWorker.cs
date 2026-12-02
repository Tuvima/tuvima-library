using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Jobs;
using MediaEngine.Processors;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Api.Services.Playback;

/// <summary>
/// Takes the still frame of video bookmarks from the durable media operation queue (Unified player v2 D21a). One bookmark at a time:
/// one frame is a single quick seek, so unlike the scrub previews it does not wait for transcodes, and a person who has just saved a
/// bookmark sees the picture within moments. A failure is recorded on the operation, never thrown; FFmpeg being missing is one log line
/// and the job waits.
/// </summary>
public sealed class BookmarkFrameOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    AudiobookBookmarkRepository bookmarks,
    IMediaAssetRepository assets,
    VideoFrameExtractor extractor,
    BookmarkFrameCache cache,
    ILogger<BookmarkFrameOperationWorker> logger) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly OperationClaim Claim = new(
        OperationClaim.OwnerFor("bookmark-frames"), [MediaOperationType.PlaybackBookmarkFrame], BatchSize: 1, Lease: TimeSpan.FromMinutes(10));
    private static readonly TimeSpan MissingFfmpegWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FailedFrameRetryWait = TimeSpan.FromMinutes(10);
    private const int GiveUpAfterAttempts = 3;
    // A video on a drive that is offline (a NAS that is switched off) comes back; look again much later, and never give up.
    private static readonly TimeSpan SourceMissingRetry = TimeSpan.FromHours(6);

    private bool _loggedFfmpegMissing;

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(30);

    protected override IReadOnlyList<string> OperationTypes => Claim.Types;

    protected override Task<TimeSpan> PollAsync(CancellationToken ct) => RunOnceAsync(ct);

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "The bookmark-frame worker failed; queued work will be retried.");

    /// <summary>Does at most one bookmark and returns how long to wait before looking again (zero when there may be more).</summary>
    public async Task<TimeSpan> RunOnceAsync(CancellationToken ct)
    {
        var leased = await ClaimAsync(Claim, ct).ConfigureAwait(false);
        if (leased.Count == 0)
        {
            return UntilWork;
        }

        return await ProcessAsync(leased[0], ct).ConfigureAwait(false);
    }

    private async Task<TimeSpan> ProcessAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The queued operation has no bookmark target.", ct).ConfigureAwait(false) is not { } bookmarkId)
        {
            return TimeSpan.Zero;
        }

        try
        {
            var bookmark = await bookmarks.GetByIdAsync(bookmarkId, ct).ConfigureAwait(false);
            if (bookmark is null)
            {
                await Operations.MarkNoResultAsync(operation.Id, "bookmark_missing", "The bookmark was removed before its frame was made.", ct).ConfigureAwait(false);
                return TimeSpan.Zero;
            }

            var asset = await assets.FindByIdAsync(bookmark.AssetId, ct).ConfigureAwait(false);
            if (asset is null || !File.Exists(asset.FilePathRoot))
            {
                await Operations.MarkFailedRetryableForOutcomeAsync(
                    operation.Id, "The video file is not there.", DateTimeOffset.UtcNow.Add(SourceMissingRetry),
                    BackgroundJobOutcomeCategory.UnavailableCapability, ct).ConfigureAwait(false);
                return TimeSpan.Zero;
            }

            if (!extractor.IsAvailable)
            {
                // One log line, then the job waits an hour and the worker backs off; installing FFmpeg is all it takes.
                if (!_loggedFfmpegMissing)
                {
                    _loggedFfmpegMissing = true;
                    Logger.LogInformation("FFmpeg is not available, so bookmark frames are waiting. Install or locate FFmpeg in Settings > Tools and they will be made.");
                }

                await Operations.MarkFailedRetryableForOutcomeAsync(
                    operation.Id, "FFmpeg is not available.", DateTimeOffset.UtcNow.AddHours(1), BackgroundJobOutcomeCategory.UnavailableCapability, ct).ConfigureAwait(false);
                return MissingFfmpegWait;
            }

            await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.WritingArtifact, 10, ct).ConfigureAwait(false);
            var jpeg = await extractor.ExtractFrameAsync(asset.FilePathRoot, bookmark.PositionSeconds, BookmarkFrameCache.FrameWidth, ct).ConfigureAwait(false);
            if (jpeg is null)
            {
                Logger.LogWarning("A frame for bookmark {BookmarkId} could not be taken at {Seconds}s.", bookmarkId, bookmark.PositionSeconds);
                return await FailAsync(operation, "FFmpeg could not take a frame at that time.", ct).ConfigureAwait(false);
            }

            // The bookmark may have been deleted while FFmpeg was working; a picture for nothing would only wait for the next sweep.
            if (await bookmarks.GetByIdAsync(bookmarkId, ct).ConfigureAwait(false) is null)
            {
                await Operations.MarkNoResultAsync(operation.Id, "bookmark_missing", "The bookmark was removed while its frame was being made.", ct).ConfigureAwait(false);
                return TimeSpan.Zero;
            }

            cache.Write(bookmark.AssetId, bookmarkId, jpeg);
            await Operations.MarkSucceededAsync(operation.Id, $"{jpeg.Length} bytes", ct).ConfigureAwait(false);
            return TimeSpan.Zero;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await InterruptOnStopAsync(operation, "The Engine is stopping.").ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The frame for bookmark {BookmarkId} failed.", bookmarkId);
            return await FailAsync(operation, ex.Message, ct).ConfigureAwait(false);
        }
    }

    private async Task<TimeSpan> FailAsync(MediaOperation operation, string error, CancellationToken ct)
    {
        // A wait for FFmpeg or for the drive does not count as a try: the poison count only grows when FFmpeg really ran and failed.
        await FailOrGiveUpAsync(operation, error, FailedFrameRetryWait, GiveUpAfterAttempts, ct).ConfigureAwait(false);
        return TimeSpan.Zero;
    }
}
