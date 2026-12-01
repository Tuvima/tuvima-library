using System.Data;
using Dapper;

namespace MediaEngine.Storage.Display;

/// <summary>One owned file with the library it sits in and, for video, its height.</summary>
public sealed class DisplayFormatRow
{
    public Guid WorkId { get; init; }
    public string? LibraryId { get; init; }
    public string? FilePath { get; init; }
    public string? VideoHeight { get; init; }
}

/// <summary>Read blueprint for the file formats each Work is owned in.</summary>
public static class DisplayFormatReadRepository
{
    /// <summary>Every owned file that can be shown, with its Work and library, for the "View all" format filter.</summary>
    public static IReadOnlyList<DisplayFormatRow> QueryOwnedFiles(IDbConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<DisplayFormatRow>(new CommandDefinition(
            $"""
            -- readiness: formats are only ever attached to works the authorized display list already returned, and that list applies the Ready rule
            SELECT woa.work_id AS WorkId,
                   ma.library_id AS LibraryId,
                   ma.file_path_root AS FilePath,
                   (SELECT CAST(cv.value AS TEXT) FROM canonical_values cv
                     WHERE cv.entity_id = ma.id AND cv.key = 'video_height' LIMIT 1) AS VideoHeight
            FROM work_owned_assets woa
            JOIN media_assets ma ON ma.id = woa.asset_id
            JOIN works w ON w.id = woa.work_id
            WHERE w.work_kind <> 'parent'
              AND ma.status = 'Normal' AND ma.is_orphaned = 0
              AND {HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root")};
            """,
            cancellationToken: ct)).AsList();
    }
}
