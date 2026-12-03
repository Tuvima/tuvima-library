using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Pipeline;

/// <summary>
/// Blueprint for the daily rejected-file cleanup: the rejected files that have outlived their retention, and the deletes that remove
/// one of them from the catalogue. Every method takes the caller's connection, opens none and begins no transaction; each delete is
/// its own statement on the connection the cleanup opened for it, in the order <c>RejectedFileCleanupService</c> runs them. Which file
/// may be deleted, and whether a protected original is left alone, is decided by the service, never here.
/// </summary>
public static class RejectedFileCleanupRepository
{
    /// <summary>
    /// The files of every work whose <c>curator_state</c> is <c>'rejected'</c> and whose <c>rejected_at</c> is not later than
    /// <paramref name="cutoff"/>, with the work, its Series and the title of the file.
    /// </summary>
    public static List<(Guid AssetId, string FilePath, Guid? WorkId, Guid? CollectionId, string? WorkTitle)> QueryExpiredRejectedAssets(
        SqliteConnection conn, string cutoff)
    {
        var expiredAssets = new List<(Guid AssetId, string FilePath, Guid? WorkId, Guid? CollectionId, string? WorkTitle)>();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT ma.id         AS AssetId,
                       ma.file_path_root AS FilePath,
                       e.work_id     AS WorkId,
                       w.collection_id      AS CollectionId,
                       cv.value      AS WorkTitle
                FROM works w
                INNER JOIN editions e ON e.work_id = w.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                LEFT JOIN canonical_values cv ON cv.entity_id = ma.id AND cv.key = 'title'
                WHERE w.curator_state = 'rejected'
                  AND w.rejected_at IS NOT NULL
                  AND w.rejected_at <= @cutoff
                """;
            cmd.Parameters.AddWithValue("@cutoff", cutoff);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                expiredAssets.Add((
                    AssetId: GuidSql.FromDb(reader.GetValue(0)),
                    FilePath: reader.GetString(1),
                    WorkId: reader.IsDBNull(2) ? null : GuidSql.FromDb(reader.GetValue(2)),
                    CollectionId: reader.IsDBNull(3) ? null : GuidSql.FromDb(reader.GetValue(3)),
                    WorkTitle: reader.IsDBNull(4) ? null : reader.GetString(4)));
            }
        }

        return expiredAssets;
    }

    /// <summary>Removes any remaining review entries of the file.</summary>
    public static void DeleteReviewQueueEntries(SqliteConnection conn, Guid assetId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM review_queue WHERE entity_id = @assetId";
        cmd.Parameters.Add("@assetId", SqliteType.Blob).Value = GuidSql.ToBlob(assetId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes the file's media asset (cascades to its claims and canonical values).</summary>
    public static void DeleteAsset(SqliteConnection conn, Guid assetId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM media_assets WHERE id = @assetId";
        cmd.Parameters.Add("@assetId", SqliteType.Blob).Value = GuidSql.ToBlob(assetId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes the work's editions that have no remaining assets.</summary>
    public static void DeleteEmptyEditions(SqliteConnection conn, Guid workId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM editions
            WHERE work_id = @workId
              AND NOT EXISTS (SELECT 1 FROM media_assets ma WHERE ma.edition_id = editions.id)
            """;
        cmd.Parameters.Add("@workId", SqliteType.Blob).Value = GuidSql.ToBlob(workId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Clears the rejection on the work.</summary>
    public static void ClearRejection(SqliteConnection conn, Guid workId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE works SET curator_state = NULL, rejected_at = NULL WHERE id = @workId";
        cmd.Parameters.Add("@workId", SqliteType.Blob).Value = GuidSql.ToBlob(workId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes the work if it has no remaining editions.</summary>
    public static void DeleteWorkWithoutEditions(SqliteConnection conn, Guid workId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM works WHERE id = @workId
              AND NOT EXISTS (SELECT 1 FROM editions WHERE work_id = @workId)
            """;
        cmd.Parameters.Add("@workId", SqliteType.Blob).Value = GuidSql.ToBlob(workId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes the Series if it has no remaining works.</summary>
    public static void DeleteCollectionWithoutWorks(SqliteConnection conn, Guid collectionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM collections WHERE id = @collectionId
              AND NOT EXISTS (SELECT 1 FROM works WHERE collection_id = @collectionId)
            """;
        cmd.Parameters.Add("@collectionId", SqliteType.Blob).Value = GuidSql.ToBlob(collectionId);
        cmd.ExecuteNonQuery();
    }
}
