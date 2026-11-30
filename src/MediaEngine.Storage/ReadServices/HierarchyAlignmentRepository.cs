using System.Data;
using Dapper;

namespace MediaEngine.Storage.ReadServices;

public sealed class MembershipEntityRow
{
    public string WorkIdValue { get; set; } = string.Empty;
    public string MediaType { get; set; } = string.Empty;
    public string WorkKind { get; set; } = string.Empty;
    public string? ParentWorkIdValue { get; set; }
    public int? Ordinal { get; set; }
    public string? ParentKey { get; set; }
    public string RootWorkIdValue { get; set; } = string.Empty;
    public Guid WorkId => Guid.Parse(WorkIdValue);
    public Guid? ParentWorkId => string.IsNullOrWhiteSpace(ParentWorkIdValue) ? null : Guid.Parse(ParentWorkIdValue);
    public Guid RootWorkId => Guid.Parse(RootWorkIdValue);
}

public sealed class MembershipPathRow
{
    public string MediaType { get; set; } = string.Empty;
    public string WorkKind { get; set; } = string.Empty;
    public int? Ordinal { get; set; }
    public string? LeafLabel { get; set; }
    public bool HasParent { get; set; }
    public int? ParentOrdinal { get; set; }
    public string? ParentLabel { get; set; }
    public bool HasRoot { get; set; }
    public string? RootLabel { get; set; }
}

/// <summary>One name of an entity's credit list (canonical_value_arrays).</summary>
public sealed record CanonicalListEntry(Guid EntityId, string Key, int Ordinal, string Value, string? ValueQid);

/// <summary>
/// The query text behind placing a Work, season, album or Series under a different parent: the reads that
/// plan a move and the writes that apply it. Callers pass the connection and transaction of their own unit of
/// work, so a whole move stays one transaction.
/// </summary>
public static class HierarchyAlignmentRepository
{
    public static MembershipEntityRow? FindMembershipEntity(IDbConnection conn, IDbTransaction? tx, Guid entityId) =>
        conn.QueryFirstOrDefault<MembershipEntityRow>("""
            SELECT LOWER(HEX(w.id)) AS WorkIdValue,
                   w.media_type     AS MediaType,
                   w.work_kind      AS WorkKind,
                   CASE WHEN w.parent_work_id IS NULL THEN NULL ELSE LOWER(HEX(w.parent_work_id)) END AS ParentWorkIdValue,
                   w.ordinal        AS Ordinal,
                   w.parent_key     AS ParentKey,
                   LOWER(HEX(COALESCE(gp.id, p.id, w.id))) AS RootWorkIdValue
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.id = @entityId
            LIMIT 1;
            """, new { entityId }, tx);

    public static string? FindCurrentIdentityRevision(
        IDbConnection conn, IDbTransaction? tx, Guid revisionEntityId, string identityRevisionKey) =>
        conn.QueryFirstOrDefault<string>("""
            SELECT value FROM canonical_values
            WHERE entity_id = @revisionEntityId AND key = @identityRevisionKey
            ORDER BY last_scored_at DESC
            LIMIT 1;
            """, new { revisionEntityId, identityRevisionKey }, tx);

    public static string? FindParentKey(IDbConnection conn, IDbTransaction? tx, Guid workId) =>
        conn.QueryFirstOrDefault<string>("SELECT parent_key FROM works WHERE id = @workId LIMIT 1;", new { workId }, tx);

    public static long ReadPlacementUnmatched(IDbConnection conn, IDbTransaction? tx, Guid workId) =>
        conn.ExecuteScalar<long>(
            "-- readiness: looks up one work by id\nSELECT placement_unmatched FROM works WHERE id = @workId;",
            new { workId },
            tx);

    public static int CountOtherChildren(IDbConnection conn, IDbTransaction? tx, Guid sourceParentId, Guid currentEntityId) =>
        conn.QuerySingle<int>("SELECT COUNT(*) FROM works WHERE parent_work_id = @sourceParentId AND id <> @currentEntityId;",
            new { sourceParentId, currentEntityId }, tx);

    public static bool IsCompatibleParent(
        IDbConnection conn, IDbTransaction? tx, Guid parentId, string mediaType, Guid? parentWorkId) =>
        conn.QueryFirstOrDefault<long>("""
            SELECT 1
            FROM works
            WHERE id = @parentId
              AND media_type = @mediaType
              AND work_kind = 'parent'
              AND ((@parentWorkId IS NULL AND parent_work_id IS NULL) OR parent_work_id = @parentWorkId)
            LIMIT 1;
            """, new { parentId, mediaType, parentWorkId }, tx) == 1;

