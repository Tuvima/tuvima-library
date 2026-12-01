using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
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
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Reads one file's own metadata again on request.</summary>
public sealed class AssetMetadataRereader
{
    private readonly IMediaAssetRepository _assetRepo;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly PlaybackInspectionStep _playback;
    private readonly ExistingAssetRefresher _refresher;

    public AssetMetadataRereader(
        IMediaAssetRepository assetRepo,
        IngestionFileMaintenance fileMaintenance,
        PlaybackInspectionStep playback,
        ExistingAssetRefresher refresher)
    {
        _assetRepo = assetRepo;
        _fileMaintenance = fileMaintenance;
        _playback = playback;
        _refresher = refresher;
    }

    public async Task<FileMetadataRereadResult> RereadAssetMetadataAsync(
        Guid assetId,
        CancellationToken ct = default)
    {
        var asset = await _assetRepo.FindByIdAsync(assetId, ct).ConfigureAwait(false);
        if (asset is null)
        {
            return new(assetId, "AssetMissing", false, false, "The library asset could not be found.");
        }

        var path = asset.FilePathRoot;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new(assetId, "FileUnavailable", false, false, "The media file is currently unavailable.");
        }

        var hash = await _fileMaintenance.ComputeHashWithCacheAsync(path, ct).ConfigureAwait(false);
        var changed = !string.Equals(asset.ContentHash, hash.Hash.Hex, StringComparison.OrdinalIgnoreCase);
        if (changed)
        {
            var duplicate = await _assetRepo.FindByHashAsync(hash.Hash.Hex, ct).ConfigureAwait(false);
            if (duplicate is not null && duplicate.Id != asset.Id)
            {
                return new(assetId, "HashConflict", false, true, "The file now duplicates another library asset, so its existing metadata was left unchanged.");
            }
        }
        var refreshed = await _refresher.RefreshExistingAssetMetadataAsync(
            asset,
            path,
            ct,
            queueIdentityRefresh: false).ConfigureAwait(false);
        if (!refreshed)
        {
            return new(assetId, "Failed", false, changed, "The file was read, but its local metadata could not be refreshed.");
        }

        if (changed)
        {
            var hashUpdated = await _assetRepo.UpdateContentHashAsync(asset.Id, hash.Hash.Hex, ct).ConfigureAwait(false);
            if (!hashUpdated)
            {
                return new(assetId, "HashConflict", true, true, "Local metadata was refreshed, but the file bytes duplicate another library asset.");
            }
        }

        asset.ContentHash = hash.Hash.Hex;
        await _playback.InspectPlaybackAsync(asset, ct).ConfigureAwait(false);
        return new(
            assetId,
            "Updated",
            true,
            changed,
            changed
                ? "Local tags and technical metadata were refreshed from the changed file."
                : "Local tags and technical metadata were reread; the file bytes were unchanged.");
    }
}
