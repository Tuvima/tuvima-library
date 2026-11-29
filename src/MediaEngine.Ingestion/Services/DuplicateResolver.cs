using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;

namespace MediaEngine.Ingestion.Services;

public sealed class DuplicateResolver : IDuplicateResolver
{
    private readonly IMediaAssetRepository _assetRepo;
    private readonly AssetMissingFileGuard? _guard;

    public DuplicateResolver(IMediaAssetRepository assetRepo, AssetMissingFileGuard? guard = null)
    {
        _assetRepo = assetRepo;
        _guard = guard;
    }

    public async Task<DuplicateResolution> ResolveAsync(
        IngestionCandidate candidate,
        string contentHash,
        CancellationToken ct = default)
    {
        var existingByPath = await _assetRepo.FindByPathRootAsync(candidate.Path, ct)
            .ConfigureAwait(false);
        if (existingByPath is not null)
        {
            if (!File.Exists(existingByPath.FilePathRoot))
            {
                return new DuplicateResolution(DuplicateResolutionKind.OrphanedExisting, existingByPath);
            }

            return new DuplicateResolution(DuplicateResolutionKind.SamePathRedetected, existingByPath);
        }

        var existing = await _assetRepo.FindByHashAsync(contentHash, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return new DuplicateResolution(DuplicateResolutionKind.NewAsset, null);
        }

        if (!File.Exists(existing.FilePathRoot))
        {
            // The record's file is not where it was and the same bytes have turned up here. Only a record whose place can be
            // reached and is really empty is pointed at the new place; otherwise nothing about the record changes (D3, D4).
            if (_guard is null)
            {
                return new DuplicateResolution(DuplicateResolutionKind.OrphanedExisting, existing);
            }

            var (state, reason) = await _guard.JudgeAsync(existing, ct).ConfigureAwait(false);
            return state == AssetFileState.Unknown
                ? new DuplicateResolution(DuplicateResolutionKind.ExistingUnreachable, existing, reason)
                : new DuplicateResolution(DuplicateResolutionKind.MovedExisting, existing);
        }

        var samePath = string.Equals(
            Path.GetFullPath(candidate.Path),
            Path.GetFullPath(existing.FilePathRoot),
            StringComparison.OrdinalIgnoreCase);

        return samePath
            ? new DuplicateResolution(DuplicateResolutionKind.SamePathRedetected, existing)
            : new DuplicateResolution(DuplicateResolutionKind.DuplicateDifferentPath, existing);
    }
}
