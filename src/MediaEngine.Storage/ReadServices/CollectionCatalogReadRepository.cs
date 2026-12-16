using System.Data;
using Dapper;
using MediaEngine.Domain.Services;

namespace MediaEngine.Storage.ReadServices;

public sealed class SongValueRow
{
    public Guid EntityId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string? Value { get; init; }
}

public sealed class SongParentRow
{
    public Guid WorkId { get; init; }
    public Guid? ParentWorkId { get; init; }
    public string? WorkKind { get; init; }
}

public sealed class WorkParentRow
{
    public Guid WorkId { get; init; }
    public Guid? ParentId { get; init; }
}

public sealed class CollectionArtworkItemRow
{
    public Guid WorkId { get; init; }
    public string? Title { get; init; }
    public string? MediaType { get; init; }
    public Guid? MediaAssetId { get; init; }
    public Guid? CoverAssetId { get; init; }
    public string? ArtworkType { get; init; }
    public string? CoverUrl { get; init; }
    public string? Description { get; init; }
    public string? Year { get; init; }
    public string? Author { get; init; }
    public string? Artist { get; init; }
    public string? ContentRating { get; init; }
    public string? Runtime { get; init; }
    public string? Duration { get; init; }
    public string? PageCount { get; init; }
    public string? Rating { get; init; }
    public string? PrimaryColor { get; init; }
    public string? SecondaryColor { get; init; }
    public string? AccentColor { get; init; }
    public string? LocalImagePath { get; init; }
}

public sealed class CollectionMediaMetadataRow
{
    public string MediaType { get; init; } = string.Empty;
    public string? Year { get; init; }
}

public sealed class GeneratedCollectionItemRow
{
    public Guid WorkId { get; init; }
    public string Title { get; init; } = string.Empty;
    public object? Creator { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string WorkKind { get; init; } = string.Empty;
    public Guid? MediaAssetId { get; init; }
    public string? CoverUrl { get; init; }
    public Guid? StructuralCollectionId { get; init; }
    public int LegacySortOrder { get; init; }
    public double? WorkOrdinalSort { get; init; }
    public double? ManifestOrdinal { get; init; }
    public string? ManifestOrdinalScopeQid { get; init; }
    public string? ManifestSeriesQid { get; init; }
    public string? ManifestRawOrdinal { get; init; }
    public string? MembershipScope { get; init; }
    public int IsExpandedFromCollection { get; init; }
    public string? PublicationDate { get; init; }
    public string? RetailSeriesPosition { get; init; }

    /// <summary>The Work's stored position in this shelf's Series (its <c>series_placement</c> pair), when it has one.</summary>
    public string? SeriesPlacementPosition { get; init; }

    // The Work's own number in this Series (its stored pair) first, then today's single-number chain.
    private double? OwnOrdinalSort => SeriesPositionPairs.SortValueOf(SeriesPlacementPosition) ?? WorkOrdinalSort;

    public SeriesOrderInput ToOrderInput() => SeriesOrdering.BuildInput(
        MembershipScope,
        ManifestOrdinal,
        ManifestOrdinalScopeQid,
        ManifestSeriesQid,
        OwnOrdinalSort,
        PublicationDate,
        Title);

    public string? ToPositionLabel() => SeriesOrdering.DisplayNumber(
        MembershipScope,
        SeriesOrdering.OrdinalBelongsToSeries(ManifestOrdinalScopeQid, ManifestSeriesQid) ? ManifestRawOrdinal : null,
        string.IsNullOrWhiteSpace(SeriesPlacementPosition) ? RetailSeriesPosition : SeriesPlacementPosition,
        OwnOrdinalSort);
}

public sealed class CollectionDisplayWorkRow
{
    public Guid WorkId { get; init; }
    public Guid? SourceWorkId { get; init; }
}

/// <summary>
/// The query text behind the collection catalogue and the item lists of collections: members resolve to their
/// display roots, owned files are counted and cards are filled in. Callers pass the connection of their own unit
/// of work and the chunk of ids to look at (the most ids sent in one statement is the caller's rule).
/// </summary>
public static class CollectionCatalogReadRepository
{
    internal const string FormatIdentity = """
        CASE WHEN w.match_level = 'work' AND w.wikidata_status IN ('confirmed','auto_aligned','user_confirmed','user_replaced','manual')
            THEN w.wikidata_qid END
        """;

