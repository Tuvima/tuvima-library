using System.Data;
using Dapper;
using MediaEngine.Storage.Display;

namespace MediaEngine.Storage.Security;

/// <summary>
/// Read blueprint for the authorized display projection: the lookups its filters need. Every method takes the caller's connection;
/// who may see what is decided by the service that calls it, never here.
/// </summary>
public static class AuthorizedDisplayProjectionReadRepository
{
    /// <summary>True when a work with this id exists (an id lookup, not a list of works).</summary>
    public static bool IsWork(IDbConnection connection, Guid id)
    {
        return connection.ExecuteScalar<long>("-- readiness: an id lookup, not a list of works\nSELECT EXISTS(SELECT 1 FROM works WHERE id = @id);", new { id }) != 0;
    }

    /// <summary>
    /// Every ready, placed file of a ready work with its library, media type and (for a profile with a limit) its content rating,
    /// newest first. The caller keeps only the rows the profile may see.
    /// </summary>
    /// <param name="unrestricted">True when the profile has no content limit, so no rating is read.</param>
    public static List<DisplayWorkRow> QueryAuthorizedAssets(IDbConnection connection, bool unrestricted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The file itself must be visible (checked on the joined asset below), not just the work's own files:
        // an episode covered by a combined file has no file of its own but is still playable through the host file.
        // Readiness (matched, placed, artwork, curator, review) is the stored mark; the joined file row is checked here.
        var visibleWorkPredicate =
            WorkReadinessSql.ReadyMarkPredicate("w") + " AND COALESCE(w.is_catalog_only, 0) = 0 "
            + "AND ma.status = 'Normal' AND ma.is_orphaned = 0";
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        // A rating is only read for a profile that has a limit; everyone else pays nothing.
        var ratingSql = unrestricted
            ? "NULL"
            : ContentRatingSql.Expression("w.id", "COALESCE(gw.id, pw.id, w.id)", "ma.id");
        return connection.Query<DisplayWorkRow>(new CommandDefinition(
            $"""
            SELECT ma.library_id AS LibraryId,
                   w.id AS WorkId,
                   w.collection_id AS CollectionId,
                   w.media_type AS MediaType,
                   w.work_kind AS WorkKind,
                   COALESCE(gw.id, pw.id, w.id) AS RootWorkId,
                   ma.id AS AssetId,
                   {ratingSql} AS ContentRating,
                   COALESCE(ma.presented_at, CURRENT_TIMESTAMP) AS CreatedAt
            FROM works w
            JOIN work_owned_assets woa ON woa.work_id=w.id
            JOIN media_assets ma ON ma.id=woa.asset_id
            LEFT JOIN works pw ON pw.id=w.parent_work_id
            LEFT JOIN works gw ON gw.id=pw.parent_work_id
            WHERE w.work_kind <> 'parent'
              AND {visibleWorkPredicate}
              AND {visibleAssetPredicate}
            ORDER BY ma.presented_at DESC, ma.id, woa.is_covered;
            """,
            cancellationToken: ct)).AsList();
    }
}
