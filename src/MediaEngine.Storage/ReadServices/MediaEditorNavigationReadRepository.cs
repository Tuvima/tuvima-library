using System.Data;
using Dapper;

namespace MediaEngine.Storage.ReadServices;

public sealed record EditorAssetSample(Guid AssetIdValue, string? FilePath, string? WritebackStatus)
{
    public Guid? AssetId => AssetIdValue;
}

public sealed record EditorLaunchWorkRow(Guid WorkId, string MediaType, string WorkKind, Guid? ParentWorkId, Guid? RootWorkId);

public sealed record EditorLaunchCollectionRow(Guid WorkId, string MediaType, string WorkKind, Guid? ParentWorkId, Guid? RootWorkId);
public sealed record EditorLaunchAssetRow(Guid AssetId, string? FilePath, string? WritebackStatus, Guid WorkId, string MediaType, string WorkKind, Guid? ParentWorkId, Guid? RootWorkId);

public sealed class NavigatorTreeRow
{
    public Guid WorkId { get; init; }
    public Guid? ParentWorkId { get; init; }
    public long Depth { get; init; }
    public string WorkKind { get; init; } = string.Empty;
    public long? Ordinal { get; init; }
    public long IsCatalogOnly { get; init; }
    public string Ownership { get; init; } = "Owned";
    public string? ParentKey { get; init; }
}

public sealed class NavigatorValueRow
{
    public Guid? ArtworkId { get; set; }
    public string? ArtworkShape { get; set; }
    public string? ProviderStillUrl { get; set; }
    public Guid WorkId { get; init; }
    public Guid? AssetId { get; init; }
    public string? AssetFilePath { get; init; }
    public string? AssetContentHash { get; init; }
    public string? AssetFormatLabel { get; init; }
    public string? WorkTitle { get; init; }
    public string? WorkShowName { get; init; }
    public string? WorkNetwork { get; init; }
    public string? WorkAlbum { get; init; }
    public string? WorkArtist { get; init; }
    public string? WorkSeries { get; init; }
    public string? WorkAuthor { get; init; }
    public string? WorkYear { get; init; }
    public string? WorkSeasonNumber { get; init; }
    public string? WorkDiscNumber { get; init; }
    public string? AssetTitle { get; init; }
    public string? AssetEpisodeTitle { get; init; }
    public string? AssetEpisodeNumber { get; init; }
    public string? AssetSeasonNumber { get; init; }
    public string? AssetTrackNumber { get; init; }
    public string? AssetDiscNumber { get; init; }
    public string? AssetSeriesPosition { get; init; }
    public string? AssetIssueNumber { get; init; }
    public string? AssetIssueTitle { get; init; }
    public string? WorkIssueTitle { get; init; }
    public string? AssetVolume { get; init; }
    public string? AssetFileSizeBytes { get; init; }
    public string? AssetVideoWidth { get; init; }
    public string? AssetVideoHeight { get; init; }
    public string? AssetVideoCodec { get; init; }
    public string? AssetAudioCodec { get; init; }
    public string? AssetBitrateKbps { get; init; }
    public string? AssetSampleRate { get; init; }
    public string? AssetContainer { get; init; }
    public string? InspectionFileSize { get; init; }
    public string? InspectionContainer { get; init; }
    public string? WorkDisplayOverridesJson { get; init; }
    public string? ParentKey { get; init; }
}

/// <summary>
/// The query text behind the editor's family navigator and its membership suggestions. Callers pass the
/// connection of their own unit of work.
/// </summary>
public static class MediaEditorNavigationReadRepository
{
    public static EditorLaunchWorkRow? FindLaunchWork(IDbConnection conn, Guid entityId) =>
        conn.QueryFirstOrDefault<EditorLaunchWorkRow>("""
            SELECT w.id                 AS WorkId,
                   w.media_type         AS MediaType,
                   w.work_kind          AS WorkKind,
                   w.parent_work_id     AS ParentWorkId,
                   COALESCE(gp.id, p.id, w.id) AS RootWorkId
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.id = @entityId
            LIMIT 1;
            """, new { entityId });

