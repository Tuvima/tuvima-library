using MediaEngine.Application.Collections;
using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Enrichment;

namespace MediaEngine.Application.Enrichment;

/// <summary>
/// Repairs music album roots created before ingestion persisted provider-scoped
/// track manifests. New ingestion writes manifests directly; this sweep handles
/// already-existing albums and transient provider failures.
/// </summary>
public sealed class MusicAlbumManifestHostedService(
    IDatabaseConnection db,
    ICanonicalValueRepository canonicalRepo,
    AlbumTrackManifestService manifestService,
    CoverArtWorker coverArtWorker,
    EnrichmentPipelineExecutionGate executionGate,
    ILogger<MusicAlbumManifestHostedService> logger,
    IExternalLookupGuard? lookupGuard = null) : BackgroundService
{
    private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan IncompleteRetryInterval = TimeSpan.FromMinutes(5);
    private const int BatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var interruptedByReset = false;
            var allComplete = false;
            CancellationToken resetCancellationToken = default;
            try
            {
                using var executionLease =
                    await executionGate.EnterAsync(nameof(MusicAlbumManifestHostedService), stoppingToken).ConfigureAwait(false);
                resetCancellationToken = executionLease.PauseCancellationToken;
                using var sweepCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    stoppingToken,
                    resetCancellationToken);
                {
                    allComplete = await RunSweepAsync(sweepCancellation.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException) when (resetCancellationToken.IsCancellationRequested)
            {
                interruptedByReset = true;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Music album manifest repair sweep failed; incomplete albums will be retried");
            }

            if (interruptedByReset)
            {
                continue;
            }

            try
            {
                await Task.Delay(
                    allComplete ? SweepInterval : IncompleteRetryInterval,
                    stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task<bool> RunSweepAsync(CancellationToken ct)
    {
        var candidates = LoadCandidates(ct);
        var allComplete = true;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (await lookupGuard.RefusesAsync(candidate.AssetId, logger, "Album track list lookup", ct).ConfigureAwait(false))
                {
                    continue;
                }

                var canonicalValues = await canonicalRepo.GetByEntityAsync(candidate.RootWorkId, ct)
                    .ConfigureAwait(false);
                var manifest = await manifestService.EnsureAlbumTrackManifestAsync(
                        candidate.RootWorkId,
                        candidate.Artist,
                        candidate.Album,
                        candidate.ChildEntitiesJson,
                        canonicalValues,
                        ct)
                    .ConfigureAwait(false);

                if (!MusicAlbumManifestJson.IsComplete(manifest))
                {
                    allComplete = false;
                    continue;
                }

                await coverArtWorker.DownloadAndPersistAsync(candidate.AssetId, wikidataQid: null, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(
                    ex,
                    "Music album manifest repair failed for root work {RootWorkId}; it will be retried",
                    candidate.RootWorkId);
                allComplete = false;
            }
        }

        return allComplete;
    }

    internal IReadOnlyList<MusicAlbumManifestCandidate> LoadCandidates(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Albums whose files sit in a library that never looks anything up (Other audio) are left out of the selection itself:
        // no track list is asked of MusicBrainz and no cover is downloaded for them (Library setup D38).
        var blockedLibraryIds = lookupGuard?.GetBlockedLibraryIds().Select(id => id.ToLowerInvariant()).ToArray() ?? [];
        using var connection = db.CreateConnection();
        return MusicAlbumManifestReadRepository.QueryCandidates(connection, BatchSize, blockedLibraryIds, ct);
    }
}