    public static Dictionary<Guid, string?> FormatIdentities(IDbConnection connection, IEnumerable<Guid> ids, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return ids.Distinct().Chunk(500).SelectMany(chunk => connection.Query<ResolvedMetadataRow>(new CommandDefinition(
            $"SELECT w.id AS WorkId, {FormatIdentity} AS FormatIdentity FROM works w WHERE w.id IN @chunk -- readiness: id lookup after owned and authorized collection resolution",
            new { chunk = chunk.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct))).ToDictionary(row => row.WorkId, row => row.FormatIdentity);
    }

    public static Task<int> CountSongsAsync(IDbConnection conn, Guid sourceWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<int>(conn.ExecuteScalar<int>(new CommandDefinition(
            "-- readiness: an id lookup of one work the caller already named\nSELECT COUNT(*) FROM works WHERE id = @sourceWorkId AND media_type = 'Music' AND work_kind <> 'parent';",
            new { sourceWorkId },
            cancellationToken: ct)));
    }

    /// <summary>The album and duration values of the given works and files.</summary>
    public static Task<IEnumerable<SongValueRow>> QuerySongValuesAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = chunk.Select(GuidSql.ToBlob).ToArray();
        return Task.FromResult<IEnumerable<SongValueRow>>(conn.Query<SongValueRow>(new CommandDefinition(
            """
            -- readiness: reads two descriptive values of works and files the page already lists
            SELECT cv.entity_id AS EntityId, cv.key AS Key, CAST(cv.value AS TEXT) AS Value
            FROM canonical_values cv
            WHERE cv.entity_id IN @Ids AND cv.key IN ('album', 'duration_sec', 'duration_seconds');
            """,
            new { Ids = ids },
            cancellationToken: ct)));
    }

    /// <summary>The album work and kind of the given works.</summary>
    public static Task<IEnumerable<SongParentRow>> QuerySongParentsAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = chunk.Select(GuidSql.ToBlob).ToArray();
        return Task.FromResult<IEnumerable<SongParentRow>>(conn.Query<SongParentRow>(new CommandDefinition(
            "-- readiness: the album work and kind of works the page already lists\nSELECT w.id AS WorkId, w.parent_work_id AS ParentWorkId, w.work_kind AS WorkKind FROM works w WHERE w.id IN @Ids;",
            new { Ids = ids },
            cancellationToken: ct)));
    }

    /// <summary>The album name kept on the album work of songs a page already lists.</summary>
    public static Task<IEnumerable<SongValueRow>> QueryAlbumValuesAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<SongValueRow>>(conn.Query<SongValueRow>(new CommandDefinition(
            """
            -- readiness: reads the album name kept on the album work of songs the page already lists
            SELECT cv.entity_id AS EntityId, cv.key AS Key, CAST(cv.value AS TEXT) AS Value
            FROM canonical_values cv
            WHERE cv.entity_id IN @Ids AND cv.key = 'album';
            """,
            new { Ids = chunk.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct)));
    }

    /// <summary>The given works and every ancestor of them.</summary>
    public static Task<IEnumerable<CollectionDisplayWorkRow>> QueryWorksWithAncestorsAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<CollectionDisplayWorkRow>>(conn.Query<CollectionDisplayWorkRow>(new CommandDefinition(
            """
            -- readiness: ancestors of works whose ids come from Ready-gated reads
            WITH RECURSIVE ancestors(WorkId, ParentId) AS (
                SELECT w.id, w.parent_work_id
                FROM works w
                WHERE w.id IN @WorkIds
                UNION
                SELECT parent.id, parent.parent_work_id
                FROM works parent
                INNER JOIN ancestors ON parent.id = ancestors.ParentId
            )
            SELECT WorkId FROM ancestors;
            """,
            new { WorkIds = chunk.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct)));
    }

