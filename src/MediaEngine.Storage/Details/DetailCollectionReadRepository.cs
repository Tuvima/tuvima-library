using System.Data;
using Dapper;

namespace MediaEngine.Storage.Details;

public sealed class SeasonWorkArtworkRow
{
    public Guid WorkId { get; init; }
    public int? Ordinal { get; init; }
    public string? SeasonNumber { get; init; }
}

public sealed class ChosenPictureRow
{
    public string Role { get; init; } = string.Empty;
    public Guid AssetId { get; init; }
}

/// <summary>Read blueprints for the detail pages.</summary>
public static class DetailCollectionReadRepository
{
    /// <summary>The Works a collection page lists, with their numbers, titles, pictures and the owner's progress.</summary>
    public static IEnumerable<dynamic> QueryCollectionWorkRows(
        IDbConnection conn,
        Guid collectionId,
        Guid? rootWorkId,
        Guid defaultOwnerUserId,
        IReadOnlyList<Guid>? resolvedWorkIds,
        IReadOnlyList<Guid>? authorizedAssetIds,
        CancellationToken ct)
    {
        // Which works the page lists. Written once: the main query filters on it, and so does the list of audiobooks
        // whose borrowed year is worked out (the year never depends on the other audiobooks, so a longer list is safe).
        // Each membership path can use its own index. Filtering after the outer joins visited every work.
        const string members = """
            -- readiness: candidate ids only, for an individual detail page with separately authorized files
            page_members(id) AS MATERIALIZED (
                SELECT id FROM works WHERE collection_id = @collectionId
                UNION SELECT work_id FROM collection_items WHERE collection_id = @collectionId
                UNION SELECT unhex(value) FROM json_each(@resolvedWorkIds)
                UNION SELECT child.id FROM works parent JOIN works child ON child.parent_work_id = parent.id
                      WHERE parent.parent_work_id = @rootWorkId
                UNION SELECT child.id FROM works child WHERE child.parent_work_id = @rootWorkId
                    AND EXISTS (
                        SELECT 1 FROM canonical_values marker
                        WHERE (marker.entity_id = child.id OR marker.entity_id IN
                            (SELECT asset_id FROM work_owned_assets WHERE work_id = child.id))
                          AND marker.key IN ('episode_number', 'track_number')
                          AND NULLIF(CAST(marker.value AS TEXT), '') IS NOT NULL
                    )
            ),
            page_files AS MATERIALIZED (
                SELECT work_id, asset_id FROM work_owned_assets WHERE work_id IN (SELECT id FROM page_members)
            )
            """;
        // The borrowed audiobook year is worked out once for the page's audiobook works and all their usable files
        // (the file a row shows, the most recently played, is always one of them), not from the whole library's credit list.
        var relatedBookYearCte = MediaDateSql.RelatedBookOriginalYearCte(
            "related_book_year",
            $"""
            -- readiness: candidates for the borrowed year only; the read's own rows carry the Ready filter
            SELECT w.id AS work_id, candidate_asset.id AS asset_id
            FROM works w
            JOIN page_files candidate_woa ON candidate_woa.work_id = w.id
            JOIN media_assets candidate_asset ON candidate_asset.id = candidate_woa.asset_id
            WHERE LOWER(COALESCE(w.media_type, '')) LIKE '%audio%'
              AND candidate_asset.status = 'Normal'
              AND candidate_asset.is_orphaned = 0
              AND (@restrictAssets = 0 OR candidate_asset.id IN (SELECT unhex(value) FROM json_each(@authorizedAssetIds)))
              AND w.id IN (SELECT id FROM page_members)
            """,
            "rby_");
        var displayYearSql = MediaDateSql.DisplayOriginalYear(
            "w.id",
            "COALESCE(gp.id, p.id, w.id)",
            "ma.id",
            "w.media_type",
            MediaDateSql.RelatedBookYearLookup("related_book_year", "w.id", "ma.id"));
        ct.ThrowIfCancellationRequested();
        return conn.Query<dynamic>(new CommandDefinition(
            $"""
            -- readiness: detail page of one item opened by id
            WITH {members}, {relatedBookYearCte}
            SELECT w.id AS Id,
                   ma.id AS AssetId,
                   CAST(w.media_type AS TEXT) AS MediaType,
                   w.ordinal AS Ordinal,
                   CASE WHEN w.media_type IN ('Books','Audiobooks') THEN
                       (SELECT CASE WHEN COUNT(DISTINCT UPPER(TRIM(value))) = 1 THEN MAX(UPPER(TRIM(value))) END
                          FROM canonical_values WHERE entity_id IN (w.id, ma.id)
                           AND key = 'wikidata_qid' AND UPPER(TRIM(value)) GLOB 'Q[1-9]*'
                           AND SUBSTR(TRIM(value), 2) NOT GLOB '*[^0-9]*'
                           AND NOT EXISTS (SELECT 1 FROM canonical_values scope WHERE scope.entity_id IN (w.id, ma.id)
                               AND scope.key = 'wikidata_qid_scope' AND scope.value <> 'work'))
                   END AS FormatWorkKey,
                   CAST(COALESCE(w.ordinal_sort, w.ordinal) AS REAL) AS OrdinalSort,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'series_position' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'series_position' LIMIT 1)) AS TEXT) AS SeriesPosition,
                   CAST(COALESCE(
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = ma.id AND cva.key = 'series_placement' AND cva.value_qid = (SELECT c.wikidata_qid FROM collections c WHERE c.id = @collectionId) COLLATE NOCASE ORDER BY cva.ordinal LIMIT 1),
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = w.id AND cva.key = 'series_placement' AND cva.value_qid = (SELECT c.wikidata_qid FROM collections c WHERE c.id = @collectionId) COLLATE NOCASE ORDER BY cva.ordinal LIMIT 1)) AS TEXT) AS SeriesPlacementPosition,
                   CAST(w.display_overrides_json AS TEXT) AS WorkDisplayOverridesJson,
                   CASE WHEN p.work_kind = 'parent' AND p.parent_work_id IS NOT NULL THEN lower(hex(p.id)) END AS SectionKey,
                   CASE WHEN p.work_kind = 'parent' AND p.parent_work_id IS NOT NULL THEN p.ordinal END AS SectionOrdinal,
                   CASE WHEN p.work_kind = 'parent' AND p.parent_work_id IS NOT NULL THEN CAST((SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = p.id AND cv.key = 'title' LIMIT 1) AS TEXT) END AS SectionTitle,
                   CASE WHEN p.work_kind = 'parent' AND p.parent_work_id IS NOT NULL AND gp.work_kind = 'parent' AND gp.parent_work_id IS NOT NULL THEN CAST((SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = gp.id AND cv.key = 'title' LIMIT 1) AS TEXT) END AS SectionParentTitle,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'episode_title' AND ma.id IS NOT NULL AND (SELECT ed.work_id FROM editions ed WHERE ed.id = ma.edition_id) <> w.id LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'title' AND ma.id IS NOT NULL AND (SELECT ed.work_id FROM editions ed WHERE ed.id = ma.edition_id) <> w.id LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'issue_title' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'issue_title' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'episode_title' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'episode_title' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'title' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'title' LIMIT 1),
                       'Untitled') AS TEXT) AS Title,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'issue_description' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'issue_description' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'episode_description' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'episode_description' LIMIT 1),
                       (SELECT NULLIF(CAST(claim_value AS TEXT), '') FROM metadata_claims WHERE entity_id = w.id AND claim_key IN ('issue_description', 'issue_overview') AND NULLIF(CAST(claim_value AS TEXT), '') IS NOT NULL ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT NULLIF(CAST(claim_value AS TEXT), '') FROM metadata_claims WHERE entity_id = ma.id AND claim_key IN ('issue_description', 'issue_overview') AND NULLIF(CAST(claim_value AS TEXT), '') IS NOT NULL ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT NULLIF(CAST(claim_value AS TEXT), '') FROM metadata_claims WHERE entity_id = w.id AND claim_key IN ('episode_description', 'episode_overview') AND NULLIF(CAST(claim_value AS TEXT), '') IS NOT NULL ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT NULLIF(CAST(claim_value AS TEXT), '') FROM metadata_claims WHERE entity_id = ma.id AND claim_key IN ('episode_description', 'episode_overview') AND NULLIF(CAST(claim_value AS TEXT), '') IS NOT NULL ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'description' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'overview' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'description' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'overview' LIMIT 1)) AS TEXT) AS Description,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'season_number' AND ma.id IS NOT NULL AND (SELECT ed.work_id FROM editions ed WHERE ed.id = ma.edition_id) <> w.id LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'season_number' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'season_number' LIMIT 1),
                       '') AS TEXT) AS Season,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'episode_number' AND ma.id IS NOT NULL AND (SELECT ed.work_id FROM editions ed WHERE ed.id = ma.edition_id) <> w.id LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'episode_number' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'episode_number' LIMIT 1),
                       '') AS TEXT) AS Episode,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'track_number' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'track_number' LIMIT 1),
                       '') AS TEXT) AS TrackNumber,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'disc_number' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'disc_number' LIMIT 1),
                       '') AS TEXT) AS DiscNumber,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'runtime' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'duration' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'runtime' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'duration' LIMIT 1)) AS TEXT) AS Duration,
                   CAST({displayYearSql} AS TEXT) AS Year,
                   CAST(COALESCE(
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = ma.id AND cva.key IN ('artist', 'album_artist') ORDER BY cva.ordinal LIMIT 1),
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = w.id AND cva.key IN ('artist', 'album_artist') ORDER BY cva.ordinal LIMIT 1),
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = COALESCE(gp.id, p.id, w.id) AND cva.key IN ('artist', 'album_artist') ORDER BY cva.ordinal LIMIT 1)) AS TEXT) AS Artist,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('explicit', 'is_explicit') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('explicit', 'is_explicit') LIMIT 1)) AS TEXT) AS Explicit,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('quality', 'audio_quality') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('quality', 'audio_quality') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key IN ('quality', 'audio_quality') LIMIT 1)) AS TEXT) AS Quality,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('cover_url', 'cover') ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('poster_url', 'poster') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('cover_url', 'cover') ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('poster_url', 'poster') LIMIT 1),
                       (SELECT NULLIF(CAST(mc.claim_value AS TEXT), '') FROM metadata_claims mc WHERE mc.entity_id = w.id AND mc.claim_key IN ('cover_url', 'cover', 'poster_url', 'poster') ORDER BY mc.confidence DESC, mc.claimed_at DESC, mc.rowid LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key IN ('cover_url', 'cover') ORDER BY CASE cv.key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key IN ('poster_url', 'poster') LIMIT 1),
                       (SELECT NULLIF(CAST(mc.claim_value AS TEXT), '') FROM metadata_claims mc WHERE mc.entity_id = COALESCE(gp.id, p.id, w.id) AND mc.claim_key IN ('cover_url', 'cover', 'poster_url', 'poster') ORDER BY mc.confidence DESC, mc.claimed_at DESC, mc.rowid LIMIT 1)) AS TEXT) AS ArtworkUrl,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('episode_still_url', 'episode_still') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('episode_still_url', 'episode_still') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('background_url', 'background') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('background_url', 'background') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('hero_url', 'hero') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('hero_url', 'hero') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('banner_url', 'banner') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('banner_url', 'banner') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key IN ('background_url', 'background') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key IN ('hero_url', 'hero') LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key IN ('banner_url', 'banner') LIMIT 1)) AS TEXT) AS BackgroundUrl,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'cover_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'cover_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key = 'cover_state' LIMIT 1)) AS TEXT) AS CoverState,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'background_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'background_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'hero_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'hero_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'banner_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'banner_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key = 'background_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key = 'hero_state' LIMIT 1),
                       (SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = COALESCE(gp.id, p.id, w.id) AND cv.key = 'banner_state' LIMIT 1)) AS TEXT) AS BackgroundState,
                   MAX(us.progress_pct) AS ProgressPercent,
                   MAX(us.extended_properties) AS SavedPlaybackTiming,
                   MAX(us.last_accessed) AS LastAccessed,
                   CASE WHEN MAX(ma.id) IS NULL THEN 0 ELSE 1 END AS HasAsset,
                   CAST(COALESCE(w.ownership, 'Owned') AS TEXT) AS Ownership,
                   COALESCE(w.is_catalog_only, 0) AS IsCatalogOnly
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            LEFT JOIN collection_items ci ON ci.work_id = w.id AND ci.collection_id = @collectionId
            LEFT JOIN media_assets ma ON ma.id = (
                SELECT candidate.id FROM page_files woa
                JOIN media_assets candidate ON candidate.id=woa.asset_id
                LEFT JOIN user_states progress ON progress.asset_id=candidate.id AND progress.user_id=@defaultOwnerUserId
                WHERE woa.work_id=w.id
                  AND candidate.status='Normal'
                  AND candidate.is_orphaned=0
                  AND (@restrictAssets = 0 OR candidate.id IN (SELECT unhex(value) FROM json_each(@authorizedAssetIds)))
                ORDER BY progress.last_accessed DESC, candidate.id LIMIT 1
            )
            LEFT JOIN user_states us ON us.asset_id = ma.id
                                    AND us.user_id = @defaultOwnerUserId
            WHERE w.id IN (SELECT id FROM page_members)
            GROUP BY w.id
            ORDER BY COALESCE(ci.sort_order, 9999), CAST(NULLIF(Season, '') AS INTEGER), CAST(NULLIF(Episode, '') AS INTEGER), CAST(NULLIF(TrackNumber, '') AS INTEGER), COALESCE(w.ordinal_sort, w.ordinal, 9999), Title;
            """,
            new
            {
                collectionId = GuidSql.ToBlob(collectionId),
                rootWorkId = rootWorkId.HasValue ? GuidSql.ToBlob(rootWorkId.Value) : null,
                defaultOwnerUserId = GuidSql.ToBlob(defaultOwnerUserId),
                resolvedWorkIds = GuidSql.ToJsonHexArray(resolvedWorkIds ?? []),
                restrictAssets = authorizedAssetIds is null ? 0 : 1,
                authorizedAssetIds = GuidSql.ToJsonHexArray(authorizedAssetIds ?? []),
            },
            cancellationToken: ct));
    }

