using System.Data;
using Dapper;

namespace MediaEngine.Storage.Upkeep;

/// <summary>What the artwork export needs to know about a work: its media type and the file nearest to it.</summary>
public sealed class WorkExportContext
{
    public Guid WorkId { get; init; }

    public string MediaType { get; init; } = string.Empty;

    public string? RepresentativeMediaFilePath { get; init; }
}

/// <summary>
/// Read blueprint for the artwork export. Takes the caller's connection; where the sidecar is written is decided by
/// <c>AssetExportService</c>, never here.
/// </summary>
public static class AssetExportReadRepository
{
    /// <summary>
    /// The work's media type and the first file of the work or, failing that, of its nearest descendant (a Season's or a Show's own
    /// folder is found through an episode), or null when the work does not exist.
    /// </summary>
    public static WorkExportContext? QueryWorkExportContext(IDbConnection conn, Guid workId)
    {
        return conn.QueryFirstOrDefault<WorkExportContext>("""
            WITH RECURSIVE descendants(id, depth) AS (
                SELECT w.id, 0
                FROM works w
                WHERE w.id = @workId

                UNION ALL

                SELECT child.id, descendants.depth + 1
                FROM works child
                INNER JOIN descendants ON child.parent_work_id = descendants.id
            )
            SELECT w.id AS WorkId,
                   w.media_type AS MediaType,
                   (
                       SELECT ma.file_path_root
                       FROM descendants d
                       INNER JOIN editions e ON e.work_id = d.id
                       INNER JOIN media_assets ma ON ma.edition_id = e.id
                       ORDER BY d.depth, ma.id
                       LIMIT 1
                   ) AS RepresentativeMediaFilePath
            FROM works w
            WHERE w.id = @workId
            LIMIT 1;
            """, new { workId });
    }
}
