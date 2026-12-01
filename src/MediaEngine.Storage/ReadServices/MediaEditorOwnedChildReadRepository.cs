using System.Data;
using Dapper;

namespace MediaEngine.Storage.ReadServices;

/// <summary>
/// The search filter and paging for one owned-children read (one shape for the count and the rows).
/// </summary>
public sealed record OwnedChildQuery(
    Guid ParentWorkId,
    Guid RootWorkId,
    string Query,
    int? Season,
    int? Disc,
    int? Volume,
    string? MatchStatus,
    string? FileStatus,
    int ApplySegmentFilter,
    IReadOnlyList<string> AllowedSegments,
    int DirectOnly,
    IReadOnlyList<string> IdentityKeys,
    int Limit,
    int Offset);

/// <summary>
/// The query text behind the owned children of an editor target: a physical, owned asset always
/// represents a file currently in the local library. Callers pass the connection (and transaction) of
/// their own unit of work.
/// </summary>
public static class MediaEditorOwnedChildReadRepository
{
    public static List<OwnedChildRow> QueryRowsForAssets(
        IDbConnection connection, IDbTransaction? transaction, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<OwnedChildRow>(new CommandDefinition("""
            SELECT ma.id AS AssetId, e.id AS EditionId, w.id AS WorkId,
                   w.parent_work_id AS ParentWorkId,
                   COALESCE(grandparent.id, parent.id, w.id) AS RootWorkId,
                   ma.library_id AS LibraryId, w.media_type AS MediaType,
                   w.work_kind AS WorkKind, w.ordinal AS WorkOrdinal,
                   w.ordinal_sort AS WorkOrdinalSort,
                   w.wikidata_qid AS WorkWikidataQid,
                   e.wikidata_qid AS EditionWikidataQid
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works parent ON parent.id = w.parent_work_id
            LEFT JOIN works grandparent ON grandparent.id = parent.parent_work_id
            WHERE ma.id IN @assetIds AND ma.status = 'Normal'
              AND ma.is_orphaned = 0 AND w.ownership = 'Owned';
            """, new { assetIds = assetIds.Select(GuidSql.ToBlob).ToArray() },
            transaction, cancellationToken: ct)).ToList();
    }

    public static Task<List<TRow>> QueryAccessSegmentsAsync<TRow>(
        IDbConnection connection, Guid parentWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<List<TRow>>((connection.Query<TRow>(new CommandDefinition("""
            WITH RECURSIVE work_tree(id) AS (
                SELECT @parentWorkId
                UNION ALL
                SELECT child.id FROM works child JOIN work_tree ON child.parent_work_id = work_tree.id
            )
            SELECT ma.library_id AS LibraryId, w.media_type AS MediaType,
                   MIN(ma.id) AS RepresentativeAssetId
            FROM work_tree tree
            JOIN works w ON w.id = tree.id
            JOIN editions e ON e.work_id = w.id
            JOIN media_assets ma ON ma.edition_id = e.id
            WHERE w.ownership = 'Owned' AND ma.status = 'Normal' AND ma.is_orphaned = 0
              AND ma.library_id IS NOT NULL
            GROUP BY ma.library_id, w.media_type;
            """, new { parentWorkId }, cancellationToken: ct))).ToList());
    }

    public static Guid? ResolveRootWorkId(IDbConnection connection, IDbTransaction? transaction, Guid resolvedParentWorkId) =>
        connection.QueryFirstOrDefault<Guid?>("""
            SELECT COALESCE(grandparent.id, parent.id, work.id)
            FROM works work
            LEFT JOIN works parent ON parent.id = work.parent_work_id
            LEFT JOIN works grandparent ON grandparent.id = parent.parent_work_id
            WHERE work.id = @resolvedParentWorkId;
            """, new { resolvedParentWorkId }, transaction);

    public static Guid? ResolveParentWorkId(IDbConnection connection, Guid parentEntityId, IDbTransaction? transaction = null) =>
        connection.QueryFirstOrDefault<Guid?>("""
            SELECT id FROM works WHERE id = @parentEntityId
            UNION ALL
            SELECT e.work_id
            FROM media_assets ma
            INNER JOIN editions e ON e.id = ma.edition_id
            WHERE ma.id = @parentEntityId
            UNION ALL
            SELECT COALESCE(grandparent.id, parent.id, member.id)
            FROM collections c
            INNER JOIN works member ON member.collection_id = c.id
            LEFT JOIN works parent ON parent.id = member.parent_work_id
            LEFT JOIN works grandparent ON grandparent.id = parent.parent_work_id
            WHERE c.id = @parentEntityId
            ORDER BY 1
            LIMIT 1;
            """, new { parentEntityId }, transaction);