    /// <summary>The cover, background and logo chosen for a collection itself.</summary>
    public static Task<IEnumerable<ChosenPictureRow>> QueryChosenCollectionPicturesAsync(IDbConnection conn, Guid collectionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<ChosenPictureRow>>(conn.Query<ChosenPictureRow>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT role AS Role, artwork_asset_id AS AssetId
            FROM entity_artwork_links
            WHERE entity_id = @collectionId AND entity_type = 'Collection' AND is_preferred = 1
              AND role IN ('Primary', 'Background', 'Logo')
            ORDER BY COALESCE(updated_at, created_at) DESC;
            """,
            new { collectionId = GuidSql.ToBlob(collectionId) },
            cancellationToken: ct)));
    }

    /// <summary>The top Work of the first Work in a collection (optionally only when it has children), or null.</summary>
    public static Task<object?> FindCollectionRootWorkIdAsync(IDbConnection conn, Guid collectionId, bool requireRootWithChildren, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<object?>(conn.ExecuteScalar<object?>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT COALESCE(gp.id, p.id, w.id)
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.collection_id = @collectionId
              AND (
                    @requireRootWithChildren = 0
                 OR EXISTS (
                        SELECT 1
                        FROM works child
                        WHERE child.parent_work_id = COALESCE(gp.id, p.id, w.id)
                    )
              )
            ORDER BY COALESCE(w.ordinal_sort, w.ordinal, 9999), w.id
            LIMIT 1;
            """,
            new
            {
                collectionId = GuidSql.ToBlob(collectionId),
                requireRootWithChildren = requireRootWithChildren ? 1 : 0,
            },
            cancellationToken: ct)));
    }

    /// <summary>The Series (collection) a detail page opens: its name, type and the values that dress its page.</summary>
    public static Task<dynamic?> FindCollectionRowAsync(IDbConnection conn, Guid collectionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<dynamic?>(conn.QueryFirstOrDefault<dynamic>(new CommandDefinition(
            """
            SELECT c.id AS Id,
                   c.display_name AS DisplayName,
                   c.collection_type AS CollectionType,
                   c.wikidata_qid AS WikidataQid,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('description', 'overview') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS Description,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key = 'tagline' AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS Tagline,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('cover_url', 'cover', 'poster_url', 'poster') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 WHEN 'poster_url' THEN 2 ELSE 3 END LIMIT 1) AS CoverUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('background_url', 'background', 'hero_url', 'hero') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS BackgroundUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('banner_url', 'banner', 'hero_url', 'hero') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS BannerUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('logo_url', 'logo') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS LogoUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('network', 'studio', 'broadcaster') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS HeroBrandLabel,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = c.id AND key IN ('network_logo_url', 'network_logo', 'studio_logo_url', 'broadcaster_logo_url') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS HeroBrandImageUrl
            FROM collections c
            WHERE c.id = @collectionId
            LIMIT 1;
            """,
            new { collectionId = GuidSql.ToBlob(collectionId) },
            cancellationToken: ct)));
    }

    /// <summary>The stored display overrides of one collection (a JSON text), or null.</summary>
    public static Task<string?> FindCollectionDisplayOverridesAsync(IDbConnection conn, Guid collectionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(conn.ExecuteScalar<string?>(
                new CommandDefinition("SELECT display_overrides_json FROM collections WHERE id = @collectionId;",
                    new { collectionId }, cancellationToken: ct)));
    }

    /// <summary>The cover picture a person chose for a show or Series shelf, or null.</summary>
    public static Task<Guid?> FindShelfCoverAssetIdAsync(IDbConnection conn, Guid? rootWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<Guid?>(conn.QueryFirstOrDefault<Guid?>(new CommandDefinition(
                """
                SELECT id FROM entity_assets
                WHERE entity_id = @rootWorkId AND entity_type = 'Work' AND asset_type = 'CoverArt'
                  AND is_user_override = 1
                  AND COALESCE(NULLIF(local_image_path_m, ''), NULLIF(local_image_path, '')) IS NOT NULL
                ORDER BY is_preferred DESC, COALESCE(updated_at, created_at) DESC LIMIT 1;
                """, new { rootWorkId }, cancellationToken: ct)));
    }

    /// <summary>The Series manifests that hold the given Works, best overlap first (the selected container first).</summary>
    public static Task<IEnumerable<dynamic>> FindSequenceManifestContainersAsync(IDbConnection conn, byte[][] workIds, string? normalizedSelection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<dynamic>>(conn.Query<dynamic>(new CommandDefinition(
            """
            SELECT h.collection_id AS CollectionId,
                   h.series_qid AS SeriesQid,
                   COUNT(DISTINCT CASE
                       WHEN member.linked_work_id IN @workIds THEN hex(member.linked_work_id)
                       ELSE NULL
                   END) AS OwnedOverlap,
                   SUM(CASE WHEN member.ownership_state = 'Missing' THEN 1 ELSE 0 END) AS MissingCount
            FROM series_manifest_hydrations h
            JOIN series_manifest_items member ON member.collection_id = h.collection_id AND member.series_qid = h.series_qid
            WHERE EXISTS (
                SELECT 1
                FROM series_manifest_items linked
                WHERE linked.collection_id = h.collection_id
                  AND linked.series_qid = h.series_qid
                  AND linked.linked_work_id IN @workIds
            )
            GROUP BY h.collection_id, h.series_qid
            ORDER BY CASE
                         WHEN @selectedContainerId IS NOT NULL
                          AND (h.series_qid = @selectedContainerId
                               OR lower(hex(h.collection_id)) = replace(lower(@selectedContainerId), '-', ''))
                         THEN 0 ELSE 1
                     END,
                     OwnedOverlap DESC,
                     MissingCount DESC,
                     h.series_qid;
            """,
            new
            {
                workIds,
                selectedContainerId = normalizedSelection,
            },
            cancellationToken: ct)));
    }

    /// <summary>Keep each artist credit with the track that proves it until the viewer's access has been checked.</summary>
    public static Task<IEnumerable<(Guid RootId, Guid WorkId, Guid AssetId)>> FindOwnedMusicAlbumCreditsAsync(IDbConnection conn, Guid personId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var candidates = PersonCreditSql.CandidateAssetsCte("artist_files",
            "SELECT id, name, wikidata_qid FROM persons WHERE id = @personId", "ma_candidate_", artistOnly: true);
        var credits = PersonCreditSql.ScopedCreditsCte("artist_credits",
            "SELECT asset_id FROM artist_files", "ma_credit_", artistOnly: true);
        return Task.FromResult(conn.Query<(Guid, Guid, Guid)>(new CommandDefinition(
            $"""
            -- A Vault album is never offered under "more by this artist": this read has no viewer, so the Vault predicate keeps it out.
            WITH {candidates}, {credits}
            SELECT DISTINCT COALESCE(p.id, w.id), w.id, ma.id
            FROM artist_credits credit
            INNER JOIN media_assets ma ON ma.id = credit.media_asset_id
            INNER JOIN editions e ON e.id = ma.edition_id
            INNER JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            WHERE credit.person_id = @personId
              AND credit.credit_key = 'artist'
              AND LOWER(w.media_type) = 'music'
              AND ma.status = 'Normal' AND ma.is_orphaned = 0
              AND {WorkReadinessSql.ReadyWorkPredicate("w")}
              AND {VaultSql.NotVaultAsset("ma.id")};
            """,
            new { personId = GuidSql.ToBlob(personId) },
            cancellationToken: ct)));
    }

    /// <summary>The seasons of a show with their numbers, in order.</summary>
    public static IEnumerable<SeasonWorkArtworkRow> QueryTvSeasonArtworkRows(IDbConnection conn, Guid rootWorkId)
    {
        return conn.Query<SeasonWorkArtworkRow>(
            """
            -- readiness: detail page of one item opened by id
            SELECT season.id AS WorkId,
                   season.ordinal AS Ordinal,
                   (SELECT NULLIF(CAST(value AS TEXT), '')
                    FROM canonical_values
                    WHERE entity_id = season.id AND key = 'season_number'
                    LIMIT 1) AS SeasonNumber
            FROM works season
            WHERE season.parent_work_id = @rootWorkId
              AND season.work_kind = 'parent'
              AND COALESCE(season.is_catalog_only, 0) = 0
            ORDER BY COALESCE(season.ordinal_sort, season.ordinal, 2147483647), season.id;
            """,
            new { rootWorkId = GuidSql.ToBlob(rootWorkId) });
    }

    /// <summary>A TV show's root Work dressed as a collection row, or null when it is not a show.</summary>
    public static Task<dynamic?> FindTvShowRootRowAsync(IDbConnection conn, Guid rootWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<dynamic?>(conn.QueryFirstOrDefault<dynamic>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT w.id AS Id,
                   COALESCE(
                       (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key = 'show_name' LIMIT 1),
                       (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key = 'title' LIMIT 1),
                       'TV Show') AS DisplayName,
                   COALESCE(NULLIF(w.wikidata_qid, ''), (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key = 'wikidata_qid' LIMIT 1)) AS WikidataQid,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('description', 'overview') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS Description,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key = 'tagline' AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS Tagline,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('cover_url', 'cover', 'poster_url', 'poster') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 WHEN 'poster_url' THEN 2 ELSE 3 END LIMIT 1) AS CoverUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('background_url', 'background', 'hero_url', 'hero') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS BackgroundUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('banner_url', 'banner', 'hero_url', 'hero') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS BannerUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('logo_url', 'logo') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS LogoUrl,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('network', 'studio', 'broadcaster') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS HeroBrandLabel,
                   (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('network_logo_url', 'network_logo', 'studio_logo_url', 'broadcaster_logo_url') AND NULLIF(CAST(value AS TEXT), '') IS NOT NULL LIMIT 1) AS HeroBrandImageUrl
            FROM works w
            WHERE w.id = @rootWorkId
              AND (
                  LOWER(w.media_type) IN ('tv', 'television', 'tv show', 'tv shows', 'videos')
                  OR EXISTS (
                      SELECT 1
                      FROM works child
                      WHERE child.parent_work_id = w.id
                        AND LOWER(child.media_type) IN ('tv', 'television', 'tv show', 'tv shows', 'videos')
                      LIMIT 1
                  )
                  OR EXISTS (
                      SELECT 1
                      FROM works season
                      INNER JOIN works episode ON episode.parent_work_id = season.id
                      WHERE season.parent_work_id = w.id
                        AND LOWER(episode.media_type) IN ('tv', 'television', 'tv show', 'tv shows', 'videos')
                      LIMIT 1
                  )
              )
            LIMIT 1;
            """,
            new { rootWorkId = GuidSql.ToBlob(rootWorkId) },
            cancellationToken: ct)));
    }
}
