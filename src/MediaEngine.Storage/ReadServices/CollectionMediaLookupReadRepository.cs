using Dapper;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

public sealed class CollectionMediaLookupRow
{
    public Guid WorkId { get; init; }
    public Guid? CollectionId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string? WorkKind { get; init; }
    public int? Ordinal { get; init; }
    public Guid? AssetId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Creator { get; init; }
    public string? Year { get; init; }
    public string? RootArtworkUrl { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? ShowName { get; init; }
    public string? SeasonNumber { get; init; }
    public string? Album { get; init; }
    public string? Artist { get; init; }
}

public sealed class ResolvedCollectionItemRow
{
    public string ItemId { get; init; } = string.Empty;
    public Guid WorkId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Creator { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public string? WorkKind { get; init; }
    public string? CoverUrl { get; init; }
    public Guid? CoverAssetId { get; init; }
    public Guid? AssetId { get; init; }
    public int SortOrder { get; init; }
}

public sealed class ResolvedMetadataRow
{
    public string? FormatIdentity { get; init; }
    public Guid WorkId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public Guid? AssetId { get; init; }
    public Guid? CoverAssetId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Creator { get; init; }
    public string? Year { get; init; }
    public string? CoverUrl { get; init; }
}

/// <summary>How many Works of one media type.</summary>
public sealed class MediaTypeCountRow
{
    public string MediaType { get; init; } = string.Empty;
    public long ItemCount { get; init; }
}

/// <summary>Reads Works by id for the collection editor and the media lookup: their title, creator, artwork and year, and how many of each media type there are.</summary>
public sealed class CollectionMediaLookupReadRepository(IDatabaseConnection db)
{
    /// <summary>Title, creator, year and artwork of the named Works (outside Vault libraries).</summary>
    public Task<List<ResolvedMetadataRow>> ReadResolvedMetadataAsync(IReadOnlyList<Guid> workIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        // The borrowed audiobook year is worked out once for the audiobooks among the requested works.
        var resolvedRelatedBookYearCte = MediaDateSql.RelatedBookOriginalYearCte(
            "resolved_related_book_year",
            """
            -- readiness: candidates for the borrowed year only; the read's own rows carry the Ready filter
            SELECT ra_candidate.WorkId AS work_id, ra_candidate.AssetId AS asset_id
            FROM representative_assets ra_candidate
            INNER JOIN works audiobook_work ON audiobook_work.id = ra_candidate.WorkId
            WHERE LOWER(COALESCE(audiobook_work.media_type, '')) LIKE '%audio%'
            """,
            "rby_");
        var resolvedDisplayYearSql = MediaDateSql.DisplayOriginalYear(
            "w.id",
            "COALESCE(gp.id, p.id, w.id)",
            "ra.AssetId",
            "w.media_type",
            MediaDateSql.RelatedBookYearLookup("resolved_related_book_year", "w.id", "ra.AssetId"));
        return Task.FromResult<List<ResolvedMetadataRow>>((conn.Query<ResolvedMetadataRow>(new CommandDefinition(
            $"""
            -- readiness: metadata for works the caller named by id, in the collection editor
            WITH RECURSIVE work_tree(RootWorkId, WorkId) AS (
                SELECT w.id, w.id
                FROM works w
                WHERE w.id IN @WorkIds
                UNION ALL
                SELECT work_tree.RootWorkId, child.id
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.WorkId
            ),
            representative_assets AS MATERIALIZED (
                SELECT work_tree.RootWorkId AS WorkId, MIN(ma.id) AS AssetId
                FROM work_tree
                INNER JOIN work_owned_assets woa ON woa.work_id = work_tree.WorkId
                INNER JOIN media_assets ma ON ma.id = woa.asset_id
                GROUP BY work_tree.RootWorkId
            ),
            {resolvedRelatedBookYearCte}
            SELECT w.id AS WorkId,
                   {CollectionCatalogReadRepository.FormatIdentity} AS FormatIdentity,
                   w.media_type AS MediaType,
                   ra.AssetId,
                   (SELECT ea.id
                    FROM entity_assets ea
                    WHERE ea.entity_id = w.id
                      AND ea.entity_type = 'Work'
                      AND ea.asset_type IN ('CoverArt', 'SeasonPoster')
                      AND COALESCE(
                          NULLIF(ea.local_image_path_s, ''),
                          NULLIF(ea.local_image_path_m, ''),
                          NULLIF(ea.local_image_path, '')) IS NOT NULL
                    ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, ea.created_at DESC
                    LIMIT 1) AS CoverAssetId,
                   CAST(COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ra.AssetId AND key = 'title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gp.id, p.id, w.id) AND key = 'title' LIMIT 1),
                       'Unknown') AS TEXT) AS Title,
                   CAST(COALESCE(
                       (SELECT value
                        FROM canonical_value_arrays
                        WHERE entity_id = ra.AssetId
                          AND key IN ('album_artist', 'artist', 'author', 'director')
                        ORDER BY CASE key WHEN 'album_artist' THEN 1 WHEN 'artist' THEN 2 WHEN 'author' THEN 3 ELSE 4 END, ordinal
                        LIMIT 1),
                       (SELECT value
                        FROM canonical_value_arrays
                        WHERE entity_id = COALESCE(gp.id, p.id, w.id)
                          AND key IN ('album_artist', 'artist', 'author', 'director')
                        ORDER BY CASE key WHEN 'album_artist' THEN 1 WHEN 'artist' THEN 2 WHEN 'author' THEN 3 ELSE 4 END, ordinal
                        LIMIT 1)) AS TEXT) AS Creator,
                   CAST({resolvedDisplayYearSql} AS TEXT) AS Year,
                   CAST(COALESCE(
                       (SELECT NULLIF(value, '')
                        FROM canonical_values
                        WHERE entity_id = w.id AND key IN ('cover_url', 'cover')
                        ORDER BY CASE key WHEN 'cover_url' THEN 1 ELSE 2 END
                        LIMIT 1),
                       (SELECT NULLIF(value, '')
                        FROM canonical_values
                        WHERE entity_id = w.id AND key IN ('poster_url', 'poster')
                        ORDER BY CASE key WHEN 'poster_url' THEN 1 ELSE 2 END
                        LIMIT 1),
                       NULL
                   ) AS TEXT) AS CoverUrl
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            LEFT JOIN representative_assets ra ON ra.WorkId = w.id
            WHERE w.id IN @WorkIds
              AND {VaultSql.NotVaultEntity("w.id")}
            """,
            new { WorkIds = workIds.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct))).ToList());
    }

    /// <summary>How many of the named Works there are of each media type (outside Vault libraries).</summary>
    public Task<List<MediaTypeCountRow>> ReadMediaTypeCountsAsync(IReadOnlyList<Guid> workIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<List<MediaTypeCountRow>>((conn.Query<MediaTypeCountRow>(new CommandDefinition(
            $"""
            -- readiness: metadata for works the caller named by id, in the collection editor
            WITH requested(WorkHex) AS (
                SELECT UPPER(CAST(value AS TEXT))
                FROM json_each(@WorkIdsJson)
            )
            SELECT w.media_type AS MediaType,
                   COUNT(*) AS ItemCount
            FROM works w
            INNER JOIN requested ON hex(w.id) = requested.WorkHex
            WHERE {VaultSql.NotVaultEntity("w.id")}
            GROUP BY w.media_type
            ORDER BY w.media_type COLLATE NOCASE;
            """,
            new
            {
                WorkIdsJson = System.Text.Json.JsonSerializer.Serialize(
                    workIds.Select(workId => workId.ToString("N"))),
            },
            cancellationToken: ct))).ToList());
    }

    /// <summary>One page of the Works the caller may see that match the search text and media types.</summary>
    public Task<List<CollectionMediaLookupRow>> LookupAsync(
        string? searchLike,
        string[] requestedMediaTypes,
        IReadOnlySet<Guid> allowedWorkIds,
        int take,
        int skip,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var visibleWorkPredicate = WorkReadinessSql.ReadyWorkPredicate("w");
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        // The borrowed audiobook year is worked out once, for the rows of the requested page only.
        var lookupRelatedBookYearCte = MediaDateSql.RelatedBookOriginalYearCte(
            "lookup_related_book_year",
            """
            SELECT page_candidate.SourceWorkId AS work_id, page_candidate.AssetId AS asset_id
            FROM lookup_page page_candidate
            WHERE LOWER(COALESCE(page_candidate.SourceMediaType, '')) LIKE '%audio%'
            """,
            "lby_");
        var lookupDisplayYearSql = MediaDateSql.DisplayOriginalYear(
            "page.SourceWorkId",
            "page.RootWorkId",
            "page.AssetId",
            "page.SourceMediaType",
            MediaDateSql.RelatedBookYearLookup("lookup_related_book_year", "page.SourceWorkId", "page.AssetId"));
        return Task.FromResult<List<CollectionMediaLookupRow>>((conn.Query<CollectionMediaLookupRow>(new CommandDefinition(
            $"""
            WITH RECURSIVE allowed_works AS MATERIALIZED (
                SELECT unhex(value) AS work_id FROM json_each(@allowedWorkIds)
            ),
            work_descendants(root_id, work_id, depth) AS (
                SELECT id, id, 0
                FROM works
                WHERE id IN (SELECT work_id FROM allowed_works)
                UNION ALL
                SELECT work_descendants.root_id, child.id, work_descendants.depth + 1
                FROM works child
                INNER JOIN work_descendants ON child.parent_work_id = work_descendants.work_id
            ),
            representative_assets AS (
                SELECT work_descendants.root_id AS WorkId,
                       MIN(ma.id) AS AssetId
                FROM work_descendants
                INNER JOIN work_owned_assets woa ON woa.work_id = work_descendants.work_id
                INNER JOIN media_assets ma ON ma.id = woa.asset_id
                WHERE {visibleAssetPredicate}
                GROUP BY work_descendants.root_id
            ),
            lookup_page AS MATERIALIZED (
            SELECT CASE
                       WHEN w.work_kind = 'child' THEN COALESCE(gp.id, p.id, w.id)
                       WHEN w.work_kind = 'parent' AND p.id IS NOT NULL THEN COALESCE(gp.id, p.id, w.id)
                       ELSE w.id
                   END AS WorkId,
                   w.id AS SourceWorkId,
                   COALESCE(gp.id, p.id, w.id) AS RootWorkId,
                   w.media_type AS SourceMediaType,
                   COALESCE(gp.collection_id, p.collection_id, w.collection_id) AS CollectionId,
                   w.media_type AS MediaType,
                   CASE
                       WHEN COALESCE(gp.id, p.id, w.id) != w.id THEN 'parent'
                       ELSE w.work_kind
                   END AS WorkKind,
                   w.ordinal AS Ordinal,
                   ra.AssetId,
                   COALESCE(NULLIF(show_root.value, ''), NULLIF(title_root.value, ''), NULLIF(episode_title.value, ''), NULLIF(title_work.value, ''), NULLIF(title_asset.value, ''), 'Untitled') AS Title,
                   COALESCE(NULLIF(author_work.value, ''), NULLIF(artist_root.value, ''), NULLIF(artist_work.value, ''), NULLIF(author_asset.value, ''), NULLIF(artist_asset.value, '')) AS Creator,
                   CAST(NULLIF(cover_root.value, '') AS TEXT) AS RootArtworkUrl,
                   COALESCE(NULLIF(cover_root.value, ''), NULLIF(cover_work.value, ''), NULLIF(cover_asset.value, '')) AS ArtworkUrl,
                   COALESCE(NULLIF(show_root.value, ''), NULLIF(show_work.value, ''), NULLIF(title_root.value, '')) AS ShowName,
                   COALESCE(NULLIF(season_work.value, ''), NULLIF(season_asset.value, '')) AS SeasonNumber,
                   COALESCE(NULLIF(album_root.value, ''), NULLIF(album_work.value, ''), NULLIF(album_asset.value, '')) AS Album,
                   COALESCE(NULLIF(artist_root.value, ''), NULLIF(artist_work.value, ''), NULLIF(artist_asset.value, '')) AS Artist
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            LEFT JOIN representative_assets ra ON ra.WorkId = w.id
            LEFT JOIN canonical_values title_work ON title_work.entity_id = w.id AND title_work.key = 'title'
            LEFT JOIN canonical_values title_root ON title_root.entity_id = COALESCE(gp.id, p.id, w.id) AND title_root.key = 'title'
            LEFT JOIN canonical_values episode_title ON episode_title.entity_id = w.id AND episode_title.key = 'episode_title'
            LEFT JOIN canonical_value_arrays author_work ON author_work.entity_id = w.id AND author_work.key = 'author' AND author_work.ordinal = 0
            LEFT JOIN canonical_value_arrays artist_work ON artist_work.entity_id = w.id AND artist_work.key = 'artist' AND artist_work.ordinal = 0
            LEFT JOIN canonical_value_arrays artist_root ON artist_root.entity_id = COALESCE(gp.id, p.id, w.id) AND artist_root.key = 'album_artist' AND artist_root.ordinal = 0
            LEFT JOIN canonical_values cover_work ON cover_work.entity_id = w.id AND cover_work.key IN ('cover_url', 'cover', 'poster_url', 'poster', 'episode_still_url', 'episode_still', 'still_url', 'still')
            LEFT JOIN canonical_values cover_root ON cover_root.entity_id = COALESCE(gp.id, p.id, w.id) AND cover_root.key IN ('cover_url', 'cover', 'poster_url', 'poster')
            LEFT JOIN canonical_values show_work ON show_work.entity_id = w.id AND show_work.key = 'show_name'
            LEFT JOIN canonical_values show_root ON show_root.entity_id = COALESCE(gp.id, p.id, w.id) AND show_root.key IN ('show_name', 'title')
            LEFT JOIN canonical_values season_work ON season_work.entity_id = w.id AND season_work.key = 'season_number'
            LEFT JOIN canonical_values album_work ON album_work.entity_id = w.id AND album_work.key = 'album'
            LEFT JOIN canonical_values album_root ON album_root.entity_id = COALESCE(gp.id, p.id, w.id) AND album_root.key = 'album'
            LEFT JOIN canonical_values title_asset ON title_asset.entity_id = ra.AssetId AND title_asset.key = 'title'
            LEFT JOIN canonical_value_arrays author_asset ON author_asset.entity_id = ra.AssetId AND author_asset.key = 'author' AND author_asset.ordinal = 0
            LEFT JOIN canonical_value_arrays artist_asset ON artist_asset.entity_id = ra.AssetId AND artist_asset.key = 'artist' AND artist_asset.ordinal = 0
            LEFT JOIN canonical_values cover_asset ON cover_asset.entity_id = ra.AssetId AND cover_asset.key IN ('cover_url', 'cover', 'poster_url', 'poster', 'episode_still_url', 'episode_still', 'still_url', 'still')
            LEFT JOIN canonical_values season_asset ON season_asset.entity_id = ra.AssetId AND season_asset.key = 'season_number'
            LEFT JOIN canonical_values album_asset ON album_asset.entity_id = ra.AssetId AND album_asset.key = 'album'
            WHERE w.work_kind != 'catalog'
              AND ra.AssetId IS NOT NULL
              AND {visibleWorkPredicate}
              AND w.id IN (SELECT work_id FROM allowed_works)
              AND {VaultSql.NotVaultEntity("w.id")}
              AND (@mediaTypeCount = 0 OR w.media_type IN @mediaTypes)
              AND (
                    @searchLike IS NULL
                 OR title_work.value LIKE @searchLike
                 OR title_asset.value LIKE @searchLike
                 OR episode_title.value LIKE @searchLike
                 OR author_work.value LIKE @searchLike
                 OR artist_work.value LIKE @searchLike
                 OR artist_root.value LIKE @searchLike
                 OR album_root.value LIKE @searchLike
                 OR album_work.value LIKE @searchLike
                 OR show_root.value LIKE @searchLike
                 OR show_work.value LIKE @searchLike
              )
            ORDER BY Title COLLATE NOCASE, w.id
            LIMIT @limit OFFSET @offset
            ),
            {lookupRelatedBookYearCte}
            SELECT page.WorkId,
                   page.CollectionId,
                   page.MediaType,
                   page.WorkKind,
                   page.Ordinal,
                   page.AssetId,
                   page.Title,
                   page.Creator,
                   {lookupDisplayYearSql} AS Year,
                   page.RootArtworkUrl,
                   page.ArtworkUrl,
                   page.ShowName,
                   page.SeasonNumber,
                   page.Album,
                   page.Artist
            FROM lookup_page page
            ORDER BY page.Title COLLATE NOCASE, page.SourceWorkId;
            """,
            new
            {
                searchLike,
                mediaTypes = requestedMediaTypes,
                mediaTypeCount = requestedMediaTypes.Length,
                allowedWorkIds = GuidSql.ToJsonHexArray(allowedWorkIds),
                limit = take,
                offset = skip,
            },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The Works behind a collection's items, with the title, creator and artwork each shows.</summary>
    public Task<List<ResolvedCollectionItemRow>> ResolveItemsAsync(
        Guid collectionId,
        IReadOnlyList<CollectionItem> items,
        IReadOnlySet<Guid>? allowedWorkIds,
        bool songsAreMembers,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var visibleWorkPredicate = WorkReadinessSql.ReadyWorkPredicate("w");
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        return Task.FromResult<List<ResolvedCollectionItemRow>>((conn.Query<ResolvedCollectionItemRow>(new CommandDefinition(
            $"""
            WITH requested(ItemId, SourceWorkHex, SortOrder) AS (
                SELECT CAST(value ->> 'id' AS TEXT),
                       UPPER(CAST(value ->> 'work_id_hex' AS TEXT)),
                       CAST(value ->> 'sort_order' AS INTEGER)
                FROM json_each(@ItemsJson)
            ),
            display_work AS (
                SELECT requested.ItemId,
                       requested.SortOrder,
                       CASE
                           WHEN @SongsAreMembers = 1 AND w.media_type = 'Music' AND w.work_kind <> 'parent' THEN w.id
                           WHEN w.work_kind = 'child' THEN COALESCE(gp.id, p.id, w.id)
                           WHEN w.work_kind = 'parent' AND p.id IS NOT NULL THEN COALESCE(gp.id, p.id, w.id)
                           ELSE w.id
                       END AS WorkId
                FROM requested
                INNER JOIN works w ON hex(w.id) = requested.SourceWorkHex
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
            ),
            work_tree(RootWorkId, WorkId) AS (
                SELECT display_work.WorkId,
                       display_work.WorkId
                FROM display_work
                UNION ALL
                SELECT work_tree.RootWorkId,
                       child.id
                FROM works child
                INNER JOIN work_tree ON child.parent_work_id = work_tree.WorkId
            ),
            representative_assets AS (
                SELECT work_tree.RootWorkId AS WorkId,
                       MIN(ma.id) AS AssetId
                FROM work_tree
                INNER JOIN work_owned_assets woa ON woa.work_id = work_tree.WorkId
                INNER JOIN media_assets ma ON ma.id = woa.asset_id
                WHERE {visibleAssetPredicate}
                  {CollectionAssetAllowList.Clause("work_tree.WorkId", allowedWorkIds)}
                GROUP BY work_tree.RootWorkId
            )
            SELECT CAST(display_work.ItemId AS TEXT) AS ItemId,
                   display_work.WorkId,
                   CAST(COALESCE(NULLIF(title_work.value, ''), NULLIF(show_name.value, ''), NULLIF(series_item.item_label, ''), 'Untitled') AS TEXT) AS Title,
                   CAST(COALESCE(NULLIF(author_work.value, ''), NULLIF(artist_work.value, '')) AS TEXT) AS Creator,
                   w.media_type AS MediaType,
                   w.work_kind AS WorkKind,
                   CAST(NULLIF(cover_work.value, '') AS TEXT) AS CoverUrl,
                   (SELECT ea.id
                    FROM entity_assets ea
                    WHERE ea.entity_id = display_work.WorkId
                      AND ea.entity_type = 'Work'
                      AND ea.asset_type IN ('CoverArt', 'SeasonPoster')
                      AND COALESCE(
                          NULLIF(ea.local_image_path_s, ''),
                          NULLIF(ea.local_image_path_m, ''),
                          NULLIF(ea.local_image_path, '')) IS NOT NULL
                    ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, ea.created_at DESC
                    LIMIT 1) AS CoverAssetId,
                   ra.AssetId,
                   CAST(display_work.SortOrder AS INTEGER) AS SortOrder
            FROM display_work
            INNER JOIN works w ON w.id = display_work.WorkId
            LEFT JOIN representative_assets ra ON ra.WorkId = w.id
            LEFT JOIN canonical_values title_work ON title_work.entity_id = w.id AND title_work.key = 'title'
            LEFT JOIN canonical_values show_name ON show_name.entity_id = w.id AND show_name.key = 'show_name'
            LEFT JOIN canonical_value_arrays author_work ON author_work.entity_id = w.id AND author_work.key = 'author' AND author_work.ordinal = 0
            LEFT JOIN canonical_value_arrays artist_work ON artist_work.entity_id = w.id AND artist_work.key IN ('artist', 'album_artist') AND artist_work.ordinal = 0
            LEFT JOIN canonical_values cover_work ON cover_work.entity_id = w.id AND cover_work.key IN ('cover_url', 'cover', 'poster_url', 'poster')
            LEFT JOIN series_manifest_items series_item ON series_item.linked_work_id = w.id AND series_item.collection_id = @CollectionId
            WHERE ({visibleWorkPredicate} OR ra.AssetId IS NOT NULL)
              AND {VaultSql.NotVaultEntity("w.id")}
            ORDER BY display_work.SortOrder, Title COLLATE NOCASE, w.id
            """,
            new
            {
                CollectionId = collectionId,
                SongsAreMembers = songsAreMembers ? 1 : 0,
                AllowedHex = CollectionAssetAllowList.ToJson(allowedWorkIds),
                ItemsJson = System.Text.Json.JsonSerializer.Serialize(items.Select(item => new
                {
                    id = item.Id.ToString("D"),
                    work_id_hex = item.WorkId.ToString("N"),
                    sort_order = item.SortOrder,
                })),
            },
            cancellationToken: ct))).ToList());
    }
}
