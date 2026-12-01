using MediaEngine.Domain.Aggregates;
using MediaEngine.Ingestion.Services;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Records a file's technical facts once it is registered.</summary>
public sealed class PlaybackInspectionStep
{
    private readonly PlaybackInspectionWriter _playbackInspection;
    private readonly MediaInspectionReviewRecorder _inspectionReviews;
    private readonly IngestionVaultGuard _vaultGuard;

    public PlaybackInspectionStep(
        PlaybackInspectionWriter playbackInspection,
        MediaInspectionReviewRecorder inspectionReviews,
        IngestionVaultGuard vaultGuard)
    {
        _playbackInspection = playbackInspection;
        _inspectionReviews = inspectionReviews;
        _vaultGuard = vaultGuard;
    }

    /// <summary>
    /// Records a file's technical facts. A missing media tool never stops the file: it waits (the writer keeps the hold)
    /// and every later step runs as normal. A file the working tool cannot read goes to Needs Review, and still carries on
    /// to its identity job.
    /// </summary>
    internal async Task InspectPlaybackAsync(MediaAsset asset, CancellationToken ct)
    {
        var outcome = await _playbackInspection.InspectAsync(asset, ct).ConfigureAwait(false);
        if (outcome != PlaybackInspectionOutcome.Failed)
        {
            return;
        }

        if (await _vaultGuard.IsVaultEntityAsync(asset.Id, ct).ConfigureAwait(false))
        {
            // A Vault file that cannot be read stays as it is; nothing is queued for it (Videos spec D32).
            return;
        }

        await _inspectionReviews.RecordFailureAsync(asset.Id, ct).ConfigureAwait(false);
    }
}
