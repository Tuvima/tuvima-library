using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The file-level bookkeeping the pipeline needs: which files a move is in progress for, deleted files, and the fingerprint cache.</summary>
public sealed class IngestionFileMaintenance
{
    private readonly ILocalTextTrackImporter[] _localTracks;
    private readonly IVaultIngestionHook _vaultHook;
    private readonly IAssetHasher _hasher;
    private readonly IMediaAssetRepository _assetRepo;
    private readonly HashDedupeStageDependencies _hashStageDependencies;
    private readonly WriteBackStageDependencies _writeBackStageDependencies;
    private readonly IFileMoveInProgress _moveInProgress;
    private readonly IngestionOperations _ops;
    private readonly ILogger<IngestionEngine> _logger;

    public IngestionFileMaintenance(
        IAssetHasher hasher,
        IMediaAssetRepository assetRepo,
        HashDedupeStageDependencies hashStageDependencies,
        WriteBackStageDependencies writeBackStageDependencies,
        IFileMoveInProgress moveInProgress,
        IngestionOperations ops,
        ILogger<IngestionEngine> logger,
        IEnumerable<ILocalTextTrackImporter> localTracks,
        IVaultIngestionHook vaultHook)
    {
        _vaultHook = vaultHook;
        _localTracks = localTracks.ToArray();
        _hasher = hasher;
        _assetRepo = assetRepo;
        _hashStageDependencies = hashStageDependencies;
        _writeBackStageDependencies = writeBackStageDependencies;
        _moveInProgress = moveInProgress;
        _ops = ops;
        _logger = logger;
    }

    internal bool HasTrackImporters => _localTracks.Length != 0;