    public static int CountOwnedChildren(IDbConnection connection, IDbTransaction? transaction, OwnedChildQuery query) =>
        connection.QuerySingle<int>(BuildCountSql(), Parameters(query), transaction);

    public static List<OwnedChildRow> QueryOwnedChildRows(
        IDbConnection connection, IDbTransaction? transaction, OwnedChildQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<OwnedChildRow>(new CommandDefinition(BuildRowsSql(), Parameters(query), transaction, cancellationToken: ct)).ToList();
    }

    // The statement's parameter names are lower-case; Dapper matches them to property names exactly.
    private static object Parameters(OwnedChildQuery query) => new
    {
        parentWorkId = query.ParentWorkId,
        rootWorkId = query.RootWorkId,
        query = query.Query,
        season = query.Season,
        disc = query.Disc,
        volume = query.Volume,
        matchStatus = query.MatchStatus,
        fileStatus = query.FileStatus,
        applySegmentFilter = query.ApplySegmentFilter,
        allowedSegments = query.AllowedSegments,
        directOnly = query.DirectOnly,
        identityKeys = query.IdentityKeys,
        limit = query.Limit,
        offset = query.Offset,
    };

    public static List<IdentityPiece> QueryIdentityPieces(
        IDbConnection connection, IDbTransaction? transaction, IReadOnlyCollection<Guid> entityIds,
        IReadOnlyList<string> identityKeys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<IdentityPiece>(new CommandDefinition("""
            SELECT entity_id AS EntityId, 'canonical' AS Kind,
                   key AS IdentityKey, value AS IdentityValue
            FROM canonical_values
            WHERE entity_id IN @idBlobs AND key IN @identityKeys
            UNION ALL
            SELECT entity_id AS EntityId, 'bridge' AS Kind,
                   id_type AS IdentityKey, id_value AS IdentityValue
            FROM bridge_ids
            WHERE entity_id IN @idBlobs;
            """, new { idBlobs = entityIds.Select(GuidSql.ToBlob).ToArray(), identityKeys },
            transaction, cancellationToken: ct)).ToList();
    }

    private static string BuildCountSql() => $"""
        WITH RECURSIVE work_tree(id, parent_work_id, depth) AS (
            SELECT w.id, w.parent_work_id, 0 FROM works w WHERE w.id = @parentWorkId
            UNION ALL
            SELECT child.id, child.parent_work_id, work_tree.depth + 1
            FROM works child INNER JOIN work_tree ON child.parent_work_id = work_tree.id
        ),
        candidates AS ({CandidateSql})
        SELECT COUNT(*) FROM candidates;
        """;

    private static string BuildRowsSql() => $"""
        WITH RECURSIVE work_tree(id, parent_work_id, depth) AS (
            SELECT w.id, w.parent_work_id, 0 FROM works w WHERE w.id = @parentWorkId
            UNION ALL
            SELECT child.id, child.parent_work_id, work_tree.depth + 1
            FROM works child INNER JOIN work_tree ON child.parent_work_id = work_tree.id
        ),
        candidates AS ({CandidateSql})
        SELECT AssetId, EditionId, EditionLabel, EditionAssetCount, WorkEditionCount,
               HasEditionMetadata, HasEditionArtwork, EditionReleaseId, MediaType,
               WorkId, ParentWorkId, RootWorkId, LibraryId, WorkKind,
               WorkOrdinal, WorkOrdinalSort, WorkWikidataQid, EditionWikidataQid,
               MatchedTitle, MatchedNumber,
               SourceFilePath, MatchState, FileState,
               SeasonNumber, DiscNumber, VolumeNumber, FileSizeBytes
        FROM candidates
        ORDER BY
            CASE WHEN SeasonNumber IS NULL THEN 1 ELSE 0 END, SeasonNumber,
            CASE WHEN VolumeNumber IS NULL THEN 1 ELSE 0 END, VolumeNumber,
            CASE WHEN DiscNumber IS NULL THEN 1 ELSE 0 END, DiscNumber,
            CASE WHEN WorkOrdinal IS NULL THEN 1 ELSE 0 END, WorkOrdinal,
            lower(MatchedTitle), AssetId
        LIMIT @limit OFFSET @offset;
        """;

