using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Matching;

namespace MediaEngine.Api.Services.Matching;

/// <summary>Reads server-owned artwork facts used by a reviewed episode-still choice.</summary>
public sealed class EpisodeStillReviewReadService(IDatabaseConnection db)
{
    public IReadOnlyList<Guid> GetManagedArtworkLinkIds(Guid artworkAssetId, CancellationToken ct)
    {
        using var connection = db.CreateConnection();
        return EpisodeStillReviewReadRepository.QueryArtworkLinkIds(connection, artworkAssetId, ct).ToArray();
    }

    public ManagedArtworkVariant? LoadManagedVariant(Guid artworkAssetId)
    {
        using var connection = db.CreateConnection();
        return EpisodeStillReviewReadRepository.QueryManagedVariant(connection, artworkAssetId);
    }

    public bool HasCurrentOwnedAsset(Guid ownerWorkId, string scope)
    {
        if (scope is not ("TvShow" or "TvSeason"))
        {
            return false;
        }
        using var connection = db.CreateConnection();
        return EpisodeStillReviewReadRepository.HasOwnedAssetUnder(connection, ownerWorkId, scope);
    }

    public IReadOnlyList<VerifiedArtworkAssetLibrary>? ReadPostMoveImpact(
        Guid ownerWorkId, IReadOnlyList<(PairingAssetRow Source, TvPairingLocalTarget Target)> chosen)
    {
        using var connection = db.CreateConnection();
        var existing = EpisodeStillReviewReadRepository.QueryArtworkImpact(connection, ownerWorkId);
        var movedOut = chosen.Where(item => item.Source.WorkId == ownerWorkId)
            .Select(item => item.Source.AssetId).ToHashSet();
        var affected = new Dictionary<Guid, Guid>();
        foreach (var row in existing.Where(item => !movedOut.Contains(item.AssetId)))
        {
            if (row.Status != "Normal" || row.IsOrphaned
                || !Guid.TryParse(row.LibraryId, out var libraryId) || libraryId == Guid.Empty)
            {
                return null;
            }
            affected[row.AssetId] = libraryId;
        }
        foreach (var item in chosen.Where(item => item.Target.WorkId == ownerWorkId))
        {
            if (!Guid.TryParse(item.Source.LibraryIdValue, out var libraryId) || libraryId == Guid.Empty)
            {
                return null;
            }
            affected[item.Source.AssetId] = libraryId;
        }
        return affected.OrderBy(item => item.Key)
            .Select(item => new VerifiedArtworkAssetLibrary(item.Key, item.Value)).ToArray();
    }

    /// <summary>
    /// Calculates the complete show/season file impact after the reviewed TV
    /// moves. Structural owner files and unsafe descendants fail closed.
    /// Storage repeats this check inside the write transaction.
    /// </summary>
    public IReadOnlyList<VerifiedArtworkAssetLibrary>? ReadPostMoveSharedImpact(
        Guid ownerWorkId, string scope,
        IReadOnlyList<(PairingAssetRow Source, TvPairingLocalTarget Target)> chosen)
    {
        if (scope is not ("TvShow" or "TvSeason"))
        {
            return null;
        }
        using var connection = db.CreateConnection();
        var existing = EpisodeStillReviewReadRepository.QuerySharedImpact(connection, ownerWorkId, scope == "TvShow");
        var result = new Dictionary<Guid, Guid>();
        foreach (var row in existing)
        {
            if (row.Depth != (scope == "TvShow" ? 2 : 1)
                || row.MediaType != "TV" || row.WorkKind != "child"
                || row.Status != "Normal" || row.IsOrphaned
                || !Guid.TryParse(row.LibraryId, out var libraryId)
                || libraryId == Guid.Empty)
            {
                return null;
            }
            result[row.AssetId] = libraryId;
        }
        foreach (var item in chosen)
        {
            var sourceInScope = scope == "TvShow"
                ? item.Source.ShowWorkId == ownerWorkId
                : item.Source.SeasonWorkId == ownerWorkId;
            var targetInScope = scope == "TvShow"
                ? item.Target.ShowWorkId == ownerWorkId
                : item.Target.SeasonWorkId == ownerWorkId;
            if (sourceInScope)
            {
                result.Remove(item.Source.AssetId);
            }
            if (targetInScope)
            {
                if (!Guid.TryParse(item.Source.LibraryIdValue, out var libraryId)
                    || libraryId == Guid.Empty)
                {
                    return null;
                }
                result[item.Source.AssetId] = libraryId;
            }
        }
        return result.OrderBy(item => item.Key)
            .Select(item => new VerifiedArtworkAssetLibrary(item.Key, item.Value)).ToArray();
    }
}
