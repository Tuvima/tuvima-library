using System.Data;
using Dapper;

namespace MediaEngine.Storage.EditSession;

/// <summary>One item's Work and the file the Match tab's first-file rule picks for it.</summary>
public sealed class EditorFirstFileRow
{
    public Guid WorkId { get; init; }
    public Guid AssetId { get; init; }
}

/// <summary>One stored value of one entity.</summary>
public sealed class EditorKeyValueRow
{
    public Guid EntityId { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Value { get; init; } = string.Empty;
}

/// <summary>Read blueprint for whether items are matched to a provider (the editor header's match mark).</summary>
public static class EditorProviderMatchReadRepository
{
    /// <summary>The first file of each Work among these (hex-written) ids.</summary>
    public static IEnumerable<EditorFirstFileRow> QueryFirstFiles(IDbConnection connection, string[] hexes) =>
        connection.Query<EditorFirstFileRow>($"""
            SELECT DISTINCT e.work_id AS WorkId, {EditorFirstFileRule.FirstAssetIdOfWork("e.work_id")} AS AssetId
            FROM editions e
            WHERE LOWER(HEX(e.work_id)) IN @hexes;
            """, new { hexes });

    /// <summary>The non-empty values of the wanted keys for these (hex-written) entity ids, oldest scoring first so the newest wins when read in order.</summary>
    public static IEnumerable<EditorKeyValueRow> QueryKeyValues(IDbConnection connection, string[] entityHexes, IReadOnlyList<string> keys) =>
        connection.Query<EditorKeyValueRow>("""
            SELECT cv.entity_id AS EntityId, cv.key AS Key, cv.value AS Value
            FROM canonical_values cv
            WHERE LOWER(HEX(cv.entity_id)) IN @entityHexes
              AND cv.key IN @keys AND NULLIF(cv.value, '') IS NOT NULL
            ORDER BY cv.last_scored_at;
            """, new { entityHexes, keys });
}
