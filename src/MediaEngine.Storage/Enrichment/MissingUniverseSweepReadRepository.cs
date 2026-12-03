using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Enrichment;

/// <summary>
/// Read blueprint for the weekly sweep that recovers a Wikidata match for works matched only by a retail provider. Every method takes
/// the caller's connection; whether a candidate is good enough to apply is decided by <c>MissingUniverseSweepService</c>, never here.
/// </summary>
public static class MissingUniverseSweepReadRepository
{
    /// <summary>
    /// Up to <paramref name="limit"/> (workId, title, mediaType) tuples for works whose <c>wikidata_status</c> is <c>'missing'</c>.
    /// Title and media type are read from the <c>canonical_values</c> table.
    /// </summary>
    public static List<(Guid WorkId, string? Title, string MediaType)> QueryMissingWorks(SqliteConnection conn, int limit)
    {
        var results = new List<(Guid, string?, string)>();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                w.id                                          AS work_id,
                MAX(CASE WHEN cv.key = 'title'      THEN cv.value END) AS title,
                MAX(CASE WHEN cv.key = 'media_type' THEN cv.value END) AS media_type
            FROM works w
            LEFT JOIN canonical_values cv ON cv.entity_id = (
                SELECT ma.id
                FROM editions e
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                WHERE e.work_id = w.id
                LIMIT 1
            )
            WHERE w.wikidata_status = 'missing'
            GROUP BY w.id
            LIMIT @limit
            """;
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var workId = GuidSql.FromDb(reader.GetValue(0));
            string? title = reader.IsDBNull(1) ? null : reader.GetString(1);
            string mediaType = reader.IsDBNull(2) ? "Unknown" : reader.GetString(2);
            results.Add((workId, title, mediaType));
        }

        return results;
    }

    /// <summary>The media asset id of a work, or <c>null</c> if no asset exists.</summary>
    public static Guid? QueryAssetIdForWork(SqliteConnection conn, Guid workId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ma.id
            FROM editions e
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            WHERE e.work_id = @workId
            LIMIT 1
            """;
        cmd.Parameters.Add("@workId", SqliteType.Blob).Value = GuidSql.ToBlob(workId);
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : GuidSql.FromDb(result);
    }
}
