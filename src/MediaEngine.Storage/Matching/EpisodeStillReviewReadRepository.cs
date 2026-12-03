using System.Data;
using Dapper;

namespace MediaEngine.Storage.Matching;

/// <summary>The stored content hash and original path of one artwork file.</summary>
public sealed class ManagedArtworkVariant
{
    public string ContentHash { get; set; } = string.Empty;
    public string? OriginalPath { get; set; }
}

/// <summary>One file of a work with the library it sits in and whether it is still in use.</summary>
public class ArtworkImpactRow
{
    public Guid AssetId { get; set; }
    public string? LibraryId { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsOrphaned { get; set; }
}

/// <summary>One file of a show, season or episode with where it sits in the show.</summary>
public sealed class SharedImpactRow : ArtworkImpactRow
{
    public Guid WorkId { get; set; }
    public Guid? ParentWorkId { get; set; }
    public string MediaType { get; set; } = string.Empty;
    public string WorkKind { get; set; } = string.Empty;
    public int Depth { get; set; }
}

/// <summary>
/// Read blueprint for the server-owned artwork facts a reviewed episode-still choice needs. Every method takes the caller's
/// connection; which files may move and whether the choice stands is decided by <c>EpisodeStillReviewReadService</c>, never here.
/// </summary>
public static class EpisodeStillReviewReadRepository
{
    /// <summary>The links that use one artwork file (at most 1000, by id).</summary>
    public static List<Guid> QueryArtworkLinkIds(IDbConnection connection, Guid artworkAssetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition("""
            SELECT id FROM entity_artwork_links WHERE artwork_asset_id=@artworkAssetId
            ORDER BY id LIMIT 1000;
            """, new { artworkAssetId }, cancellationToken: ct)).ToList();
    }

    /// <summary>The stored hash and original path of one artwork file; null when it does not exist.</summary>
    public static ManagedArtworkVariant? QueryManagedVariant(IDbConnection connection, Guid artworkAssetId)
    {
        return connection.QuerySingleOrDefault<ManagedArtworkVariant>("""
            SELECT content_hash AS ContentHash, original_path AS OriginalPath
            FROM artwork_assets WHERE id=@artworkAssetId;
            """, new { artworkAssetId });
    }

    /// <summary>True when a show's seasons, or a season's episodes, already own at least one file.</summary>
    public static bool HasOwnedAssetUnder(IDbConnection connection, Guid ownerWorkId, string scope)
    {
        return connection.ExecuteScalar<int>("""
            SELECT EXISTS(
                SELECT 1 FROM works w JOIN editions e ON e.work_id=w.id
                JOIN media_assets a ON a.edition_id=e.id
                WHERE (@scope='TvShow' AND w.parent_work_id IN
                    (SELECT id FROM works WHERE parent_work_id=@ownerWorkId))
                   OR (@scope='TvSeason' AND w.parent_work_id=@ownerWorkId)
            );
            """, new { ownerWorkId, scope }) != 0;
    }

    /// <summary>The files of one work's editions.</summary>
    public static List<ArtworkImpactRow> QueryArtworkImpact(IDbConnection connection, Guid ownerWorkId)
    {
        return connection.Query<ArtworkImpactRow>("""
            SELECT a.id AS AssetId, a.library_id AS LibraryId,
                   a.status AS Status, a.is_orphaned AS IsOrphaned
            FROM editions e JOIN media_assets a ON a.edition_id=e.id
            WHERE e.work_id=@ownerWorkId;
            """, new { ownerWorkId }).ToList();
    }

    /// <summary>The files of a show or season, the works below it and where each sits (depth 0 is the owner itself).</summary>
    public static SharedImpactRow[] QuerySharedImpact(IDbConnection connection, Guid ownerWorkId, bool includeGrandchildren)
    {
        return connection.Query<SharedImpactRow>("""
            SELECT a.id AS AssetId, a.library_id AS LibraryId,
                   a.status AS Status, a.is_orphaned AS IsOrphaned,
                   w.id AS WorkId, w.parent_work_id AS ParentWorkId,
                   w.media_type AS MediaType, w.work_kind AS WorkKind,
                   CASE WHEN w.id=@ownerWorkId THEN 0
                        WHEN w.parent_work_id=@ownerWorkId THEN 1 ELSE 2 END AS Depth
            FROM works w JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id
            WHERE w.id=@ownerWorkId
               OR w.parent_work_id=@ownerWorkId
               OR (@includeGrandchildren=1 AND w.parent_work_id IN
                   (SELECT id FROM works WHERE parent_work_id=@ownerWorkId));
            """, new { ownerWorkId, includeGrandchildren = includeGrandchildren ? 1 : 0 })
            .ToArray();
    }
}