    internal async Task RefreshLocalTracksAsync(string path, CancellationToken ct)
    {
        try
        {
            var asset = await _assetRepo.FindByPathRootAsync(path, ct).ConfigureAwait(false);
            if (asset is null || await _vaultHook.IsVaultLibraryAsync(asset.LibraryId, ct).ConfigureAwait(false))
            {
                return;
            }

            foreach (var importer in _localTracks)
            {
                await importer.RescanAsync(asset, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Local tracks could not be refreshed ({ErrorType})", ex.GetType().Name);
        }
    }

    /// <summary>
    /// The full paths (old and new place) of files with a library move in progress. Empty when nothing is moving. Defer intake when the move journal is unavailable.
    /// </summary>
    internal async Task<IReadOnlySet<string>> LoadMovePathsAsync(CancellationToken ct)
    {
        try
        {
            return await _moveInProgress.GetPathsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IngestionTrackingException(ex);
        }
    }


    /// <summary>True when the path, or the place a rename came from, is the old or new place of a file being moved.</summary>
    internal async Task<bool> IsMoveInProgressAsync(string path, string? oldPath, CancellationToken ct)
    {
        var moving = await LoadMovePathsAsync(ct).ConfigureAwait(false);
        return moving.Count > 0
            && (moving.Contains(Path.GetFullPath(path))
                || (!string.IsNullOrWhiteSpace(oldPath) && moving.Contains(Path.GetFullPath(oldPath))));
    }

    internal async Task HandleDeletedAsync(IngestionCandidate candidate, CancellationToken ct)
    {
        _logger.LogInformation("File deleted: {Path}", candidate.Path);

        await DeleteHashCacheEntryAsync(candidate.Path, ct).ConfigureAwait(false);

        // Look up the asset by its stored file path.
        // The file is gone so we can't hash it, but file_path_root is still in the DB.
        var asset = await _assetRepo.FindByPathRootAsync(candidate.Path, ct)
                                    .ConfigureAwait(false);

        if (asset is null)
        {
            _logger.LogDebug(
                "No asset record found for deleted path {Path} — nothing to orphan.",
                candidate.Path);
            return;
        }

        var lineage = _writeBackStageDependencies.WorkRepository is null
            ? null
            : await _writeBackStageDependencies.WorkRepository.GetLineageByAssetAsync(asset.Id, ct).ConfigureAwait(false);
        var featureId = lineage?.MediaType switch
        {
            MediaType.Books or MediaType.Comics => AccountFeatureId.Read.Value,
            MediaType.Movies or MediaType.TV => AccountFeatureId.Watch.Value,
            MediaType.Audiobooks or MediaType.Music => AccountFeatureId.Listen.Value,
            _ => null,
        };
        var libraryId = Guid.TryParse(asset.LibraryId, out var parsedLibraryId) && parsedLibraryId != Guid.Empty
            ? parsedLibraryId
            : (Guid?)null;

        await _assetRepo.UpdateStatusAsync(asset.Id, Domain.Enums.AssetStatus.Orphaned, ct)
                        .ConfigureAwait(false);

        _logger.LogInformation(
            "Asset {AssetId} marked Orphaned (file no longer exists at {Path}).",
            asset.Id, candidate.Path);

        await _ops.SafePublishAsync(
            SignalREvents.MediaRemoved,
            new MediaRemovedEvent(asset.Id, candidate.Path, "Orphaned", libraryId, featureId),
            ct).ConfigureAwait(false);
    }

    internal async Task<HashLookupResult> ComputeHashWithCacheAsync(string filePath, CancellationToken ct)
    {
        var info = new FileInfo(filePath);
        var absolutePath = Path.GetFullPath(filePath);
        var mtimeUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);

        if (_hashStageDependencies.FileHashCache is not null)
        {
            try
            {
                var cachedHash = await _hashStageDependencies.FileHashCache.TryGetAsync(
                    absolutePath,
                    info.Length,
                    mtimeUtc,
                    ct).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(cachedHash))
                {
                    return new HashLookupResult(new HashResult
                    {
                        FilePath = absolutePath,
                        Hex = cachedHash,
                        FileSize = info.Length,
                        Elapsed = TimeSpan.Zero,
                    }, CacheHit: true);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Hash cache lookup failed for {Path}; computing hash", absolutePath);
            }
        }

        var hash = await _hasher.ComputeAsync(absolutePath, ct).ConfigureAwait(false);

        if (_hashStageDependencies.FileHashCache is not null)
        {
            try
            {
                await _hashStageDependencies.FileHashCache.UpsertAsync(
                    absolutePath,
                    hash.FileSize,
                    mtimeUtc,
                    hash.Hex,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Hash cache upsert failed for {Path}", absolutePath);
            }
        }

        return new HashLookupResult(hash, CacheHit: false);
    }

    internal async Task DeleteHashCacheEntryAsync(string path, CancellationToken ct)
    {
        if (_hashStageDependencies.FileHashCache is null)
        {
            return;
        }

        try
        {
            await _hashStageDependencies.FileHashCache.DeleteAsync(Path.GetFullPath(path), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Failed to remove hash cache entry for {Path}", path);
        }
    }

    /// <summary>
    /// The copy that stays must still be there, must be a different file from the one being removed, and must still hold the
    /// same bytes right now. It is read fresh: the stored fingerprint only says what the file held when it was catalogued, and a
    /// file edited or replaced since must never make its twin look safe to delete.
    /// </summary>
    internal async Task<bool> KeptCopyStillMatchesAsync(
        string duplicatePath, string keptPath, string expectedHash, CancellationToken ct)
    {
        try
        {
            if (!File.Exists(keptPath) || MediaEngine.Ingestion.Organise.FileIdentity.AreSameFile(duplicatePath, keptPath))
            {
                return false;
            }

            // A different size can never be the same bytes, so a changed copy is refused without reading it all.
            if (new FileInfo(keptPath).Length != new FileInfo(duplicatePath).Length)
            {
                return false;
            }

            // The files were matched by their quick fingerprint; removing one needs every byte of both read now.
            var fresh = await _hasher.ComputeFullAsync(keptPath, ct).ConfigureAwait(false);
            var duplicate = await _hasher.ComputeFullAsync(duplicatePath, ct).ConfigureAwait(false);
            return string.Equals(fresh.Hex, duplicate.Hex, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy that cannot be read is not treated as identical, so nothing is removed on a guess.
            _logger.LogWarning(ex, "Could not confirm the copy at {Kept} before removing {Duplicate}", keptPath, duplicatePath);
            return false;
        }
    }

    // =========================================================================
    // Dry-run simulation
    // =========================================================================
}

internal sealed record HashLookupResult(HashResult Hash, bool CacheHit);
