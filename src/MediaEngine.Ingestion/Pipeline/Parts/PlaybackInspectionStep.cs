using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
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
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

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
