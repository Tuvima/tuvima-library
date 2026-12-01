using Dapper;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.ReadServices;

/// <summary>A file and the Works above it, one row per step up from the file's own Work.</summary>
public sealed class EditorHistoryLineageRow
{
    public Guid AssetId { get; set; }
    public Guid EditionId { get; set; }
    public Guid WorkId { get; set; }
    public Guid? ParentWorkId { get; set; }
    public Guid? CollectionId { get; set; }
    public int Depth { get; set; }
}

/// <summary>One recorded activity line about an item.</summary>
public sealed class EditorHistoryActivityRow
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string EventType { get; set; } = "";
    public Guid? EntityId { get; set; }
    public Guid? ProfileId { get; set; }
    public string? Detail { get; set; }
}

/// <summary>A saved TV episode match for a file.</summary>
public sealed class EditorHistoryPairingReceiptRow
{
    public Guid AssetId { get; set; }
    public Guid SourceWorkId { get; set; }
    public Guid TargetWorkId { get; set; }
    public string OperationToken { get; set; } = "";
    public DateTimeOffset CommittedAt { get; set; }
}

/// <summary>
/// The reads behind the editor's history for a chosen set of files. Each method runs on the caller's read turn, so the caller sees one
/// consistent view of the data store across all of them.
/// </summary>
public static class MediaEditorSelectionHistoryReadRepository
{
    /// <summary>The Work an id stands for (the Work itself, or the Work of a file), or null when it is neither.</summary>
    public static Guid? FindRouteWorkId(SqliteConnection connection, SqliteTransaction transaction, Guid parentEntityId) =>
        connection.QueryFirstOrDefault<Guid?>("""
            SELECT id FROM works WHERE id=@parentEntityId
            UNION ALL
            SELECT e.work_id FROM media_assets a JOIN editions e ON e.id=a.edition_id
            WHERE a.id=@parentEntityId LIMIT 1;
            """, new { parentEntityId }, transaction);

    /// <summary>True when the id is a collection.</summary>
    public static bool IsCollection(SqliteConnection connection, SqliteTransaction transaction, Guid parentEntityId) =>
        connection.ExecuteScalar<int>("""
            SELECT COUNT(*) FROM collections WHERE id=@parentEntityId;
            """, new { parentEntityId }, transaction) > 0;

    /// <summary>The owned, present files among the given ones, each with the chain of Works above it.</summary>
    public static IEnumerable<EditorHistoryLineageRow> ReadLineage(
        SqliteConnection connection, SqliteTransaction transaction, Guid[] assetBatch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<EditorHistoryLineageRow>(new CommandDefinition("""
                WITH RECURSIVE lineage AS (
                    SELECT a.id AS AssetId, e.id AS EditionId,
                           w.id AS WorkId, w.parent_work_id AS ParentWorkId,
                           w.collection_id AS CollectionId, 0 AS Depth
                    FROM media_assets a JOIN editions e ON e.id=a.edition_id
                    JOIN works w ON w.id=e.work_id
                    WHERE a.id IN @assetIds AND a.status='Normal'
                      AND a.is_orphaned=0 AND w.ownership='Owned'
                    UNION ALL
                    SELECT lineage.AssetId, lineage.EditionId,
                           parent.id, parent.parent_work_id,
                           parent.collection_id, lineage.Depth+1
                    FROM lineage JOIN works parent ON parent.id=lineage.ParentWorkId
                    WHERE lineage.Depth < 8
                ) SELECT * FROM lineage;
                """, new { assetIds = assetBatch.Select(GuidSql.ToBlob).ToArray() },
            transaction, cancellationToken: ct));
    }

    /// <summary>The newest activity lines (up to 200) about the given items.</summary>
    public static IEnumerable<EditorHistoryActivityRow> ReadActivity(
        SqliteConnection connection, SqliteTransaction transaction, Guid[] entityBatch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<EditorHistoryActivityRow>(new CommandDefinition("""
                SELECT id AS Id, occurred_at AS OccurredAt,
                       action_type AS EventType, entity_id AS EntityId,
                       profile_id AS ProfileId, detail AS Detail
                FROM system_activity WHERE entity_id IN @entityIds
                ORDER BY occurred_at DESC, id DESC LIMIT 200;
                """, new { entityIds = entityBatch.Select(GuidSql.ToBlob).ToArray() },
            transaction, cancellationToken: ct));
    }

    /// <summary>The saved episode matches (up to 200) of the given files.</summary>
    public static IEnumerable<EditorHistoryPairingReceiptRow> ReadPairingReceipts(
        SqliteConnection connection, SqliteTransaction transaction, Guid[] assetBatch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<EditorHistoryPairingReceiptRow>(new CommandDefinition("""
                SELECT item.asset_id AS AssetId, item.source_work_id AS SourceWorkId,
                       item.target_work_id AS TargetWorkId,
                       receipt.operation_token AS OperationToken,
                       receipt.committed_at AS CommittedAt
                FROM media_editor_commit_items item
                JOIN media_editor_commits receipt ON receipt.operation_token=item.operation_token
                WHERE item.asset_id IN @assetIds
                ORDER BY receipt.committed_at DESC LIMIT 200;
                """, new { assetIds = assetBatch.Select(GuidSql.ToBlob).ToArray() },
            transaction, cancellationToken: ct));
    }
}