    // Values use local canonical rows only. The path is returned for a selected
    // local asset and is searched as a whole, but never promoted into title text.
    // "Matched" is the editor's one rule: a key of EditorMatchRule.IdentityKeys on the file or its Work (@identityKeys), the list the Match tab
    // and the family navigation read use too.
    private const string CandidateSql = """
        SELECT ma.id AS AssetId,
               e.id AS EditionId,
               COALESCE(NULLIF(e.format_label, ''),
                   (SELECT NULLIF(cv.value, '') FROM canonical_values cv
                    WHERE cv.entity_id = e.id AND cv.key IN ('edition_title', 'edition_label', 'release_title')
                    LIMIT 1)) AS EditionLabel,
               (SELECT COUNT(*) FROM media_assets edition_asset
                WHERE edition_asset.edition_id = e.id AND edition_asset.status = 'Normal'
                  AND edition_asset.is_orphaned = 0) AS EditionAssetCount,
               (SELECT COUNT(*) FROM editions work_edition
                WHERE work_edition.work_id = w.id AND EXISTS (
                    SELECT 1 FROM media_assets owned_asset WHERE owned_asset.edition_id = work_edition.id
                      AND owned_asset.status = 'Normal' AND owned_asset.is_orphaned = 0)) AS WorkEditionCount,
               CASE WHEN e.wikidata_qid IS NOT NULL
                    OR EXISTS (SELECT 1 FROM canonical_values edition_value
                               WHERE edition_value.entity_id = e.id AND edition_value.key IN
                               ('isbn', 'asin', 'publisher', 'edition_release_date', 'edition_release_year',
                                'edition_title', 'edition_label', 'musicbrainz_release_id', 'narrator'))
                    THEN 1 ELSE 0 END AS HasEditionMetadata,
               CASE WHEN EXISTS (SELECT 1 FROM entity_artwork_links edition_art
                                 WHERE edition_art.entity_id = e.id AND edition_art.entity_type = 'Edition')
                    THEN 1 ELSE 0 END AS HasEditionArtwork,
               (SELECT cv.value FROM canonical_values cv
                WHERE cv.entity_id = e.id AND cv.key = 'musicbrainz_release_id'
                LIMIT 1) AS EditionReleaseId,
               w.media_type AS MediaType,
               w.id AS WorkId,
               w.parent_work_id AS ParentWorkId,
               @rootWorkId AS RootWorkId,
               ma.library_id AS LibraryId,
               w.work_kind AS WorkKind,
               w.ordinal AS WorkOrdinal,
               w.ordinal_sort AS WorkOrdinalSort,
               w.wikidata_qid AS WorkWikidataQid,
               e.wikidata_qid AS EditionWikidataQid,
               COALESCE(
                   NULLIF((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('episode_title', 'title') ORDER BY CASE cv.key WHEN 'episode_title' THEN 0 ELSE 1 END LIMIT 1), ''),
                   NULLIF((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('episode_title', 'title') ORDER BY CASE cv.key WHEN 'episode_title' THEN 0 ELSE 1 END LIMIT 1), ''),
                   '') AS MatchedTitle,
               COALESCE(
                   NULLIF((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key IN ('episode_number', 'track_number', 'issue_number', 'part_number') LIMIT 1), ''),
                   NULLIF((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key IN ('episode_number', 'track_number', 'issue_number', 'part_number') LIMIT 1), ''),
                   CAST(w.ordinal AS TEXT)) AS MatchedNumber,
               ma.file_path_root AS SourceFilePath,
               CASE WHEN w.media_type = 'Videos'
                   -- A video has no provider record to match: it counts as matched once it belongs to a series (universal editor v3.1).
                   THEN CASE WHEN EXISTS (SELECT 1 FROM works series WHERE series.id = w.parent_work_id AND series.work_kind = 'parent')
                             THEN 'matched' ELSE 'unmatched' END
                   WHEN EXISTS (
                   SELECT 1 FROM canonical_values identity_value
                   WHERE identity_value.entity_id IN (ma.id, w.id)
                     AND identity_value.key IN @identityKeys
                     AND NULLIF(identity_value.value, '') IS NOT NULL)
                   THEN 'matched' ELSE 'unmatched' END AS MatchState,
               COALESCE(NULLIF(ma.writeback_status, ''), 'unknown') AS FileState,
               CAST(COALESCE(
                   (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id IN (ma.id, w.id) AND cv.key = 'season_number' LIMIT 1),
                   (SELECT parent_ordinal.ordinal FROM works parent_ordinal WHERE parent_ordinal.id = w.parent_work_id)) AS INTEGER) AS SeasonNumber,
               CAST((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id IN (ma.id, w.id) AND cv.key = 'disc_number' LIMIT 1) AS INTEGER) AS DiscNumber,
               CAST((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id IN (ma.id, w.id) AND cv.key = 'volume_number' LIMIT 1) AS INTEGER) AS VolumeNumber,
               w.ordinal AS WorkOrdinal,
               (SELECT fhc.size_bytes FROM file_hash_cache fhc WHERE fhc.sha256 = ma.content_hash LIMIT 1) AS FileSizeBytes
        FROM work_tree tree
        INNER JOIN works w ON w.id = tree.id
        INNER JOIN editions e ON e.work_id = w.id
        INNER JOIN media_assets ma ON ma.edition_id = e.id
        WHERE w.ownership = 'Owned'
          AND ma.status = 'Normal'
          AND ma.is_orphaned = 0
          AND (@applySegmentFilter = 0 OR (ma.library_id || '|' || w.media_type) IN @allowedSegments)
          AND (@directOnly = 0 OR w.parent_work_id = @parentWorkId)
          AND (tree.depth > 0 OR NOT EXISTS (
              SELECT 1 FROM works descendant
              INNER JOIN editions descendant_edition ON descendant_edition.work_id = descendant.id
              INNER JOIN media_assets descendant_asset ON descendant_asset.edition_id = descendant_edition.id
              WHERE descendant.parent_work_id = w.id
                AND descendant.ownership = 'Owned'
                AND descendant_asset.status = 'Normal'
                AND descendant_asset.is_orphaned = 0))
          AND (@query = '' OR ma.file_path_root LIKE '%' || @query || '%'
              OR EXISTS (SELECT 1 FROM canonical_values cv
                         WHERE cv.entity_id = ma.id
                           AND cv.key IN ('episode_title', 'title', 'episode_number', 'track_number', 'issue_number', 'part_number')
                           AND cv.value LIKE '%' || @query || '%')
              OR EXISTS (SELECT 1 FROM canonical_values cv
                         WHERE cv.entity_id = w.id
                           AND cv.key IN ('episode_title', 'title', 'episode_number', 'track_number', 'issue_number', 'part_number')
                           AND cv.value LIKE '%' || @query || '%')
              OR CAST(w.ordinal AS TEXT) LIKE '%' || @query || '%')
          AND (@season IS NULL OR CAST(COALESCE((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id IN (ma.id, w.id) AND cv.key = 'season_number' LIMIT 1), (SELECT ordinal FROM works WHERE id = w.parent_work_id)) AS INTEGER) = @season)
          AND (@disc IS NULL OR CAST((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id IN (ma.id, w.id) AND cv.key = 'disc_number' LIMIT 1) AS INTEGER) = @disc)
          AND (@volume IS NULL OR CAST((SELECT cv.value FROM canonical_values cv WHERE cv.entity_id IN (ma.id, w.id) AND cv.key = 'volume_number' LIMIT 1) AS INTEGER) = @volume)
          AND (@matchStatus IS NULL OR @matchStatus = CASE WHEN w.media_type = 'Videos'
              THEN CASE WHEN EXISTS (SELECT 1 FROM works series WHERE series.id = w.parent_work_id AND series.work_kind = 'parent') THEN 'matched' ELSE 'unmatched' END
              WHEN EXISTS (
              SELECT 1 FROM canonical_values identity_value WHERE identity_value.entity_id IN (ma.id, w.id)
              AND identity_value.key IN @identityKeys
              AND NULLIF(identity_value.value, '') IS NOT NULL) THEN 'matched' ELSE 'unmatched' END)
          AND (@fileStatus IS NULL OR lower(COALESCE(NULLIF(ma.writeback_status, ''), 'unknown')) = lower(@fileStatus))
        """;
}

