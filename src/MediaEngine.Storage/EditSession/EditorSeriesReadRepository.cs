using System.Data;
using Dapper;

namespace MediaEngine.Storage.EditSession;

/// <summary>One work with its kind (<c>works.work_kind</c>).</summary>
public sealed record EditorWorkKindRow(Guid Id, string? Kind);

/// <summary>Read blueprint for what the editor needs to know about a Series and about which items can be one.</summary>
public static class EditorSeriesReadRepository
{
    /// <summary>The kind of each of these works.</summary>
    public static IEnumerable<EditorWorkKindRow> QueryWorkKinds(IDbConnection connection, IEnumerable<Guid> workIds) =>
        connection.Query<EditorWorkKindRow>(
            "SELECT id AS Id, work_kind AS Kind FROM works WHERE id IN @ids;",
            new { ids = workIds.Select(GuidSql.ToBlob).ToArray() });

    /// <summary>The ids of a Series' works the library shows, split by whether they are only catalogue entries; a work in the Vault is left out.</summary>
    public static IEnumerable<Guid> QueryWorkIds(IDbConnection connection, Guid collectionId, bool catalogOnly) =>
        connection.Query<Guid>(
            $"SELECT id FROM works WHERE collection_id = @collection AND COALESCE(is_catalog_only, 0) = @flag AND {VaultSql.NotVaultEntity("works.id")};",
            new { collection = GuidSql.ToBlob(collectionId), flag = catalogOnly ? 1 : 0 });

    /// <summary>The media type of a work; null when there is no such work.</summary>
    public static string? QueryMediaType(IDbConnection connection, Guid workId) =>
        connection.ExecuteScalar<string?>("SELECT media_type FROM works WHERE id = @id;", new { id = GuidSql.ToBlob(workId) });
}
