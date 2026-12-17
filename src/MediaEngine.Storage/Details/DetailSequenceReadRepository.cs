using System.Data;
using System.Globalization;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Storage.Details;

public sealed class SequenceRow
{
    public Guid? EpisodeStillAssetId { get; init; }
    public int? EpisodeStillWidthPx { get; init; }
    public int? EpisodeStillHeightPx { get; init; }
    public Guid WorkId { get; init; }
    public Guid? AssetId { get; init; }
    public string Title { get; init; } = "Untitled";
    public string? Description { get; init; }
    public string? MediaType { get; init; }
    public string? PositionLabel { get; init; }
    public double? PositionSort { get; init; }
    /// <summary>The Work's stored position in the Series the page shows (<c>series_placement</c> pair), when it has one.</summary>
    public string? SeriesPlacementPosition { get; init; }
    public string? SeasonLabel { get; init; }
    public string? SectionKey { get; init; }
    public string? SectionTitle { get; init; }
    public int? SectionOrdinal { get; init; }
    public string? SectionParentTitle { get; init; }
    public string? EpisodeLabel { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? ArtworkState { get; init; }
    public string? Duration { get; init; }
    public string? PublicationDate { get; init; }
}

public sealed class SeriesManifestItemRow
{
    public Guid Id { get; set; }
    public Guid CollectionId { get; set; }
    public string SeriesQid { get; set; } = string.Empty;
    public string ItemQid { get; set; } = string.Empty;
    public string? ItemLabel { get; set; }
    public string? ItemDescription { get; set; }
    public string? MediaType { get; set; }
    public string? MediaKind { get; set; }
    public string InstanceOfQidsJson { get; set; } = "[]";
    public string? RawOrdinal { get; set; }
    public double? ParsedOrdinal { get; set; }
    public string? OrdinalScopeQid { get; set; }
    public double? SortOrder { get; set; }
    public string? PublicationDate { get; set; }
    public string? Duration { get; set; }
    public string? PreviousQid { get; set; }
    public string? NextQid { get; set; }
    public string? ParentCollectionQid { get; set; }
    public string? ParentCollectionLabel { get; set; }
    public int IsCollection { get; set; }
    public int IsExpandedFromCollection { get; set; }
    public string MembershipScope { get; set; } = SeriesMembershipScopeNames.MainSequence;
    public string SourcePropertiesJson { get; set; } = "[]";
    public string RelationshipsJson { get; set; } = "[]";
    public string OrderSource { get; set; } = "Unknown";
    public string OwnershipState { get; set; } = "Missing";
    public Guid? LinkedWorkId { get; set; }
    public string LastHydratedAt { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    public string CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    public string UpdatedAt { get; set; } = DateTimeOffset.UtcNow.ToString("O");

    public SeriesManifestItemRecord ToEntity() => new()
    {
        Id = Id,
        CollectionId = CollectionId,
        SeriesQid = SeriesQid,
        ItemQid = ItemQid,
        ItemLabel = ItemLabel,
        ItemDescription = ItemDescription,
        MediaType = MediaType,
        MediaKind = MediaKind,
        InstanceOfQidsJson = InstanceOfQidsJson,
        RawOrdinal = RawOrdinal,
        ParsedOrdinal = ParsedOrdinal,
        OrdinalScopeQid = OrdinalScopeQid,
        SortOrder = SortOrder,
        PublicationDate = PublicationDate,
        Duration = Duration,
        PreviousQid = PreviousQid,
        NextQid = NextQid,
        ParentCollectionQid = ParentCollectionQid,
        ParentCollectionLabel = ParentCollectionLabel,
        IsCollection = IsCollection == 1,
        IsExpandedFromCollection = IsExpandedFromCollection == 1,
        MembershipScope = MembershipScope,
        SourcePropertiesJson = SourcePropertiesJson,
        RelationshipsJson = RelationshipsJson,
        OrderSource = OrderSource,
        OwnershipState = OwnershipState,
        LinkedWorkId = LinkedWorkId,
        LastHydratedAt = DateTimeOffset.Parse(LastHydratedAt, CultureInfo.InvariantCulture),
        CreatedAt = DateTimeOffset.Parse(CreatedAt, CultureInfo.InvariantCulture),
        UpdatedAt = DateTimeOffset.Parse(UpdatedAt, CultureInfo.InvariantCulture),
    };
}

public sealed class SequenceContainerMetadataDbRow
{
    public object? Description { get; init; }
    public object? WikipediaUrl { get; init; }
}

/// <summary>Read blueprints for the detail pages.</summary>
public static class DetailSequenceReadRepository
{
    /// <summary>Every Work of the Series a page shows, with its position, picture and length.</summary>
    public static Task<IEnumerable<SequenceRow>> QuerySequenceRowsAsync(
        IDbConnection conn,
        Guid workId,
        string series,
        string mediaFilter,
        string? placementSeriesQid,
        int useEpisodeArtwork,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<SequenceRow>>(conn.Query<SequenceRow>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            WITH current_lineage AS (
                SELECT COALESCE(current_grandparent.id, current_parent.id, current_work.id) AS RootWorkId,
                       current_work.collection_id AS CollectionId
                FROM works current_work
                LEFT JOIN works current_parent ON current_parent.id = current_work.parent_work_id
                LEFT JOIN works current_grandparent ON current_grandparent.id = current_parent.parent_work_id
                WHERE current_work.id = @workId
            )
            SELECT w.id AS WorkId,
                   ma.id AS AssetId,
                   CAST(COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'issue_title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'issue_title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'episode_title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'episode_title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'title' LIMIT 1),
                       'Untitled') AS TEXT) AS Title,
                   CAST(COALESCE(
                       (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('episode_description', 'episode_overview') LIMIT 1),
                       (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = ma.id AND key IN ('episode_description', 'episode_overview') LIMIT 1),
                       (SELECT NULLIF(CAST(claim_value AS TEXT), '') FROM metadata_claims WHERE entity_id = w.id AND claim_key IN ('episode_description', 'episode_overview') ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT NULLIF(CAST(claim_value AS TEXT), '') FROM metadata_claims WHERE entity_id = ma.id AND claim_key IN ('episode_description', 'episode_overview') ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = w.id AND key IN ('description', 'overview') LIMIT 1),
                       (SELECT NULLIF(CAST(value AS TEXT), '') FROM canonical_values WHERE entity_id = ma.id AND key IN ('description', 'overview') LIMIT 1)) AS TEXT) AS Description,
                   CAST(w.media_type AS TEXT) AS MediaType,
                   CAST(COALESCE(
                       (SELECT claim_value FROM metadata_claims WHERE entity_id = ma.id AND claim_key = 'series_position' AND provider_id = @wikidataProviderId ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT claim_value FROM metadata_claims WHERE entity_id = w.id AND claim_key = 'series_position' AND provider_id = @wikidataProviderId ORDER BY confidence DESC, claimed_at DESC, rowid LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('series_position', 'issue_number') LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('series_position', 'ordinal') LIMIT 1),
                       CASE WHEN w.ordinal_sort IS NOT NULL AND ABS(w.ordinal_sort - ROUND(w.ordinal_sort)) > 0.0001 THEN CAST(w.ordinal_sort AS TEXT) END,
                       CASE WHEN w.ordinal IS NOT NULL THEN CAST(w.ordinal AS TEXT) END) AS TEXT) AS PositionLabel,
                   w.ordinal_sort AS PositionSort,
                   CASE WHEN parent.work_kind = 'parent' AND parent.parent_work_id IS NOT NULL THEN lower(hex(parent.id)) END AS SectionKey,
                   CASE WHEN parent.work_kind = 'parent' AND parent.parent_work_id IS NOT NULL THEN parent.ordinal END AS SectionOrdinal,
                   CASE WHEN parent.work_kind = 'parent' AND parent.parent_work_id IS NOT NULL THEN CAST((SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = parent.id AND cv.key = 'title' LIMIT 1) AS TEXT) END AS SectionTitle,
                   CASE WHEN parent.work_kind = 'parent' AND parent.parent_work_id IS NOT NULL AND grandparent.work_kind = 'parent' AND grandparent.parent_work_id IS NOT NULL THEN CAST((SELECT NULLIF(CAST(cv.value AS TEXT), '') FROM canonical_values cv WHERE cv.entity_id = grandparent.id AND cv.key = 'title' LIMIT 1) AS TEXT) END AS SectionParentTitle,
                   CAST(COALESCE(
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = ma.id AND cva.key = 'series_placement' AND cva.value_qid = @placementSeriesQid COLLATE NOCASE ORDER BY cva.ordinal LIMIT 1),
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva WHERE cva.entity_id = w.id AND cva.key = 'series_placement' AND cva.value_qid = @placementSeriesQid COLLATE NOCASE ORDER BY cva.ordinal LIMIT 1)) AS TEXT) AS SeriesPlacementPosition,
                   CAST(COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'season_number' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'season_number' LIMIT 1)) AS TEXT) AS SeasonLabel,
                   CAST(COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'episode_number' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'episode_number' LIMIT 1)) AS TEXT) AS EpisodeLabel,
                    episodeStill.id AS EpisodeStillAssetId,
                    episodeStill.width_px AS EpisodeStillWidthPx,
                    episodeStill.height_px AS EpisodeStillHeightPx,
                    CAST(CASE WHEN @useEpisodeArtwork = 1 THEN COALESCE(
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('episode_still_url', 'episode_still', 'still_url', 'still') LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('episode_still_url', 'episode_still', 'still_url', 'still') LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('background_url', 'background') LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('background_url', 'background') LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1))
                    ELSE COALESCE(
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1)) END AS TEXT) AS ArtworkUrl,
                    CAST(CASE WHEN @useEpisodeArtwork = 1 THEN COALESCE(
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('background_state', 'hero_state') LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('background_state', 'hero_state') LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'cover_state' LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'cover_state' LIMIT 1))
                    ELSE COALESCE(
                        (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'cover_state' LIMIT 1),
                        (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'cover_state' LIMIT 1)) END AS TEXT) AS ArtworkState,
                   CAST(COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('runtime', 'duration') ORDER BY CASE key WHEN 'runtime' THEN 0 ELSE 1 END LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('runtime', 'duration') ORDER BY CASE key WHEN 'runtime' THEN 0 ELSE 1 END LIMIT 1)) AS TEXT) AS Duration
                  ,CAST(COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('publication_date', 'release_date', 'year') LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('publication_date', 'release_date', 'year') LIMIT 1)) AS TEXT) AS PublicationDate
            FROM works w
            LEFT JOIN works parent ON parent.id = w.parent_work_id
            LEFT JOIN works grandparent ON grandparent.id = parent.parent_work_id
            LEFT JOIN editions e ON e.work_id = w.id
            LEFT JOIN media_assets ma ON ma.edition_id = e.id
            LEFT JOIN entity_assets episodeStill ON episodeStill.id = (
                SELECT id FROM entity_assets
                WHERE @useEpisodeArtwork = 1 AND asset_type = 'EpisodeStill'
                  AND entity_id IN (w.id, e.id, ma.id)
                  AND (local_image_path_s IS NOT NULL OR local_image_path IS NOT NULL)
                ORDER BY is_preferred DESC, is_user_override DESC, updated_at DESC LIMIT 1)
            CROSS JOIN current_lineage current
            WHERE NOT EXISTS (SELECT 1 FROM works child WHERE child.parent_work_id = w.id)
              AND (
                    COALESCE(grandparent.id, parent.id, w.id) = current.RootWorkId
                 OR (current.CollectionId IS NOT NULL AND w.collection_id = current.CollectionId)
                 OR COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'series' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'series' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = COALESCE(grandparent.id, parent.id, w.id) AND key = 'series' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = COALESCE(grandparent.id, parent.id, w.id) AND key = 'title' LIMIT 1)
                    ) = @series
              )
              AND (
                    @mediaFilter = 'Other'
                 OR (@mediaFilter = 'Read' AND w.media_type IN ('Books', 'Book', 'Ebook', 'Comics', 'Comic'))
                 OR (@mediaFilter = 'Listen' AND w.media_type IN ('Audiobooks', 'Audiobook', 'Audio'))
                 OR (@mediaFilter = 'Watch' AND w.media_type IN ('Movies', 'Movie', 'TV', 'Television', 'Videos'))
                 OR (@mediaFilter = 'Music' AND w.media_type IN ('Music', 'MusicAlbum'))
              )
            GROUP BY w.id
            """,
            new
            {
                workId,
                series,
                mediaFilter,
                wikidataProviderId = WellKnownProviders.Wikidata.ToString(),
                placementSeriesQid,
                useEpisodeArtwork,
            },
            cancellationToken: ct)));
    }

    /// <summary>The description and Wikipedia address of a Series, found by local id or QID.</summary>
    public static Task<SequenceContainerMetadataDbRow?> FindSequenceContainerMetadataAsync(IDbConnection conn, Guid? localId, string? containerQid, string? sourceQid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<SequenceContainerMetadataDbRow?>(conn.QueryFirstOrDefault<SequenceContainerMetadataDbRow>(new CommandDefinition(
            """
            SELECT CAST(COALESCE(
                       NULLIF(TRIM(c.description), ''),
                       (SELECT NULLIF(TRIM(CAST(cv.value AS TEXT)), '')
                        FROM canonical_values cv
                        WHERE cv.entity_id = c.id
                          AND cv.key IN ('wikipedia_extract', 'description', 'overview')
                        ORDER BY CASE cv.key WHEN 'wikipedia_extract' THEN 0 WHEN 'description' THEN 1 ELSE 2 END
                        LIMIT 1),
                       (SELECT NULLIF(TRIM(ql.description), '')
                        FROM qid_labels ql
                        WHERE ql.qid = c.wikidata_qid
                        LIMIT 1)) AS TEXT) AS Description,
                   CAST((SELECT NULLIF(TRIM(CAST(cv.value AS TEXT)), '')
                    FROM canonical_values cv
                    WHERE cv.entity_id = c.id
                      AND cv.key = 'wikipedia_url'
                    LIMIT 1) AS TEXT) AS WikipediaUrl
            FROM collections c
            WHERE (@localId IS NOT NULL AND c.id = @localId)
               OR (@containerQid IS NOT NULL AND c.wikidata_qid = @containerQid)
               OR (@sourceQid IS NOT NULL AND c.wikidata_qid = @sourceQid)
            ORDER BY CASE WHEN @localId IS NOT NULL AND c.id = @localId THEN 0 ELSE 1 END
            LIMIT 1
            """,
            new { localId, containerQid, sourceQid },
            cancellationToken: ct)));
    }

    /// <summary>The main-sequence size stored on a collection, or null.</summary>
    public static Task<int?> FindCollectionExpectedTotalAsync(IDbConnection conn, Guid collectionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<int?>(conn.ExecuteScalar<int?>(new CommandDefinition(
                """
                SELECT CAST(value AS INTEGER)
                FROM canonical_values
                WHERE entity_id = @collectionId
                  AND key = @key
                  AND CAST(value AS INTEGER) > 0
                  AND EXISTS (
                      SELECT 1
                      FROM canonical_values scope
                      WHERE scope.entity_id = @collectionId
                        AND scope.key = @scopeKey
                        AND scope.value = @mainSequenceScope)
                LIMIT 1;
                """,
                new
                {
                    collectionId,
                    key = MetadataFieldConstants.SequenceTotal,
                    scopeKey = MetadataFieldConstants.SequenceTotalScope,
                    mainSequenceScope = SequenceCountScope.MainSequence.ToString(),
                },
                cancellationToken: ct)));
    }

    /// <summary>The size a complete Series manifest says the Series has, or null.</summary>
    public static Task<int?> FindHydratedExpectedTotalAsync(IDbConnection conn, string? normalized, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<int?>(conn.ExecuteScalar<int?>(new CommandDefinition(
            """
            SELECT CAST(COALESCE(
                json_extract(api_metadata_json, '$.expectedTotal'),
                json_extract(api_metadata_json, '$.expected_total')) AS INTEGER)
            FROM series_manifest_hydrations
            WHERE series_qid = @seriesQid
              AND json_extract(api_metadata_json, '$.completeness') = 'Complete'
              AND COALESCE(
                    CAST(json_extract(api_metadata_json, '$.expectedTotal') AS INTEGER),
                    CAST(json_extract(api_metadata_json, '$.expected_total') AS INTEGER),
                    0) > 0
            ORDER BY last_hydrated_at DESC
            LIMIT 1;
            """,
            new { seriesQid = normalized },
            cancellationToken: ct)));
    }

    /// <summary>The manifest Series a Work is linked into, best ordered first.</summary>
    public static Task<IEnumerable<dynamic>> QueryLinkedManifestContainersAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<dynamic>>(conn.Query<dynamic>(new CommandDefinition(
            """
            SELECT smi.series_qid AS ContainerId,
                   smi.collection_id AS CollectionId,
                   CAST(COALESCE(NULLIF(h.series_label, ''), NULLIF(c.display_name, ''), NULLIF(smi.parent_collection_label, ''), smi.series_qid) AS TEXT) AS ContainerTitle,
                   COALESCE(
                       MAX(COALESCE(
                           CAST(json_extract(h.api_metadata_json, '$.expectedTotal') AS INTEGER),
                           CAST(json_extract(h.api_metadata_json, '$.expected_total') AS INTEGER))),
                       COUNT(*)) AS ItemCount,
                   MIN(CASE WHEN smi.parsed_ordinal IS NOT NULL OR NULLIF(smi.raw_ordinal, '') IS NOT NULL THEN 0 ELSE 1 END) AS HasOrderingRank
            FROM series_manifest_items smi
            LEFT JOIN series_manifest_hydrations h ON h.collection_id = smi.collection_id AND h.series_qid = smi.series_qid
            LEFT JOIN collections c ON c.id = smi.collection_id
            WHERE smi.linked_work_id = @workId
              AND NULLIF(smi.series_qid, '') IS NOT NULL
              AND smi.membership_scope IN ('MainSequence', 'Supplementary', 'CollectedContent', 'BroaderContext', 'Unpositioned')
              AND NOT EXISTS (
                  SELECT 1
                  FROM series_manifest_items listing
                  WHERE listing.is_collection = 1
                    AND (smi.membership_scope <> 'MainSequence' OR smi.parsed_ordinal IS NULL)
                    AND listing.item_qid = smi.series_qid
                    AND listing.series_qid <> smi.series_qid
                    AND LOWER(COALESCE(listing.media_type, '')) = LOWER(COALESCE(c.media_type, smi.media_type, ''))
              )
              AND COALESCE(CAST(json_extract(h.api_metadata_json, '$.containerKind') AS TEXT), 'OrderedSeries') NOT IN ('Franchise', 'Universe', 'WikimediaList', 'PublisherOrProductionList')
            GROUP BY smi.series_qid
            ORDER BY HasOrderingRank, ItemCount DESC, ContainerTitle;
            """,
            new { workId },
            cancellationToken: ct)));
    }

    /// <summary>The Series (collection) a Work belongs to locally: its title, id and QID.</summary>
    public static Task<dynamic?> FindLocalSequenceContainerAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<dynamic?>(conn.QueryFirstOrDefault<dynamic>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            WITH current_lineage AS (
                SELECT COALESCE(current_grandparent.id, current_parent.id, current_work.id) AS RootWorkId,
                       current_work.parent_work_id AS ParentWorkId,
                       current_work.collection_id AS CollectionId
                FROM works current_work
                LEFT JOIN works current_parent ON current_parent.id = current_work.parent_work_id
                LEFT JOIN works current_grandparent ON current_grandparent.id = current_parent.parent_work_id
                WHERE current_work.id = @workId
            )
            SELECT CAST(COALESCE(
                (SELECT display_name FROM collections c WHERE c.id = current.CollectionId LIMIT 1),
                (SELECT value FROM canonical_values WHERE entity_id = current.RootWorkId AND key = 'series' LIMIT 1),
                -- A root's own title only names a container when the work actually has a
                -- parent (episode -> show, track -> album). A standalone work is not a
                -- one-item series of itself.
                (SELECT value FROM canonical_values WHERE entity_id = current.RootWorkId AND key = 'title'
                    AND current.ParentWorkId IS NOT NULL LIMIT 1)
            ) AS TEXT) AS SeriesTitle,
            current.CollectionId AS CollectionId,
            CAST((SELECT wikidata_qid FROM collections c WHERE c.id = current.CollectionId LIMIT 1) AS TEXT) AS SeriesQid,
            CAST((SELECT rule_hash FROM collections c WHERE c.id = current.CollectionId LIMIT 1) AS TEXT) AS ProviderKey
            FROM current_lineage current;
            """,
            new { workId },
            cancellationToken: ct)));
    }

    /// <summary>The manifest position of each member of a Series, in manifest order.</summary>
    public static Task<IEnumerable<dynamic>> QueryManifestPositionRowsAsync(
        IDbConnection conn,
        string? normalizedContainerId,
        string? mediaType,
        string[] mediaTypes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<dynamic>>(conn.Query<dynamic>(new CommandDefinition(
            $"""
            SELECT linked_work_id AS LinkedWorkId,
                   item_label AS ItemLabel,
                   raw_ordinal AS RawOrdinal,
                   parsed_ordinal AS ParsedOrdinal,
                   ordinal_scope_qid AS OrdinalScopeQid,
                   sort_order AS SortOrder,
                   {SeriesManifestRepository.EffectiveScopeSql} AS MembershipScope
            FROM series_manifest_items
            WHERE series_qid = @seriesQid
              AND (@mediaType IS NULL OR LOWER(media_type) IN @mediaTypes)
            ORDER BY COALESCE(sort_order, 999999), COALESCE(item_label, item_qid), item_qid;
            """,
            new { seriesQid = normalizedContainerId, mediaType, mediaTypes },
            cancellationToken: ct)));
    }

    /// <summary>The Series manifest rows of one Series (by its QID), in manifest order.</summary>
    public static Task<IEnumerable<SeriesManifestItemRow>> QueryManifestItemsBySeriesAsync(IDbConnection conn, string containerId, string? mediaType, string[] mediaTypes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<SeriesManifestItemRow>>(conn.Query<SeriesManifestItemRow>(new CommandDefinition(
            $"""
            SELECT id AS Id,
                   collection_id AS CollectionId,
                   series_qid AS SeriesQid,
                   item_qid AS ItemQid,
                   item_label AS ItemLabel,
                   item_description AS ItemDescription,
                   media_type AS MediaType,
                   media_kind AS MediaKind,
                   instance_of_qids_json AS InstanceOfQidsJson,
                   raw_ordinal AS RawOrdinal,
                   parsed_ordinal AS ParsedOrdinal,
                   ordinal_scope_qid AS OrdinalScopeQid,
                   sort_order AS SortOrder,
                   publication_date AS PublicationDate,
                   duration AS Duration,
                   previous_qid AS PreviousQid,
                   next_qid AS NextQid,
                   parent_collection_qid AS ParentCollectionQid,
                   parent_collection_label AS ParentCollectionLabel,
                   is_collection AS IsCollection,
                   is_expanded_from_collection AS IsExpandedFromCollection,
                   {SeriesManifestRepository.EffectiveScopeSql} AS MembershipScope,
                   source_properties_json AS SourcePropertiesJson,
                   relationships_json AS RelationshipsJson,
                   order_source AS OrderSource,
                   ownership_state AS OwnershipState,
                   linked_work_id AS LinkedWorkId,
                   last_hydrated_at AS LastHydratedAt,
                   created_at AS CreatedAt,
                   updated_at AS UpdatedAt
            FROM series_manifest_items
            WHERE series_qid = @containerId
              AND (@mediaType IS NULL OR LOWER(media_type) IN @mediaTypes)
            ORDER BY COALESCE(sort_order, 999999), COALESCE(item_label, item_qid), item_qid;
            """,
            new { containerId, mediaType, mediaTypes },
            cancellationToken: ct)));
    }

    /// <summary>The Series manifest rows listed under a parent collection (by its QID), in manifest order.</summary>
    public static Task<IEnumerable<SeriesManifestItemRow>> QueryManifestItemsByParentAsync(IDbConnection conn, string containerId, string? mediaType, string[] mediaTypes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<SeriesManifestItemRow>>(conn.Query<SeriesManifestItemRow>(new CommandDefinition(
            $"""
            SELECT id AS Id,
                   collection_id AS CollectionId,
                   series_qid AS SeriesQid,
                   item_qid AS ItemQid,
                   item_label AS ItemLabel,
                   item_description AS ItemDescription,
                   media_type AS MediaType,
                   media_kind AS MediaKind,
                   instance_of_qids_json AS InstanceOfQidsJson,
                   raw_ordinal AS RawOrdinal,
                   parsed_ordinal AS ParsedOrdinal,
                   ordinal_scope_qid AS OrdinalScopeQid,
                   sort_order AS SortOrder,
                   publication_date AS PublicationDate,
                   duration AS Duration,
                   previous_qid AS PreviousQid,
                   next_qid AS NextQid,
                   parent_collection_qid AS ParentCollectionQid,
                   parent_collection_label AS ParentCollectionLabel,
                   is_collection AS IsCollection,
                   is_expanded_from_collection AS IsExpandedFromCollection,
                   {SeriesManifestRepository.EffectiveScopeSql} AS MembershipScope,
                   source_properties_json AS SourcePropertiesJson,
                   relationships_json AS RelationshipsJson,
                   order_source AS OrderSource,
                   ownership_state AS OwnershipState,
                   linked_work_id AS LinkedWorkId,
                   last_hydrated_at AS LastHydratedAt,
                   created_at AS CreatedAt,
                   updated_at AS UpdatedAt
            FROM series_manifest_items
            WHERE parent_collection_qid = @containerId
              AND (@mediaType IS NULL OR LOWER(media_type) IN @mediaTypes)
            ORDER BY COALESCE(sort_order, 999999), COALESCE(item_label, item_qid), item_qid;
            """,
            new { containerId, mediaType, mediaTypes },
            cancellationToken: ct)));
    }

    /// <summary>The older Series member list of a Series (by its QID), in position order.</summary>
    public static Task<IEnumerable<dynamic>> QueryLegacySeriesMembersAsync(IDbConnection conn, string seriesQid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<dynamic>>(conn.Query<dynamic>(new CommandDefinition(
            """
            SELECT work_qid AS WorkQid,
                   work_label AS WorkLabel,
                   position AS Position
            FROM series_members
            WHERE series_qid = @seriesQid
            ORDER BY CAST(position AS REAL), work_label;
            """,
            new { seriesQid },
            cancellationToken: ct)));
    }
}