    public static EditorLaunchCollectionRow? FindLaunchCollection(IDbConnection conn, Guid entityId) =>
        conn.QueryFirstOrDefault<EditorLaunchCollectionRow>("""
            SELECT target.id             AS WorkId,
                   target.media_type     AS MediaType,
                   target.work_kind      AS WorkKind,
                   target.parent_work_id AS ParentWorkId,
                   target.id             AS RootWorkId
            FROM collections c
            INNER JOIN works w ON w.collection_id = c.id
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            INNER JOIN works target ON target.id = COALESCE(gp.id, p.id, w.id)
            WHERE c.id = @entityId
            ORDER BY
                CASE WHEN target.id = w.id THEN 0 ELSE 1 END,
                COALESCE(w.ordinal, 999999),
                w.id
            LIMIT 1;
            """, new { entityId });

    public static EditorLaunchAssetRow? FindLaunchAsset(IDbConnection conn, Guid entityId) =>
        conn.QueryFirstOrDefault<EditorLaunchAssetRow>("""
            SELECT a.id             AS AssetId,
                   a.file_path_root AS FilePath,
                   a.writeback_status AS WritebackStatus,
                   w.id             AS WorkId,
                   w.media_type     AS MediaType,
                   w.work_kind      AS WorkKind,
                   w.parent_work_id AS ParentWorkId,
                   COALESCE(gp.id, p.id, w.id) AS RootWorkId
            FROM media_assets a
            INNER JOIN editions e ON e.id = a.edition_id
            INNER JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE a.id = @entityId
            LIMIT 1;
            """, new { entityId });

    public static EditorAssetSample? GetRepresentativeAssetForWorkTree(IDbConnection conn, Guid workId) =>
        conn.QueryFirstOrDefault<EditorAssetSample>("""
            WITH RECURSIVE work_tree(id, depth) AS (
                SELECT @workId, 0
                UNION ALL
                SELECT child.id, work_tree.depth + 1
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.id
            )
            SELECT ma.id AS AssetIdValue,
                   ma.file_path_root AS FilePath,
                   ma.writeback_status AS WritebackStatus
            FROM work_tree
            INNER JOIN editions e ON e.work_id = work_tree.id
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            ORDER BY work_tree.depth,
                     ma.id
            LIMIT 1;
            """, new { workId });

    public static IReadOnlyList<NavigatorTreeRow> QueryNavigatorTree(IDbConnection conn, Guid rootWorkId) =>
        conn.Query<NavigatorTreeRow>("""
            WITH RECURSIVE work_tree(id, parent_work_id, depth) AS (
                SELECT w.id, w.parent_work_id, 0
                FROM works w
                WHERE w.id = @rootId
                UNION ALL
                SELECT child.id, child.parent_work_id, work_tree.depth + 1
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.id
            )
            SELECT work_tree.id             AS WorkId,
                   work_tree.parent_work_id AS ParentWorkId,
                   CAST(work_tree.depth AS INTEGER) AS Depth,
                   w.work_kind              AS WorkKind,
                   CAST(w.ordinal AS INTEGER) AS Ordinal,
                   CAST(w.is_catalog_only AS INTEGER) AS IsCatalogOnly,
                   CAST(COALESCE(w.ownership, 'Owned') AS TEXT) AS Ownership,
                   w.parent_key             AS ParentKey
            FROM work_tree
            INNER JOIN works w ON w.id = work_tree.id
            ORDER BY work_tree.depth,
                     COALESCE(w.parent_work_id, ''),
                     COALESCE(w.ordinal, 2147483647),
                     w.id;
            """, new { rootId = rootWorkId }).ToList();

