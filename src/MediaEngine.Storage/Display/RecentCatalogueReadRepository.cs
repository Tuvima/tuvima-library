using System.Data;
using Dapper;

namespace MediaEngine.Storage.Display;

/// <summary>When a Work was last added to a library, from the files' own listed times.</summary>
public sealed class RecentAdditionRow
{
    public Guid WorkId { get; init; }
    public string LibraryId { get; init; } = string.Empty;
    public DateTimeOffset? AddedAt { get; init; }
}

/// <summary>Read blueprint for the Recently Added shelf.</summary>
public static class RecentCatalogueReadRepository
{
    /// <summary>The latest listed time of every shown (Work, library) pair.</summary>
    public static IEnumerable<RecentAdditionRow> QueryAdditions(IDbConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var visibleAsset = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        return connection.Query<RecentAdditionRow>(new CommandDefinition($"""
            SELECT e.work_id AS WorkId, ma.library_id AS LibraryId, MAX(ma.presented_at) AS AddedAt
            FROM media_assets ma JOIN editions e ON e.id = ma.edition_id
            WHERE ma.status = 'Normal' AND ma.is_orphaned = 0 AND {visibleAsset}
            GROUP BY e.work_id, ma.library_id;
            """, cancellationToken: ct));
    }
}
