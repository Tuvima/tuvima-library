using System.Data;
using Dapper;
using MediaEngine.Storage.Display;

namespace MediaEngine.Storage.Security;

/// <summary>The kind and id of the entity a piece of artwork belongs to.</summary>
public sealed class CatalogueArtworkOwnerRow
{
    public string? EntityId { get; init; }
    public string EntityType { get; init; } = string.Empty;
}

/// <summary>The library and media type of one file.</summary>
public sealed class CatalogueAssetResourceRow
{
    public string? LibraryId { get; init; }
    public string MediaType { get; init; } = string.Empty;
}

/// <summary>The rule and sort of an enabled rule collection.</summary>
public sealed class CatalogueDynamicCollectionRow
{
    public string RuleJson { get; init; } = string.Empty;
    public string? SortField { get; init; }
    public string SortDirection { get; init; } = "desc";
    public string? SecondarySortField { get; init; }
    public string? SecondarySortDirection { get; init; }
}

/// <summary>
/// Read blueprint for the catalogue resource checks: it finds which files an artwork, work, person, character, collection or
/// Universe covers. Every method takes the caller's connection; whether the caller may open any of those files is decided by
/// <c>CatalogueResourceAuthorizationService</c>, never here.
/// </summary>
public static class CatalogueResourceReadRepository
{
    // A person's files, worked out for the files that could credit them only. Reading the whole-library credit view here took
    // seconds, and every cast portrait on a details page asks this question.
    private static readonly string PersonCandidatesSql = $"""
        -- A band member no file credits has no files of their own: their picture is shown on the band's page, so it
        -- follows the band's files (the same people the band's own page shows).
        WITH {PersonCreditSql.CandidateAssetsCte(
            "candidate_assets",
            """
            SELECT id, name, wikidata_qid
            FROM persons
            WHERE id=@entityId OR id IN (SELECT group_id FROM person_group_members WHERE member_id=@entityId)
            """,
            "authz_")},
        {PersonCreditSql.ScopedCreditsCte("candidate_credits", "SELECT asset_id FROM candidate_assets", "authz_scoped_")}
        SELECT DISTINCT ma.id
        FROM candidate_credits pml
        JOIN media_assets ma ON ma.id=pml.media_asset_id
        WHERE (pml.person_id=@entityId
               OR (NOT EXISTS (SELECT 1 FROM candidate_credits own WHERE own.person_id=@entityId)
                   AND pml.person_id IN (SELECT group_id FROM person_group_members WHERE member_id=@entityId)))
          AND ma.status='Normal' AND ma.is_orphaned=0
        ORDER BY ma.id;
        """;

    /// <summary>The entity a piece of artwork link belongs to; null when the link does not exist.</summary>
    public static CatalogueArtworkOwnerRow? QueryArtworkLinkOwner(IDbConnection connection, Guid linkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<CatalogueArtworkOwnerRow>(new CommandDefinition(
            $"SELECT {GuidSql.EntityIdProjection} AS EntityId, entity_type AS EntityType FROM entity_artwork_links WHERE id=@linkId;",
            new { linkId }, cancellationToken: ct));
    }

    /// <summary>The entity an artwork variant belongs to; null when the variant does not exist.</summary>
    public static CatalogueArtworkOwnerRow? QueryArtworkVariantOwner(IDbConnection connection, Guid variantId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<CatalogueArtworkOwnerRow>(new CommandDefinition(
            $"""
            SELECT {GuidSql.EntityIdProjection} AS EntityId, entity_type AS EntityType
            FROM entity_assets
            WHERE id=@variantId
            LIMIT 1;
            """,
            new { variantId },
            cancellationToken: ct));
    }