    public static MembershipPathRow? FindMembershipPath(IDbConnection conn, IDbTransaction? tx, Guid entityId) =>
        conn.QueryFirstOrDefault<MembershipPathRow>("""
            SELECT w.media_type AS MediaType,
                   w.work_kind AS WorkKind,
                   w.ordinal AS Ordinal,
                   COALESCE((SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('title', 'episode_title', 'album', 'series') ORDER BY CASE key WHEN 'title' THEN 0 WHEN 'episode_title' THEN 1 ELSE 2 END LIMIT 1), w.parent_key) AS LeafLabel,
                   CASE WHEN p.id IS NULL THEN 0 ELSE 1 END AS HasParent,
                   p.ordinal AS ParentOrdinal,
                   COALESCE((SELECT value FROM canonical_values WHERE entity_id = p.id AND key IN ('title', 'show_name', 'album', 'series') ORDER BY CASE key WHEN 'title' THEN 0 WHEN 'show_name' THEN 1 ELSE 2 END LIMIT 1), p.parent_key) AS ParentLabel,
                   CASE WHEN gp.id IS NULL THEN 0 ELSE 1 END AS HasRoot,
                   COALESCE((SELECT value FROM canonical_values WHERE entity_id = gp.id AND key IN ('title', 'show_name', 'album', 'series') ORDER BY CASE key WHEN 'title' THEN 0 WHEN 'show_name' THEN 1 ELSE 2 END LIMIT 1), gp.parent_key) AS RootLabel
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.id = @entityId
            LIMIT 1;
            """, new { entityId }, tx);

    public static Guid? FindRootWorkId(IDbConnection conn, IDbTransaction? tx, Guid entityId) =>
        conn.QueryFirstOrDefault<Guid?>("""
            SELECT COALESCE(gp.id, p.id, w.id) AS RootWorkId
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.id = @entityId
            LIMIT 1;
            """, new { entityId }, tx);

    public static Guid? FindParentByKey(IDbConnection conn, IDbTransaction? tx, string mediaType, string parentKey) =>
        conn.QueryFirstOrDefault<Guid?>("SELECT id FROM works WHERE media_type = @mediaType AND work_kind = 'parent' AND parent_key = @parentKey LIMIT 1;", new { mediaType, parentKey }, tx);

    public static Guid? FindTvdbShowById(IDbConnection conn, IDbTransaction? tx, string idType, string tvdbId) =>
        conn.QueryFirstOrDefault<Guid?>("""
            SELECT w.id FROM works w
            WHERE w.media_type = 'TV' AND w.work_kind = 'parent' AND w.parent_work_id IS NULL
              AND (EXISTS (SELECT 1 FROM bridge_ids b
                           WHERE b.entity_id = w.id AND b.id_type = @idType AND b.id_value = @tvdbId)
                   OR EXISTS (SELECT 1 FROM canonical_values c
                              WHERE c.entity_id = w.id AND c.key = @idType AND c.value = @tvdbId))
            LIMIT 1;
            """, new { idType, tvdbId }, tx);

    public static Guid? FindChildByOrdinal(IDbConnection conn, IDbTransaction? tx, Guid parentWorkId, int ordinal) =>
        conn.QueryFirstOrDefault<Guid?>("SELECT id FROM works WHERE parent_work_id = @parentWorkId AND ordinal = @ordinal LIMIT 1;", new { parentWorkId, ordinal }, tx);

    public static string? FindExternalIdentifiers(IDbConnection conn, IDbTransaction? tx, Guid workId) =>
        conn.QueryFirstOrDefault<string?>(
            "SELECT external_identifiers FROM works WHERE id = @workId LIMIT 1;",
            new { workId },
            tx);

    public static List<(string Value, string? ValueQid)> FindCanonicalList(
        IDbConnection conn, IDbTransaction? tx, Guid entityId, string key) =>
        conn.Query<(string Value, string? ValueQid)>(
            "SELECT value AS Value, value_qid AS ValueQid FROM canonical_value_arrays WHERE entity_id = @entityId AND key = @key ORDER BY ordinal;",
            new { entityId, key },
            tx).ToList();

    public static void UpsertBridgeId(
        IDbConnection conn, IDbTransaction? tx, Guid id, Guid entityId, string idType, string idValue,
        string? providerId, string createdAt) =>
        conn.Execute(
            """
            INSERT INTO bridge_ids (id, entity_id, id_type, id_value, provider_id, created_at)
            VALUES (@id, @entityId, @idType, @idValue, @providerId, @createdAt)
            ON CONFLICT(entity_id, id_type) DO UPDATE SET
                id_value = excluded.id_value,
                provider_id = excluded.provider_id;
            """,
            new { id, entityId, idType, idValue, providerId, createdAt },
            tx);

    public static void UpdateExternalIdentifiers(IDbConnection conn, IDbTransaction? tx, Guid workId, string json) =>
        conn.Execute(
            "UPDATE works SET external_identifiers = @json WHERE id = @workId;",
            new { json, workId },
            tx);

    public static void UpdateParentKey(IDbConnection conn, IDbTransaction? tx, Guid workId, string parentKey) =>
        conn.Execute("UPDATE works SET parent_key = @parentKey WHERE id = @workId;", new { parentKey, workId }, tx);

    public static void UpdateSeasonPlacement(IDbConnection conn, IDbTransaction? tx, Guid workId, int ordinal, string parentKey) =>
        conn.Execute(
            "UPDATE works SET ordinal = @ordinal, parent_key = @parentKey WHERE id = @workId;",
            new { ordinal, parentKey, workId },
            tx);

