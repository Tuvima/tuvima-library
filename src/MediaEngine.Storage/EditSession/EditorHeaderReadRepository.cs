using System.Data;
using Dapper;

namespace MediaEngine.Storage.EditSession;

/// <summary>A stored picture of a work with its colours.</summary>
public sealed class EditorCoverRow
{
    public Guid AssetId { get; init; }

    public string? PrimaryHex { get; init; }

    public string? SecondaryHex { get; init; }

    public string? AccentHex { get; init; }

    public string? LocalImagePath { get; init; }
}

/// <summary>Read blueprint for the universal editor's header: the item's kind and title, the numbers its family rows show, the folders of a tree and the cover's colours.</summary>
public static class EditorHeaderReadRepository
{
    /// <summary>The kind (<c>works.work_kind</c>) of one work; null when there is no such work.</summary>
    public static string? QueryWorkKind(IDbConnection connection, Guid workId) =>
        connection.QueryFirstOrDefault<string>("SELECT work_kind FROM works WHERE id = @id;", new { id = workId });

    /// <summary>The newest stored title of one work.</summary>
    public static string? QueryTitle(IDbConnection connection, Guid workId) =>
        connection.QueryFirstOrDefault<string>("""
            SELECT value FROM canonical_values WHERE entity_id = @workId AND key = 'title' ORDER BY last_scored_at DESC LIMIT 1;
            """, new { workId });

    /// <summary>The ordinal of each of these works.</summary>
    public static IEnumerable<(Guid WorkId, long? Ordinal)> QueryOrdinals(IDbConnection connection, IEnumerable<Guid> workIds) =>
        connection.Query<(Guid WorkId, long? Ordinal)>(
            "SELECT id AS WorkId, CAST(ordinal AS INTEGER) AS Ordinal FROM works WHERE id IN @blobs;", new { blobs = Blobs(workIds) });

    /// <summary>One representative file (the lowest id) for each of these works.</summary>
    public static IEnumerable<(Guid WorkId, Guid AssetId)> QueryRepresentativeAssets(IDbConnection connection, IEnumerable<Guid> workIds) =>
        connection.Query<(Guid WorkId, Guid AssetId)>("""
            SELECT e.work_id AS WorkId, MIN(ma.id) AS AssetId
            FROM editions e
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            WHERE e.work_id IN @blobs
            GROUP BY e.work_id;
            """, new { blobs = Blobs(workIds) });

    /// <summary>The length in seconds of each of these files, where the stored inspection still matches the file.</summary>
    public static IEnumerable<(Guid AssetId, double Duration)> QueryDurations(IDbConnection connection, IEnumerable<Guid> assetIds) =>
        connection.Query<(Guid AssetId, double Duration)>("""
            SELECT pic.asset_id AS AssetId, pic.duration_secs AS Duration
            FROM media_assets ma
            INNER JOIN playback_inspection_cache pic ON pic.asset_id = ma.id AND pic.source_hash = ma.content_hash
            WHERE ma.id IN @assetBlobs AND pic.duration_secs IS NOT NULL;
            """, new { assetBlobs = Blobs(assetIds) });

    /// <summary>How far one profile has played each of these files (percent).</summary>
    public static IEnumerable<(Guid AssetId, double Progress)> QueryProgress(IDbConnection connection, Guid profile, IEnumerable<Guid> assetIds) =>
        connection.Query<(Guid AssetId, double Progress)>("""
            SELECT asset_id AS AssetId, progress_pct AS Progress
            FROM user_states
            WHERE user_id = @profile AND asset_id IN @assetBlobs;
            """, new { profile, assetBlobs = Blobs(assetIds) });

    /// <summary>One value per (entity, key): the largest stored value of each wanted key.</summary>
    public static IEnumerable<(Guid EntityId, string Key, string? Value)> QueryKeyValues(IDbConnection connection, IEnumerable<Guid> entityIds, string[] keys) =>
        connection.Query<(Guid EntityId, string Key, string? Value)>("""
            SELECT entity_id AS EntityId, key AS Key, CAST(MAX(value) AS TEXT) AS Value
            FROM canonical_values
            WHERE entity_id IN @entityBlobs AND key IN @keys
            GROUP BY entity_id, key;
            """, new { entityBlobs = Blobs(entityIds), keys });