    /// <summary>The display root of each given work.</summary>
    public static Task<IEnumerable<CollectionDisplayWorkRow>> QueryFoldedRootsAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, bool songsAreMembers, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<CollectionDisplayWorkRow>>(conn.Query<CollectionDisplayWorkRow>(new CommandDefinition(
            """
            -- readiness: turns work ids into their display roots; the ids come from Ready-gated reads
            SELECT w.id AS SourceWorkId,
                   CASE
                       WHEN @SongsAreMembers = 1 AND w.media_type = 'Music' AND w.work_kind <> 'parent' THEN w.id
                       WHEN w.work_kind = 'child' THEN COALESCE(gp.id, p.id, w.id)
                       WHEN w.work_kind = 'parent' AND p.id IS NOT NULL THEN COALESCE(gp.id, p.id, w.id)
                       ELSE w.id
                   END AS WorkId
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.id IN @WorkIds;
            """,
            new { WorkIds = chunk.Select(GuidSql.ToBlob).ToArray(), SongsAreMembers = songsAreMembers ? 1 : 0 },
            cancellationToken: ct)));
    }

    /// <summary>The given works that are, or have below them, a visible, Ready, non-Vault owned file.</summary>
    public static Task<IEnumerable<CollectionDisplayWorkRow>> QueryOwnedRootsAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        return Task.FromResult<IEnumerable<CollectionDisplayWorkRow>>(conn.Query<CollectionDisplayWorkRow>(new CommandDefinition(
            $"""
            WITH RECURSIVE work_tree(RootWorkId, WorkId) AS (
                SELECT w.id AS RootWorkId,
                       w.id AS WorkId
                FROM works w
                WHERE w.id IN @WorkIds
                UNION
                SELECT work_tree.RootWorkId,
                       child.id AS WorkId
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.WorkId
            ),
            -- Constrain both branches of the ownership view before joining to the recursive tree.
            member_files AS MATERIALIZED (
                SELECT work_id, asset_id FROM work_owned_assets WHERE work_id IN (SELECT WorkId FROM work_tree)
            )
            SELECT DISTINCT work_tree.RootWorkId AS WorkId
            FROM work_tree
            INNER JOIN works leaf_w ON leaf_w.id = work_tree.WorkId
            INNER JOIN member_files woa ON woa.work_id = work_tree.WorkId
            INNER JOIN media_assets ma ON ma.id = woa.asset_id
            WHERE {visibleAssetPredicate}
              AND {VaultSql.NotVaultAsset("ma.id")}
              AND {WorkReadinessSql.ReadyWorkPredicate("leaf_w")};
            """,
            new { WorkIds = chunk.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct)));
    }

    /// <summary>Every work that has a visible, Ready, non-Vault owned file.</summary>
    public static Task<List<Guid>> QueryOwnedLeafWorkIdsAsync(IDbConnection conn, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        return Task.FromResult<List<Guid>>((conn.Query<CollectionDisplayWorkRow>(new CommandDefinition(
            $"""
            SELECT DISTINCT woa.work_id AS WorkId
            FROM work_owned_assets woa
            INNER JOIN works leaf_w ON leaf_w.id = woa.work_id
            INNER JOIN media_assets ma ON ma.id = woa.asset_id
            WHERE {visibleAssetPredicate}
              AND {VaultSql.NotVaultAsset("ma.id")}
              AND {WorkReadinessSql.ReadyWorkPredicate("leaf_w")};
            """,
            cancellationToken: ct))).Select(row => row.WorkId).ToList());
    }

    /// <summary>The parent of every work that has one.</summary>
    public static Task<Dictionary<Guid, Guid?>> QueryWorkParentsAsync(IDbConnection conn, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<Dictionary<Guid, Guid?>>((conn.Query<WorkParentRow>(new CommandDefinition(
            """
            -- readiness: parent links only; the owned leaves above are already Ready-gated
            SELECT id AS WorkId, parent_work_id AS ParentId FROM works WHERE parent_work_id IS NOT NULL;
            """,
            cancellationToken: ct))).ToDictionary(row => row.WorkId, row => row.ParentId));
    }

    /// <summary>The media type and year of the given works.</summary>
    public static Task<IEnumerable<CollectionMediaMetadataRow>> QueryMediaMetadataAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> chunk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<CollectionMediaMetadataRow>>(conn.Query<CollectionMediaMetadataRow>(new CommandDefinition(
            """
            -- readiness: type and year of works whose ids come from Ready-gated reads
            SELECT w.media_type AS MediaType,
                   COALESCE(
                       (SELECT NULLIF(cv.value, '')
                        FROM canonical_values cv
                        WHERE cv.entity_id = w.id AND cv.key = 'release_year'
                        LIMIT 1),
                       (SELECT NULLIF(cv.value, '')
                        FROM canonical_values cv
                        WHERE cv.entity_id = w.id AND cv.key = 'year'
                        LIMIT 1)) AS Year
            FROM works w
            WHERE w.id IN @WorkIds
            """,
            new { WorkIds = chunk.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct)));
    }

    /// <summary>The display roots of the given works (one list parameter, however many ids).</summary>
    public static Task<List<CollectionDisplayWorkRow>> QueryDisplayRootsAsync(
        IDbConnection conn, IReadOnlyCollection<Guid> workIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<List<CollectionDisplayWorkRow>>((conn.Query<CollectionDisplayWorkRow>(new CommandDefinition(
            $"""
            -- readiness: turns work ids into their display roots; the ids come from Ready-gated reads
            WITH RECURSIVE source_roots(SourceWorkId, RootWorkId, RootMediaType) AS (
                SELECT DISTINCT
                       w.id AS SourceWorkId,
                       CASE
                           WHEN w.work_kind = 'child' THEN COALESCE(gp.id, p.id, w.id)
                           WHEN w.work_kind = 'parent' AND p.id IS NOT NULL THEN COALESCE(gp.id, p.id, w.id)
                           ELSE w.id
                       END AS RootWorkId,
                       COALESCE(gp.media_type, p.media_type, w.media_type) AS RootMediaType
                FROM works w
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                WHERE w.id IN (SELECT unhex(value) FROM json_each(@WorkIds))
            ),
            work_tree(SourceWorkId, RootWorkId, RootMediaType, WorkId) AS (
                SELECT SourceWorkId,
                       RootWorkId,
                       RootMediaType,
                       SourceWorkId
                FROM source_roots
                UNION ALL
                SELECT work_tree.SourceWorkId,
                       work_tree.RootWorkId,
                       work_tree.RootMediaType,
                       child.id
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.WorkId
            )
            SELECT DISTINCT
                   SourceWorkId,
                   CASE
                       WHEN LOWER(RootMediaType) LIKE '%tv%'
                         OR LOWER(RootMediaType) LIKE '%comic%'
                         OR LOWER(RootMediaType) LIKE '%music%'
                       THEN RootWorkId
                       ELSE WorkId
                   END AS WorkId
            FROM work_tree
            WHERE LOWER(RootMediaType) LIKE '%tv%'
               OR LOWER(RootMediaType) LIKE '%comic%'
               OR LOWER(RootMediaType) LIKE '%music%'
               OR EXISTS (
                   SELECT 1
                   FROM work_owned_assets woa
                   WHERE woa.work_id = work_tree.WorkId
                     AND {VaultSql.NotVaultAsset("woa.asset_id")}
               );
            """,
            new { WorkIds = GuidSql.ToJsonHexArray(workIds) },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The item rows of the given display works for one collection.</summary>
    public static Task<IEnumerable<GeneratedCollectionItemRow>> QueryGeneratedItemsAsync(
        IDbConnection conn,
        Guid collectionId,
        IReadOnlyCollection<Guid> chunk,
        IReadOnlySet<Guid>? allowedMemberIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var visibleWorkPredicate = WorkReadinessSql.ReadyWorkPredicate("w");
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        return Task.FromResult<IEnumerable<GeneratedCollectionItemRow>>(conn.Query<GeneratedCollectionItemRow>(new CommandDefinition(
            $"""
            WITH RECURSIVE work_tree(RootWorkId, WorkId) AS (
                SELECT w.id AS RootWorkId,
                       w.id AS WorkId
                FROM works w
                WHERE w.id IN @WorkIds
                UNION ALL
                SELECT work_tree.RootWorkId,
                       child.id AS WorkId
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.WorkId
            ),
            representative_assets AS (
                SELECT work_tree.RootWorkId AS WorkId,
                       MIN(ma.id) AS AssetId
                FROM work_tree
                INNER JOIN editions e ON e.work_id = work_tree.WorkId
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                WHERE {visibleAssetPredicate}
                  AND {VaultSql.NotVaultAsset("ma.id")}
                  {CollectionAssetAllowList.Clause("work_tree.WorkId", allowedMemberIds)}
                GROUP BY work_tree.RootWorkId
            )
            SELECT w.id AS WorkId,
                   w.work_kind AS WorkKind,
                   COALESCE(
                       NULLIF(title_work.value, ''),
                       NULLIF(title_asset.value, ''),
                       NULLIF(episode_title.value, ''),
                       NULLIF(show_name.value, ''),
                       NULLIF(series_item.item_label, ''),
                       'Untitled'
                   ) AS Title,
                   COALESCE(
                       (SELECT NULLIF(cva.value, '')
                        FROM canonical_value_arrays cva
                        WHERE cva.entity_id = w.id
                          AND cva.key IN ('author', 'album_artist', 'artist', 'director')
                        ORDER BY CASE cva.key
                                     WHEN 'author' THEN 1
                                     WHEN 'album_artist' THEN 2
                                     WHEN 'artist' THEN 3
                                     ELSE 4
                                 END,
                                 cva.ordinal
                        LIMIT 1),
                       (SELECT NULLIF(cva.value, '')
                        FROM canonical_value_arrays cva
                        WHERE cva.entity_id = ra.AssetId
                          AND cva.key IN ('author', 'album_artist', 'artist', 'director')
                        ORDER BY CASE cva.key
                                     WHEN 'author' THEN 1
                                     WHEN 'album_artist' THEN 2
                                     WHEN 'artist' THEN 3
                                     ELSE 4
                                 END,
                                 cva.ordinal
                        LIMIT 1)) AS Creator,
                   w.media_type AS MediaType,
                   ra.AssetId AS MediaAssetId,
                   CASE
                       WHEN LOWER(COALESCE(w.work_kind, '')) = 'parent'
                            AND LOWER(COALESCE(w.media_type, '')) LIKE '%tv%'
                           THEN NULLIF(cover_work.value, '')
                       ELSE COALESCE(
                           NULLIF(cover_work.value, ''),
                           NULLIF(cover_asset.value, '')
                       )
                   END AS CoverUrl,
                   (SELECT c.id
                    FROM work_tree member_tree
                    INNER JOIN collection_items member_item
                        ON member_item.work_id = member_tree.WorkId
                    INNER JOIN collections c
                        ON c.id = member_item.collection_id
                    WHERE member_tree.RootWorkId = w.id
                      AND c.id <> @CollectionId
                      AND LOWER(COALESCE(c.group_by_field, '')) IN ('series', 'show_name')
                    ORDER BY CASE WHEN c.parent_collection_id = @CollectionId THEN 0 ELSE 1 END,
                             c.created_at,
                             c.id
                    LIMIT 1) AS StructuralCollectionId,
                   CAST(COALESCE(w.ordinal, series_item.sort_order, 999999) AS INTEGER) AS LegacySortOrder,
                   CAST(COALESCE(w.ordinal_sort, w.ordinal) AS REAL) AS WorkOrdinalSort,
                   series_item.parsed_ordinal AS ManifestOrdinal,
                   series_item.ordinal_scope_qid AS ManifestOrdinalScopeQid,
                   series_item.series_qid AS ManifestSeriesQid,
                   series_item.raw_ordinal AS ManifestRawOrdinal,
                   series_item.membership_scope AS MembershipScope,
                   COALESCE(series_item.is_expanded_from_collection, 0) AS IsExpandedFromCollection,
                   COALESCE(
                       NULLIF(series_item.publication_date, ''),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '')
                        FROM canonical_values cv
                        WHERE cv.entity_id IN (w.id, ra.AssetId)
                          AND cv.key IN ('publication_date', 'release_date', 'year')
                        ORDER BY CASE cv.key WHEN 'publication_date' THEN 0 WHEN 'release_date' THEN 1 ELSE 2 END, cv.entity_id
                        LIMIT 1)) AS PublicationDate,
                   COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ra.AssetId AND cv.key = 'series_position' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'series_position' LIMIT 1)) AS RetailSeriesPosition,
                   COALESCE(
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = ra.AssetId AND cva.key = 'series_placement' AND cva.value_qid = (SELECT c.wikidata_qid FROM collections c WHERE c.id = @CollectionId) COLLATE NOCASE ORDER BY cva.ordinal LIMIT 1),
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = w.id AND cva.key = 'series_placement' AND cva.value_qid = (SELECT c.wikidata_qid FROM collections c WHERE c.id = @CollectionId) COLLATE NOCASE ORDER BY cva.ordinal LIMIT 1)) AS SeriesPlacementPosition
            FROM works w
            LEFT JOIN representative_assets ra ON ra.WorkId = w.id
            LEFT JOIN canonical_values title_work ON title_work.entity_id = w.id AND title_work.key = 'title'
            LEFT JOIN canonical_values title_asset ON title_asset.entity_id = ra.AssetId AND title_asset.key = 'title'
            LEFT JOIN canonical_values episode_title ON episode_title.entity_id = w.id AND episode_title.key = 'episode_title'
            LEFT JOIN canonical_values show_name ON show_name.entity_id = w.id AND show_name.key = 'show_name'
            LEFT JOIN canonical_values cover_work ON cover_work.entity_id = w.id AND cover_work.key IN ('cover_url', 'cover', 'poster_url', 'poster', 'episode_still_url', 'episode_still', 'still_url', 'still')
            LEFT JOIN canonical_values cover_asset ON cover_asset.entity_id = ra.AssetId AND cover_asset.key IN ('cover_url', 'cover', 'poster_url', 'poster', 'episode_still_url', 'episode_still', 'still_url', 'still')
            LEFT JOIN series_manifest_items series_item ON series_item.linked_work_id = w.id AND series_item.collection_id = @CollectionId
            WHERE w.id IN @WorkIds
              AND ({visibleWorkPredicate} OR ra.AssetId IS NOT NULL)
            ORDER BY w.id;
            """,
            new
            {
                CollectionId = collectionId,
                AllowedHex = CollectionAssetAllowList.ToJson(allowedMemberIds),
                WorkIds = chunk.Select(GuidSql.ToBlob).ToArray(),
            },
            cancellationToken: ct)));
    }

    /// <summary>The artwork card rows of the given display works.</summary>
    public static Task<List<CollectionArtworkItemRow>> QueryArtworkItemsAsync(
        IDbConnection conn,
        IReadOnlyCollection<Guid> workIds,
        IReadOnlySet<Guid>? allowedMemberIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var visibleWorkPredicate = WorkReadinessSql.ReadyWorkPredicate("w");
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        return Task.FromResult<List<CollectionArtworkItemRow>>((conn.Query<CollectionArtworkItemRow>(new CommandDefinition(
            $"""
            WITH RECURSIVE work_tree(RootWorkId, WorkId) AS (
                SELECT w.id AS RootWorkId,
                       w.id AS WorkId
                FROM works w
                WHERE w.id IN @WorkIds
                UNION ALL
                SELECT work_tree.RootWorkId,
                       child.id AS WorkId
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.WorkId
            ),
            representative_assets AS (
                SELECT work_tree.RootWorkId AS WorkId,
                       MIN(ma.id) AS AssetId
                FROM work_tree
                INNER JOIN editions e ON e.work_id = work_tree.WorkId
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                WHERE {visibleAssetPredicate}
                  AND {VaultSql.NotVaultAsset("ma.id")}
                  {CollectionAssetAllowList.Clause("work_tree.WorkId", allowedMemberIds)}
                GROUP BY work_tree.RootWorkId
            )
            SELECT w.id AS WorkId,
                   COALESCE(NULLIF(title_work.value, ''), NULLIF(episode_title.value, ''), NULLIF(show_name.value, ''), NULLIF(series_item.item_label, ''), 'Untitled') AS Title,
                   w.media_type AS MediaType,
                   ra.AssetId AS MediaAssetId,
                   preferred_cover.id AS CoverAssetId,
                   preferred_cover.asset_type AS ArtworkType,
                   COALESCE(NULLIF(cover_work.value, ''), NULLIF(cover_asset.value, '')) AS CoverUrl,
                   COALESCE(
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'short_description' LIMIT 1),
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'description' LIMIT 1)) AS Description,
                   COALESCE(
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'release_year' LIMIT 1),
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'year' LIMIT 1)) AS Year,
                   (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = w.id AND cva.key = 'author' ORDER BY cva.ordinal LIMIT 1) AS Author,
                   (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = w.id AND cva.key IN ('album_artist', 'artist') ORDER BY CASE cva.key WHEN 'album_artist' THEN 1 ELSE 2 END, cva.ordinal LIMIT 1) AS Artist,
                   COALESCE(
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'content_rating' LIMIT 1),
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'certification' LIMIT 1)) AS ContentRating,
                   (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'runtime' LIMIT 1) AS Runtime,
                   (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'duration' LIMIT 1) AS Duration,
                   (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'page_count' LIMIT 1) AS PageCount,
                   COALESCE(
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'rating' LIMIT 1),
                       (SELECT NULLIF(cv.value, '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'star_rating' LIMIT 1)) AS Rating,
                   COALESCE(NULLIF(primary_work.value, ''), NULLIF(cover_primary_work.value, ''), NULLIF(preferred_cover.primary_hex, '')) AS PrimaryColor,
                   COALESCE(NULLIF(secondary_work.value, ''), NULLIF(cover_secondary_work.value, ''), NULLIF(preferred_cover.secondary_hex, '')) AS SecondaryColor,
                   COALESCE(NULLIF(accent_work.value, ''), NULLIF(dominant_work.value, ''), NULLIF(cover_accent_work.value, ''), NULLIF(preferred_cover.accent_hex, '')) AS AccentColor,
                   COALESCE(NULLIF(preferred_cover.local_image_path_s, ''), NULLIF(preferred_cover.local_image_path_m, ''), NULLIF(preferred_cover.local_image_path, '')) AS LocalImagePath
            FROM works w
            LEFT JOIN representative_assets ra ON ra.WorkId = w.id
            LEFT JOIN entity_assets preferred_cover ON preferred_cover.id = (
                SELECT ea.id
                FROM entity_assets ea
                WHERE ea.entity_id = w.id
                  AND ea.entity_type = 'Work'
                  AND ea.asset_type IN ('CoverArt', 'Background', 'Banner')
                ORDER BY CASE ea.asset_type
                             WHEN 'CoverArt' THEN 0
                             WHEN 'Background' THEN 1
                             ELSE 2
                         END,
                         ea.is_preferred DESC,
                         ea.created_at DESC,
                         ea.id
                LIMIT 1
            )
            LEFT JOIN canonical_values title_work ON title_work.entity_id = w.id AND title_work.key = 'title'
            LEFT JOIN canonical_values episode_title ON episode_title.entity_id = w.id AND episode_title.key = 'episode_title'
            LEFT JOIN canonical_values show_name ON show_name.entity_id = w.id AND show_name.key = 'show_name'
            LEFT JOIN canonical_values cover_asset ON cover_asset.entity_id = ra.AssetId AND cover_asset.key IN ('cover_url', 'cover', 'poster_url', 'poster', 'episode_still_url', 'episode_still', 'still_url', 'still')
            LEFT JOIN canonical_values cover_work ON cover_work.entity_id = w.id AND cover_work.key IN ('cover_url', 'cover', 'poster_url', 'poster', 'episode_still_url', 'episode_still', 'still_url', 'still')
            LEFT JOIN canonical_values primary_work ON primary_work.entity_id = w.id AND primary_work.key = 'artwork_primary_hex'
            LEFT JOIN canonical_values secondary_work ON secondary_work.entity_id = w.id AND secondary_work.key = 'artwork_secondary_hex'
            LEFT JOIN canonical_values accent_work ON accent_work.entity_id = w.id AND accent_work.key = 'artwork_accent_hex'
            LEFT JOIN canonical_values dominant_work ON dominant_work.entity_id = w.id AND dominant_work.key = 'dominant_color'
            LEFT JOIN canonical_values cover_primary_work ON cover_primary_work.entity_id = w.id AND cover_primary_work.key = 'cover_primary_hex'
            LEFT JOIN canonical_values cover_secondary_work ON cover_secondary_work.entity_id = w.id AND cover_secondary_work.key = 'cover_secondary_hex'
            LEFT JOIN canonical_values cover_accent_work ON cover_accent_work.entity_id = w.id AND cover_accent_work.key = 'cover_accent_hex'
            LEFT JOIN series_manifest_items series_item ON series_item.linked_work_id = w.id
            WHERE w.id IN @WorkIds
              AND ({visibleWorkPredicate} OR ra.AssetId IS NOT NULL)
            """,
            new
            {
                WorkIds = workIds.Select(GuidSql.ToBlob).ToArray(),
                AllowedHex = CollectionAssetAllowList.ToJson(allowedMemberIds),
            },
            cancellationToken: ct))).ToList());
    }
}
