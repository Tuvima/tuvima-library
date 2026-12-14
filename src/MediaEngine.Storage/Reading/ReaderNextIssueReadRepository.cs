using System.Data;
using Dapper;

namespace MediaEngine.Storage.Reading;

/// <summary>One owned issue of a Series with what the Series order reads.</summary>
public sealed class ReaderNextIssueMember
{
    public Guid WorkId { get; init; }
    public string Title { get; init; } = string.Empty;
    public double? WorkOrdinalSort { get; init; }
    public double? ManifestOrdinal { get; init; }
    public string? OrdinalScopeQid { get; init; }
    public string? SeriesQid { get; init; }
    public string? MembershipScope { get; init; }
    public string? PublicationDate { get; init; }
    public string? PlacementPosition { get; init; }
}

/// <summary>
/// Read blueprint for "the next issue": which Work a file belongs to and the owned issues of its Series. Every method takes the
/// caller's connection; the Series order, who may read an issue and which file opens are decided by <c>ReaderNextIssueService</c>, never here.
/// </summary>
public static class ReaderNextIssueReadRepository
{
    /// <summary>The Work that owns this file and the Series it sits in, or null when the file belongs to no Work.</summary>
    public static (Guid WorkId, Guid? CollectionId)? QueryOwningWork(IDbConnection connection, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<(Guid WorkId, Guid? CollectionId)?>(
            new CommandDefinition(
                """
                SELECT w.id AS WorkId, w.collection_id AS CollectionId
                FROM work_owned_assets woa
                JOIN works w ON w.id = woa.work_id
                WHERE woa.asset_id = @assetId
                LIMIT 1
                """,
                new { assetId },
                cancellationToken: ct));
    }

    /// <summary>
    /// Every owned issue of the Series with what the Series order reads: the manifest's number for this Series, the issue's own
    /// stored (Series, position) pair, then its decimal position.
    /// </summary>
    public static List<ReaderNextIssueMember> QueryOwnedMembers(IDbConnection connection, Guid collectionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ReaderNextIssueMember>(
            new CommandDefinition(
                """
                SELECT w.id AS WorkId,
                       COALESCE(NULLIF(CAST(title_cv.value AS TEXT), ''), '') AS Title,
                       CAST(COALESCE(w.ordinal_sort, w.ordinal) AS REAL) AS WorkOrdinalSort,
                       item.parsed_ordinal AS ManifestOrdinal,
                       item.ordinal_scope_qid AS OrdinalScopeQid,
                       item.series_qid AS SeriesQid,
                       item.membership_scope AS MembershipScope,
                       NULLIF(item.publication_date, '') AS PublicationDate,
                       (SELECT NULLIF(cva.value, '') FROM canonical_value_arrays cva
                         WHERE cva.entity_id = w.id AND cva.key = 'series_placement'
                           AND cva.value_qid = (SELECT c.wikidata_qid FROM collections c WHERE c.id = @collectionId) COLLATE NOCASE
                         ORDER BY cva.ordinal LIMIT 1) AS PlacementPosition
                FROM works w
                LEFT JOIN canonical_values title_cv ON title_cv.entity_id = w.id AND title_cv.key = 'title'
                LEFT JOIN series_manifest_items item ON item.linked_work_id = w.id AND item.collection_id = @collectionId
                WHERE w.collection_id = @collectionId
                  AND w.ownership = 'Owned'
                  AND w.is_catalog_only = 0
                """,
                new { collectionId },
                cancellationToken: ct)).AsList();
    }
}