    public static IReadOnlyList<NavigatorValueRow> QueryNavigatorParentValues(IDbConnection conn, string mediaType) =>
        conn.Query<NavigatorValueRow>("""
            SELECT w.id AS WorkId, NULL AS AssetId,
                   (SELECT link.artwork_asset_id FROM entity_artwork_links link
                    WHERE link.entity_id = w.id AND link.entity_type = 'Work' AND link.role = 'Primary'
                    ORDER BY link.is_preferred DESC, link.sort_order, link.id LIMIT 1) AS ArtworkId,
                   MAX(CASE WHEN cv.key = 'title' THEN cv.value END) AS WorkTitle,
                   MAX(CASE WHEN cv.key = 'show_name' THEN cv.value END) AS WorkShowName,
                   MAX(CASE WHEN cv.key = 'album' THEN cv.value END) AS WorkAlbum,
                   (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('album_artist', 'artist') ORDER BY CASE key WHEN 'album_artist' THEN 0 ELSE 1 END, ordinal LIMIT 1) AS WorkArtist,
                   MAX(CASE WHEN cv.key = 'series' THEN cv.value END) AS WorkSeries,
                   (SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('author', 'creator') ORDER BY CASE key WHEN 'author' THEN 0 ELSE 1 END, ordinal LIMIT 1) AS WorkAuthor,
                   COALESCE(MAX(CASE WHEN cv.key = 'year' THEN cv.value END), MAX(CASE WHEN cv.key = 'series_start_year' THEN cv.value END)) AS WorkYear,
                   w.parent_key AS ParentKey
            FROM works w LEFT JOIN canonical_values cv ON cv.entity_id = w.id
            WHERE w.media_type = @mediaType AND w.work_kind = 'parent'
              AND w.parent_work_id IS NULL
            GROUP BY w.id, w.parent_key;
            """, new { mediaType }).ToList();

