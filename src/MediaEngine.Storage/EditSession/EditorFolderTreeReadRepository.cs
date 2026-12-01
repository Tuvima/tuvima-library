using System.Data;
using Dapper;

namespace MediaEngine.Storage.EditSession;

/// <summary>One media file of a title: its asset, the item it plays as, and whether Needs Review still holds it as one Library could not place.</summary>
public sealed class EditorMediaFileRow
{
    public string Path { get; set; } = string.Empty;

    public Guid AssetId { get; set; }

    public Guid WorkId { get; set; }

    public bool Unplaced { get; set; }
}

/// <summary>Read blueprint for the editor's folder view of a title.</summary>
public static class EditorFolderTreeReadRepository
{
    /// <summary>The media files among these paths, each with its asset and item and whether it is still unplaced.</summary>
    public static IEnumerable<EditorMediaFileRow> QueryMediaFiles(IDbConnection connection, IReadOnlyCollection<string> chunk) =>
        connection.Query<EditorMediaFileRow>("""
            SELECT ma.file_path_root AS Path, ma.id AS AssetId, e.work_id AS WorkId,
                   CASE WHEN ua.asset_id IS NOT NULL AND ua.kept_as_is = 0 THEN 1 ELSE 0 END AS Unplaced
            FROM media_assets ma
            INNER JOIN editions e ON e.id = ma.edition_id
            LEFT JOIN unmatched_assets ua ON ua.asset_id = ma.id
            WHERE ma.file_path_root IN @chunk;
            """, new { chunk });
}