public sealed class OwnedChildRow
{
    public Guid AssetId { get; init; }
    public Guid EditionId { get; init; }
    public string? EditionLabel { get; init; }
    public int EditionAssetCount { get; init; }
    public int WorkEditionCount { get; init; }
    public bool HasEditionMetadata { get; init; }
    public bool HasEditionArtwork { get; init; }
    public string? EditionReleaseId { get; init; }
    public string MediaType { get; init; } = string.Empty;
    public Guid WorkId { get; init; }
    public Guid? ParentWorkId { get; init; }
    public Guid RootWorkId { get; init; }
    public string? LibraryId { get; init; }
    public string WorkKind { get; init; } = string.Empty;
    public int? WorkOrdinal { get; init; }
    public double? WorkOrdinalSort { get; init; }
    public string? WorkWikidataQid { get; init; }
    public string? EditionWikidataQid { get; init; }
    public string? MatchedTitle { get; init; }
    public string? MatchedNumber { get; init; }
    public string SourceFilePath { get; init; } = string.Empty;
    public string MatchState { get; init; } = "unmatched";
    public string FileState { get; init; } = "unknown";
    public int? SeasonNumber { get; init; }
    public int? DiscNumber { get; init; }
    public int? VolumeNumber { get; init; }
    public long? FileSizeBytes { get; init; }
}

public sealed class IdentityPiece
{
    public Guid EntityId { get; init; }
    public string Kind { get; init; } = string.Empty;
    public string IdentityKey { get; init; } = string.Empty;
    public string IdentityValue { get; init; } = string.Empty;
}