    public static Dictionary<Guid, NavigatorValueRow> QueryNavigatorValues(IDbConnection conn, string[] workIdHexes) =>
        conn.Query<NavigatorValueRow>("""
            WITH representative_asset_ids AS (
                SELECT e.work_id AS WorkId,
                       MIN(ma.id) AS AssetId
                FROM editions e
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                WHERE LOWER(HEX(e.work_id)) IN @workIdHexes
                GROUP BY e.work_id
            ),
            representative_assets AS (
                SELECT rai.WorkId,
                       rai.AssetId,
                       ma.file_path_root AS FilePath,
                       ma.content_hash AS ContentHash,
                       e.format_label AS FormatLabel
                FROM representative_asset_ids rai
                INNER JOIN media_assets ma ON ma.id = rai.AssetId
                INNER JOIN editions e ON e.id = ma.edition_id
            )
            SELECT w.id AS WorkId,
                   ra.AssetId,
                   CAST(ra.FilePath AS TEXT) AS AssetFilePath,
                   CAST(ra.ContentHash AS TEXT) AS AssetContentHash,
                   CAST(ra.FormatLabel AS TEXT) AS AssetFormatLabel,
                   CAST(MAX(CASE WHEN wv.key = 'title' THEN wv.value END) AS TEXT) AS WorkTitle,
                   CAST(MAX(CASE WHEN wv.key = 'show_name' THEN wv.value END) AS TEXT) AS WorkShowName,
                   CAST(MAX(CASE WHEN wv.key = 'network' THEN wv.value END) AS TEXT) AS WorkNetwork,
                   CAST(MAX(CASE WHEN wv.key = 'album' THEN wv.value END) AS TEXT) AS WorkAlbum,
                   CAST((SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('album_artist', 'artist') ORDER BY CASE key WHEN 'album_artist' THEN 0 ELSE 1 END, ordinal LIMIT 1) AS TEXT) AS WorkArtist,
                   CAST(MAX(CASE WHEN wv.key = 'series' THEN wv.value END) AS TEXT) AS WorkSeries,
                   CAST((SELECT value FROM canonical_value_arrays WHERE entity_id = w.id AND key IN ('author', 'creator') ORDER BY ordinal LIMIT 1) AS TEXT) AS WorkAuthor,
                   CAST(MAX(CASE WHEN wv.key = 'year' THEN wv.value END) AS TEXT) AS WorkYear,
                   CAST(MAX(CASE WHEN wv.key = 'season_number' THEN wv.value END) AS TEXT) AS WorkSeasonNumber,
                   CAST(MAX(CASE WHEN wv.key = 'disc_number' THEN wv.value END) AS TEXT) AS WorkDiscNumber,
                   CAST(MAX(CASE WHEN av.key = 'title' THEN av.value END) AS TEXT) AS AssetTitle,
                   CAST(MAX(CASE WHEN av.key = 'issue_title' THEN av.value END) AS TEXT) AS AssetIssueTitle,
                   CAST(MAX(CASE WHEN wv.key = 'issue_title' THEN wv.value END) AS TEXT) AS WorkIssueTitle,
                   CAST(MAX(CASE WHEN av.key = 'episode_title' THEN av.value END) AS TEXT) AS AssetEpisodeTitle,
                   CAST(MAX(CASE WHEN av.key = 'episode_number' THEN av.value END) AS TEXT) AS AssetEpisodeNumber,
                   CAST(MAX(CASE WHEN av.key = 'season_number' THEN av.value END) AS TEXT) AS AssetSeasonNumber,
                   CAST(MAX(CASE WHEN av.key = 'track_number' THEN av.value END) AS TEXT) AS AssetTrackNumber,
                   CAST(MAX(CASE WHEN av.key = 'disc_number' THEN av.value END) AS TEXT) AS AssetDiscNumber,
                   CAST(MAX(CASE WHEN av.key = 'series_position' THEN av.value END) AS TEXT) AS AssetSeriesPosition,
                   CAST(MAX(CASE WHEN av.key = 'issue_number' THEN av.value END) AS TEXT) AS AssetIssueNumber,
                   CAST(MAX(CASE WHEN av.key = 'volume' THEN av.value END) AS TEXT) AS AssetVolume,
                   CAST(MAX(CASE WHEN av.key = 'file_size_bytes' THEN av.value END) AS TEXT) AS AssetFileSizeBytes,
                   CAST(MAX(CASE WHEN av.key = 'video_width' THEN av.value END) AS TEXT) AS AssetVideoWidth,
                   CAST(MAX(CASE WHEN av.key = 'video_height' THEN av.value END) AS TEXT) AS AssetVideoHeight,
                   CAST(MAX(CASE WHEN av.key = 'video_codec' THEN av.value END) AS TEXT) AS AssetVideoCodec,
                   CAST(MAX(CASE WHEN av.key = 'audio_codec' THEN av.value END) AS TEXT) AS AssetAudioCodec,
                   CAST(MAX(CASE WHEN av.key = 'bitrate_kbps' THEN av.value END) AS TEXT) AS AssetBitrateKbps,
                   CAST(MAX(CASE WHEN av.key = 'sample_rate' THEN av.value END) AS TEXT) AS AssetSampleRate,
                   CAST(MAX(CASE WHEN av.key = 'container' THEN av.value END) AS TEXT) AS AssetContainer,
                   CAST(pic.file_size AS TEXT) AS InspectionFileSize,
                   CAST(pic.container AS TEXT) AS InspectionContainer,
                   CAST(w.display_overrides_json AS TEXT) AS WorkDisplayOverridesJson,
                   COALESCE(
                   (SELECT ea.id FROM entity_assets ea WHERE (ea.entity_id = w.id
                        -- The editor also keeps a picture under the work's edition. One under a file id is left out: the artwork access check cannot resolve it.
                        OR (ea.entity_type = 'Edition' AND ea.entity_id IN (SELECT e.id FROM editions e WHERE e.work_id = w.id)))
                    AND ea.asset_type = CASE WHEN w.media_type = 'TV' AND w.work_kind != 'parent' THEN 'EpisodeStill'
                        WHEN w.media_type = 'TV' AND w.parent_work_id IS NOT NULL THEN 'SeasonPoster' ELSE 'CoverArt' END
                    AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
                    ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, COALESCE(ea.updated_at, ea.created_at) DESC LIMIT 1),
                   -- A season has no picture of its own any more (editor and details revision D9): it shows its show's poster.
                   (SELECT ea.id FROM entity_assets ea WHERE ea.entity_id = w.parent_work_id
                    AND w.media_type = 'TV' AND w.work_kind = 'parent'
                    AND ea.asset_type = 'CoverArt'
                    AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
                    ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, COALESCE(ea.updated_at, ea.created_at) DESC LIMIT 1)) AS ArtworkId,
                   (SELECT ea.aspect_class FROM entity_assets ea WHERE ea.entity_id = w.id
                    AND ea.asset_type = 'CoverArt' AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
                    ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, COALESCE(ea.updated_at, ea.created_at) DESC LIMIT 1) AS ArtworkShape,
                   -- The provider's own still address, for an episode that has no stored picture yet (the list shows it the same way).
                   COALESCE(CAST(MAX(CASE WHEN av.key IN ('episode_still_url', 'still_url') THEN av.value END) AS TEXT),
                            CAST(MAX(CASE WHEN wv.key IN ('episode_still_url', 'still_url') THEN wv.value END) AS TEXT)) AS ProviderStillUrl,
                   CAST(w.parent_key AS TEXT) AS ParentKey
            FROM works w
            LEFT JOIN representative_assets ra ON ra.WorkId = w.id
            LEFT JOIN playback_inspection_cache pic ON pic.asset_id = ra.AssetId AND pic.source_hash = ra.ContentHash
            LEFT JOIN canonical_values wv ON wv.entity_id = w.id
            LEFT JOIN canonical_values av ON av.entity_id = ra.AssetId
            WHERE LOWER(HEX(w.id)) IN @workIdHexes
            GROUP BY w.id, ra.AssetId, ra.FilePath, ra.ContentHash, ra.FormatLabel, pic.file_size, pic.container, w.display_overrides_json, w.parent_key;
            """, new { workIdHexes }).ToDictionary(row => row.WorkId);

