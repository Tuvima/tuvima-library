using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>
/// Read only the representative files selected by the viewer's catalogue. A collection root
/// can mix identifiers from several libraries or episodes, so never use it for this check.
/// </summary>
public static class MigrationFilmReadRepository
{
    public sealed record Fact(Guid WorkId, Guid AssetId, string? LibraryId, string Key, string Value);

    public static IReadOnlyList<Fact> Read(IDatabaseConnection database, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        if (assetIds.Count == 0)
        {
            return [];
        }

        using var connection = database.CreateConnection();
        return connection.Query<Fact>(new CommandDefinition($"""
            WITH films AS (
                SELECT w.id AS WorkId, e.id AS EditionId, ma.id AS AssetId, ma.library_id AS LibraryId
                FROM media_assets ma
                JOIN editions e ON e.id = ma.edition_id
                JOIN works w ON w.id = e.work_id
                WHERE ma.id IN (SELECT unhex(value) FROM json_each(@Assets))
                  AND w.media_type = 'Movies' AND w.work_kind = 'standalone'
                  AND ma.is_orphaned = 0 AND ma.status = 'Normal'
                  AND {HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root")}
                  AND {WorkReadinessSql.ReadyWorkPredicate("w")}
                  AND {VaultSql.NotVaultEntity("w.id")}
            ), owners AS (
                SELECT *, WorkId AS EntityId FROM films
                UNION ALL SELECT *, EditionId FROM films
                UNION ALL SELECT *, AssetId FROM films
            )
            SELECT o.WorkId, o.AssetId, o.LibraryId, b.id_type AS Key, b.id_value AS Value
            FROM owners o JOIN bridge_ids b ON b.entity_id = o.EntityId
            WHERE b.id_type IN ('tmdb_id','imdb_id')
            UNION ALL
            SELECT o.WorkId, o.AssetId, o.LibraryId, cv.key, cv.value
            FROM owners o JOIN canonical_values cv ON cv.entity_id = o.EntityId
            WHERE cv.key IN ('tmdb_id','imdb_id','title','release_year','year')
            """, new { Assets = GuidSql.ToJsonHexArray(assetIds) }, cancellationToken: ct)).AsList();
    }
}