    /// <summary>The files a work owns, in the order they are offered (covered last, books before other formats, recently opened first).</summary>
    public static List<Guid> QueryWorkAssetIds(IDbConnection connection, Guid workId, Guid? profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            """
            SELECT ma.id
            FROM work_owned_assets woa
            JOIN media_assets ma ON ma.id=woa.asset_id
            LEFT JOIN user_states us ON us.asset_id=ma.id AND us.user_id=@profileId
            WHERE woa.work_id=@workId AND ma.status='Normal' AND ma.is_orphaned=0
            ORDER BY woa.is_covered,
                     CASE WHEN LOWER(ma.file_path_root) LIKE '%.epub' THEN 0 ELSE 1 END,
                     us.last_accessed DESC, ma.id;
            """,
            new { workId, profileId },
            cancellationToken: ct)).AsList();
    }

    /// <summary>The character a portrait belongs to; null when the portrait does not exist.</summary>
    public static Guid? QueryCharacterOfPortrait(IDbConnection connection, Guid portraitId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<Guid?>(new CommandDefinition(
            "SELECT fictional_entity_id FROM character_portraits WHERE id=@portraitId LIMIT 1;",
            new { portraitId },
            cancellationToken: ct));
    }

    /// <summary>The works with this Wikidata id.</summary>
    public static List<Guid> QueryWorkIdsOfQid(IDbConnection connection, string qid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            "SELECT id FROM works WHERE wikidata_qid=@qid;", new { qid }, cancellationToken: ct)).ToList();
    }

    /// <summary>The collections with this Wikidata id.</summary>
    public static List<Guid> QueryCollectionIdsOfQid(IDbConnection connection, string qid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            "SELECT id FROM collections WHERE wikidata_qid=@qid;", new { qid }, cancellationToken: ct)).ToList();
    }

    /// <summary>Eligible backing shelves for a Universe represented by a single series.</summary>
    public static List<Guid> QueryUniverseShelves(IDbConnection connection, string qid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            """
            SELECT id FROM collections
            WHERE universe_qid = @qid AND collection_type IN ('ContentGroup', 'Series')
              AND is_enabled = 1 AND wikidata_qid IS NOT @qid
              AND NOT EXISTS (SELECT 1 FROM collections WHERE wikidata_qid = @qid AND collection_type = 'Universe')
            """, new { qid }, cancellationToken: ct)).ToList();
    }

    /// <summary>The people with this Wikidata id.</summary>
    public static List<Guid> QueryPersonIdsOfQid(IDbConnection connection, string qid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            "SELECT id FROM persons WHERE wikidata_qid=@qid;", new { qid }, cancellationToken: ct)).ToList();
    }

    /// <summary>The characters with this Wikidata id, or whose Universe has it.</summary>
    public static List<Guid> QueryCharacterIdsOfQid(IDbConnection connection, string qid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            "SELECT id FROM fictional_entities WHERE wikidata_qid=@qid OR fictional_universe_qid=@qid;",
            new { qid }, cancellationToken: ct)).ToList();
    }

    /// <summary>The library and media type of a file; null when the file does not exist.</summary>
    public static CatalogueAssetResourceRow? QueryAssetResource(IDbConnection connection, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<CatalogueAssetResourceRow>(new CommandDefinition(
            """
            SELECT ma.library_id AS LibraryId, w.media_type AS MediaType
            FROM media_assets ma
            JOIN editions e ON e.id=ma.edition_id
            JOIN works w ON w.id=e.work_id
            WHERE ma.id=@assetId;
            """,
            new { assetId },
            cancellationToken: ct));
    }

    /// <summary>The rating of a file's own work plus the rating of every episode the file covers.</summary>
    public static List<string?> QueryContentRatings(IDbConnection connection, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hostRating = ContentRatingSql.Expression("w.id", "COALESCE(gw.id, pw.id, w.id)", "ma.id");
        var coveredRating = ContentRatingSql.Expression("w.id", "COALESCE(gw.id, pw.id, w.id)", "ma.id");
        return connection.Query<string?>(new CommandDefinition(
            $"""
            SELECT {hostRating}
            FROM media_assets ma
            JOIN editions e ON e.id=ma.edition_id
            JOIN works w ON w.id=e.work_id
            LEFT JOIN works pw ON pw.id=w.parent_work_id
            LEFT JOIN works gw ON gw.id=pw.parent_work_id
            WHERE ma.id=@assetId
            UNION ALL
            SELECT {coveredRating}
            FROM media_asset_coverage c
            JOIN media_assets ma ON ma.id=c.asset_id
            JOIN works w ON w.id=c.work_id
            LEFT JOIN works pw ON pw.id=w.parent_work_id
            LEFT JOIN works gw ON gw.id=pw.parent_work_id
            WHERE c.asset_id=@assetId;
            """,
            new { assetId },
            cancellationToken: ct)).ToList();
    }

    /// <summary>
    /// The files an entity of the given kind covers (the kind with its dashes and underscores removed); null for a kind that covers no
    /// files.
    /// </summary>
    public static List<Guid>? QueryEntityAssetIds(IDbConnection connection, string normalizedType, Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sql = normalizedType.ToLowerInvariant() switch
        {
            "work" or "movie" or "book" or "audiobook" or "comicissue" or "tvepisode" =>
                """
                WITH RECURSIVE work_tree(id) AS (
                    SELECT @entityId
                    UNION ALL
                    SELECT child.id
                    FROM works child
                    JOIN work_tree parent ON child.parent_work_id=parent.id
                )
                SELECT ma.id
                FROM work_tree member
                JOIN editions e ON e.work_id=member.id
                JOIN media_assets ma ON ma.edition_id=e.id
                WHERE ma.status='Normal' AND ma.is_orphaned=0
                ORDER BY ma.id;
                """,
            "edition" =>
                """
                SELECT ma.id
                FROM media_assets ma
                WHERE ma.edition_id=@entityId AND ma.status='Normal' AND ma.is_orphaned=0
                ORDER BY ma.id;
                """,
            "person" => PersonCandidatesSql,
            "character" or "fictionalentity" =>
                """
                SELECT DISTINCT ma.id
                FROM fictional_entity_work_links link
                JOIN works w ON w.wikidata_qid=link.work_qid
                    OR EXISTS (
                        SELECT 1 FROM canonical_values cv
                        WHERE cv.entity_id=w.id AND cv.key='wikidata_qid' AND cv.value=link.work_qid)
                JOIN editions e ON e.work_id=w.id
                JOIN media_assets ma ON ma.edition_id=e.id
                WHERE link.entity_id=@entityId AND ma.status='Normal' AND ma.is_orphaned=0
                ORDER BY ma.id;
                """,
            "collection" or "universe" or "movieseries" or "bookseries" or "comicseries"
                or "musicalbum" or "tvshow" or "tvseason" =>
                """
                WITH RECURSIVE collection_tree(id) AS (
                    SELECT @entityId
                    UNION ALL
                    SELECT c.id FROM collections c JOIN collection_tree parent ON c.parent_collection_id=parent.id
                ),
                work_tree(id) AS (
                    SELECT @entityId
                    UNION ALL
                    SELECT w.id FROM works w JOIN work_tree parent ON w.parent_work_id=parent.id
                ),
                member_works(id) AS (
                    SELECT w.id FROM works w WHERE w.collection_id IN (SELECT id FROM collection_tree)
                    UNION
                    SELECT ci.work_id FROM collection_items ci WHERE ci.collection_id IN (SELECT id FROM collection_tree)
                    UNION
                    SELECT id FROM work_tree
                )
                SELECT DISTINCT ma.id
                FROM member_works member
                JOIN editions e ON e.work_id=member.id
                JOIN media_assets ma ON ma.edition_id=e.id
                WHERE ma.status='Normal' AND ma.is_orphaned=0
                ORDER BY ma.id;
                """,
            _ => string.Empty,
        };
        if (sql.Length == 0)
        {
            return null;
        }

        return connection.Query<Guid>(new CommandDefinition(
            sql,
            new { entityId },
            cancellationToken: ct)).AsList();
    }

    /// <summary>The rule and sort of an enabled rule collection; null when the collection is not an enabled rule collection.</summary>
    public static CatalogueDynamicCollectionRow? QueryDynamicCollection(IDbConnection connection, Guid collectionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<CatalogueDynamicCollectionRow>(new CommandDefinition(
            """
            SELECT rule_json AS RuleJson,
                   sort_field AS SortField,
                   sort_direction AS SortDirection,
                   secondary_sort_field AS SecondarySortField,
                   secondary_sort_direction AS SecondarySortDirection
            FROM collections
            WHERE id=@collectionId
              AND resolution='query'
              AND is_enabled=1
              AND rule_json IS NOT NULL
              AND TRIM(rule_json) <> ''
            LIMIT 1;
            """,
            new { collectionId },
            cancellationToken: ct));
    }

    /// <summary>The files of these works and of everything under them.</summary>
    public static List<Guid> QueryAssetIdsOfWorkTrees(IDbConnection connection, IReadOnlyList<Guid> workIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition(
            """
            WITH RECURSIVE work_tree(id) AS (
                SELECT id FROM works WHERE id IN @workIds
                UNION
                SELECT child.id
                FROM works child
                JOIN work_tree parent ON child.parent_work_id=parent.id
            )
            SELECT DISTINCT ma.id
            FROM work_tree member
            JOIN editions e ON e.work_id=member.id
            JOIN media_assets ma ON ma.edition_id=e.id
            WHERE ma.status='Normal' AND ma.is_orphaned=0
            ORDER BY ma.id;
            """,
            new { workIds = workIds.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct)).ToList();
    }

    /// <summary>True when the collection is an enabled hand-made Playlist or Custom collection with nothing in it.</summary>
    public static bool IsEmptyManualCollection(IDbConnection connection, Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<int>(new CommandDefinition(
            """
            SELECT COUNT(*) FROM collections c
            WHERE c.id=@entityId
              AND c.is_enabled=1
              AND c.resolution='materialized'
              AND c.collection_type IN ('Playlist','Custom')
              AND NOT EXISTS (SELECT 1 FROM collection_items ci WHERE ci.collection_id=c.id);
            """,
            new { entityId },
            cancellationToken: ct)) > 0;
    }
}