    /// <summary>The works among the given ones (hex ids) that hold a non-empty value for one of the identity keys.</summary>
    public static HashSet<Guid> QueryWorksWithIdentityValue(IDbConnection conn, string[] hexes, IReadOnlyList<string> keys) =>
        conn.Query<Guid>("""
            SELECT DISTINCT cv.entity_id FROM canonical_values cv
            WHERE LOWER(HEX(cv.entity_id)) IN @hexes
              AND cv.key IN @keys AND NULLIF(cv.value, '') IS NOT NULL;
            """, new { hexes, keys }).ToHashSet();

    /// <summary>
    /// The works among the given ones (hex ids) whose first file holds an identity value;
    /// <paramref name="firstAssetOfWorkSql"/> is the editor's one rule for which file is first.
    /// </summary>
    public static IEnumerable<Guid> QueryWorksWhoseFirstFileHoldsIdentityValue(
        IDbConnection conn, string[] hexes, IReadOnlyList<string> keys, string firstAssetOfWorkSql) =>
        conn.Query<Guid>($"""
            SELECT DISTINCT e.work_id
            FROM editions e
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            INNER JOIN canonical_values cv ON cv.entity_id = ma.id
            WHERE LOWER(HEX(e.work_id)) IN @hexes
              AND ma.id = {firstAssetOfWorkSql}
              AND cv.key IN @keys AND NULLIF(cv.value, '') IS NOT NULL;
            """, new { hexes, keys });

    public static string? FindTvdbIdFromBridge(IDbConnection conn, Guid? entityId, string idType) =>
        conn.QueryFirstOrDefault<string?>("""
            SELECT id_value FROM bridge_ids
            WHERE entity_id = @entityId AND id_type = @idType
            LIMIT 1;
            """, new { entityId, idType });

    public static string? FindTvdbIdFromCanonicalValue(IDbConnection conn, Guid? entityId, string idType) =>
        conn.QueryFirstOrDefault<string?>("""
            SELECT value FROM canonical_values
            WHERE entity_id = @entityId AND key = @idType
            LIMIT 1;
            """, new { entityId, idType });

    public static IReadOnlyList<NavigatorTreeRow> QuerySeasonRows(IDbConnection conn, Guid showId) =>
        conn.Query<NavigatorTreeRow>("""
            SELECT w.id             AS WorkId,
                   w.parent_work_id AS ParentWorkId,
                   CAST(1 AS INTEGER) AS Depth,
                   w.work_kind      AS WorkKind,
                   CAST(w.ordinal AS INTEGER) AS Ordinal,
                   CAST(w.is_catalog_only AS INTEGER) AS IsCatalogOnly,
                   w.parent_key     AS ParentKey
            FROM works w
            WHERE w.parent_work_id = @showId
              AND w.work_kind = 'parent'
            ORDER BY COALESCE(w.ordinal, 2147483647), w.id;
            """, new { showId }).ToList();

    public static Guid? FindPrimaryArtworkAssetId(IDbConnection conn, Guid entityId) =>
        conn.QueryFirstOrDefault<Guid?>("""
            SELECT artwork_asset_id FROM entity_artwork_links
            WHERE entity_id = @entityId AND entity_type = 'Work' AND role = 'Primary'
            ORDER BY is_preferred DESC, sort_order, id LIMIT 1;
            """, new { entityId });
}