    public static void ClearPlacementUnmatched(IDbConnection conn, IDbTransaction? tx, Guid workId) =>
        conn.Execute(
            "UPDATE works SET placement_unmatched = 0 WHERE id = @workId AND placement_unmatched = 1;",
            new { workId },
            tx);

    public static void MoveToParent(IDbConnection conn, IDbTransaction? tx, Guid workId, Guid parentId, int? ordinal) =>
        conn.Execute(
            "UPDATE works SET parent_work_id = @parentId, ordinal = @ordinal WHERE id = @workId;",
            new { parentId, ordinal = (object?)ordinal ?? DBNull.Value, workId },
            tx);

    public static void InsertParentWork(
        IDbConnection conn, IDbTransaction? tx, Guid id, string mediaType, string parentKey, Guid? parentWorkId, int? ordinal) =>
        conn.Execute(
            """
            INSERT INTO works
                (id, collection_id, media_type, work_kind, parent_work_id, ordinal, is_catalog_only, parent_key, wikidata_status)
            VALUES
                (@id, NULL, @mediaType, 'parent', @parentWorkId, @ordinal, 0, @parentKey, 'pending');
            """,
            new { id, mediaType, parentWorkId, ordinal, parentKey },
            tx);

    public static void ReplaceCanonicalListEntries(
        IDbConnection conn, IDbTransaction? tx, Guid entityId, string key, IEnumerable<CanonicalListEntry> entries)
    {
        conn.Execute("DELETE FROM canonical_value_arrays WHERE entity_id = @entityId AND key = @key;", new { entityId, key }, tx);
        conn.Execute(
            "INSERT INTO canonical_value_arrays (entity_id, key, ordinal, value, value_qid) VALUES (@EntityId, @Key, @Ordinal, @Value, @ValueQid);",
            entries,
            tx);
    }

    public static void UpsertCanonicalValue(
        IDbConnection conn, IDbTransaction? tx, Guid entityId, string key, string value, string lastScoredAt) =>
        conn.Execute(
            """
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at, is_conflicted)
            VALUES (@entityId, @key, @value, @lastScoredAt, 0)
            ON CONFLICT(entity_id, key) DO UPDATE SET
                value = excluded.value,
                last_scored_at = excluded.last_scored_at,
                is_conflicted = 0;
            """,
            new { entityId, key, value, lastScoredAt },
            tx);

    public static void EnsureManualProvider(IDbConnection conn, IDbTransaction? tx, Guid id) =>
        conn.Execute("""
            INSERT OR IGNORE INTO metadata_providers (id, name, version, is_enabled)
            VALUES (@id, 'user_manual', '1.0', 1);
            """, new { id }, tx);

    public static void DeleteIdentityArtifact(IDbConnection conn, IDbTransaction? tx, Guid entityId, string key)
    {
        var parameters = new { entityId, key };
        conn.Execute("DELETE FROM canonical_values WHERE entity_id = @entityId AND key = @key;", parameters, tx);
        conn.Execute("DELETE FROM metadata_claims WHERE entity_id = @entityId AND claim_key = @key;", parameters, tx);
        conn.Execute("DELETE FROM bridge_ids WHERE entity_id = @entityId AND id_type = @key;", parameters, tx);
    }

    public static void InsertUserClaim(
        IDbConnection conn, IDbTransaction? tx, Guid id, Guid entityId, Guid providerId, Guid decisionSourceProviderId,
        string key, string value, double confidence, string claimedAt, int isUserLocked) =>
        conn.Execute("""
            INSERT INTO metadata_claims
                (id, entity_id, provider_id, decision_source_provider_id, observation_set_id,
                 claim_key, claim_value, confidence, claimed_at, is_user_locked, is_current, superseded_at)
            VALUES
                (@id, @entityId, @providerId, @decisionSourceProviderId, NULL,
                 @key, @value, @confidence, @claimedAt, @isUserLocked, 1, NULL);
            """, new
        {
            id,
            entityId,
            providerId,
            decisionSourceProviderId,
            key,
            value,
            confidence,
            claimedAt,
            isUserLocked,
        }, tx);

    public static void UpsertCanonicalValueWithProvider(
        IDbConnection conn, IDbTransaction? tx, Guid entityId, string key, string value, string lastScoredAt,
        Guid? winningProviderId, int needsReview) =>
        conn.Execute("""
            INSERT INTO canonical_values
                (entity_id, key, value, last_scored_at, is_conflicted, winning_provider_id, needs_review)
            VALUES
                (@entityId, @key, @value, @lastScoredAt, 0, @winningProviderId, @needsReview)
            ON CONFLICT(entity_id, key) DO UPDATE SET
                value = excluded.value,
                last_scored_at = excluded.last_scored_at,
                is_conflicted = 0,
                winning_provider_id = excluded.winning_provider_id,
                needs_review = excluded.needs_review;
            """, new
        {
            entityId,
            key,
            value,
            lastScoredAt,
            winningProviderId,
            needsReview,
        }, tx);
}