    /// <summary>One file path for each work under the root, so the title's folder and each section's folder can be found.</summary>
    public static IEnumerable<(Guid WorkId, Guid? ParentWorkId, string FilePath)> QueryTreePaths(IDbConnection connection, Guid rootId) =>
        connection.Query<(Guid WorkId, Guid? ParentWorkId, string FilePath)>("""
            WITH RECURSIVE work_tree(id, parent_work_id) AS (
                SELECT w.id, w.parent_work_id FROM works w WHERE w.id = @rootId
                UNION ALL
                SELECT child.id, child.parent_work_id FROM works child INNER JOIN work_tree ON child.parent_work_id = work_tree.id
            )
            SELECT work_tree.id AS WorkId, work_tree.parent_work_id AS ParentWorkId, MIN(ma.file_path_root) AS FilePath
            FROM work_tree
            INNER JOIN editions e ON e.work_id = work_tree.id
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            WHERE ma.file_path_root IS NOT NULL AND ma.file_path_root <> ''
            GROUP BY work_tree.id, work_tree.parent_work_id
            ORDER BY work_tree.id;
            """, new { rootId });

    /// <summary>
    /// The work's best stored cover: kept under the work or its edition, with the row's type naming that owner (the access check resolves a "Work"
    /// row by its work and an "Edition" row by its edition, and nothing else); a picture the user chose first, then the preferred one.
    /// </summary>
    public static EditorCoverRow? QueryStoredCover(IDbConnection connection, Guid workId) =>
        connection.QueryFirstOrDefault<EditorCoverRow>("""
            SELECT ea.id AS AssetId, ea.primary_hex AS PrimaryHex, ea.secondary_hex AS SecondaryHex, ea.accent_hex AS AccentHex,
                   ea.local_image_path AS LocalImagePath
            FROM entity_assets ea
            WHERE ea.asset_type = 'CoverArt'
              AND ((ea.entity_type = 'Work' AND ea.entity_id = @workId)
                   OR (ea.entity_type = 'Edition' AND ea.entity_id IN (SELECT e.id FROM editions e WHERE e.work_id = @workId)))
              AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
            ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, CASE WHEN ea.entity_id = @workId THEN 0 ELSE 1 END,
                     COALESCE(ea.updated_at, ea.created_at) DESC
            LIMIT 1;
            """, new { workId });

    /// <summary>The shared artwork record linked under a stored picture's own id (the link id is the picture's id).</summary>
    public static EditorCoverRow? QuerySharedCover(IDbConnection connection, Guid pickedId) =>
        connection.QueryFirstOrDefault<EditorCoverRow>("""
            SELECT aa.id AS AssetId, aa.primary_hex AS PrimaryHex, aa.secondary_hex AS SecondaryHex, aa.accent_hex AS AccentHex
            FROM entity_artwork_links link
            INNER JOIN artwork_assets aa ON aa.id = link.artwork_asset_id
            WHERE link.id = @pickedId
            LIMIT 1;
            """, new { pickedId });

    /// <summary>The artwork record linked as a work's primary picture, for a work with no stored picture row.</summary>
    public static EditorCoverRow? QueryLinkedCover(IDbConnection connection, Guid rootId) =>
        connection.QueryFirstOrDefault<EditorCoverRow>("""
            SELECT link.artwork_asset_id AS AssetId, aa.primary_hex AS PrimaryHex, aa.secondary_hex AS SecondaryHex, aa.accent_hex AS AccentHex
            FROM entity_artwork_links link
            INNER JOIN artwork_assets aa ON aa.id = link.artwork_asset_id
            WHERE link.entity_id = @rootId AND link.entity_type = 'Work' AND link.role = 'Primary'
            ORDER BY link.is_user_override DESC, link.is_preferred DESC, link.sort_order, link.id
            LIMIT 1;
            """, new { rootId });

    private static byte[][] Blobs(IEnumerable<Guid> ids) => ids.Select(GuidSql.ToBlob).ToArray();
}
