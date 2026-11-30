using Dapper;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.ReadServices;

/// <summary>One primary credit of the library: a person, the file they are credited on and the role.</summary>
public sealed class PersonPrimaryCreditRow
{
    public Guid PersonId { get; init; }
    public Guid AssetId { get; init; }
    public string Role { get; init; } = string.Empty;
}

/// <summary>
/// Reads how people link to pen names, collections and files: the people on either side of an alias, the collections a person has primary
/// credits in, every primary credit, and the people credited on a set of files.
/// </summary>
public sealed class PersonLinkReadRepository(IDatabaseConnection db)
{
    /// <summary>The people on the other side of an alias: the real people of a pen name, or the pen names of a real person.</summary>
    public List<Guid> GetLinkedPersonIds(Guid personId, bool isPseudonym)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = isPseudonym
            ? "SELECT real_person_id FROM person_aliases WHERE pseudonym_person_id = @id"
            : "SELECT pseudonym_person_id FROM person_aliases WHERE real_person_id = @id";
        cmd.Parameters.Add("@id", SqliteType.Blob).Value = GuidSql.ToBlob(personId);

        var linkedIds = new List<Guid>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                linkedIds.Add(GuidSql.FromDb(reader.GetValue(0)));
            }
        }

        return linkedIds;
    }

    /// <summary>The collections a person has a primary credit in.</summary>
    public HashSet<Guid> GetCollectionIdsForPerson(Guid personId)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            -- readiness: membership lookup from a person or collection id to files, not a listing
            SELECT DISTINCT w.collection_id
            FROM primary_person_media_credits primary_credit
            JOIN media_assets ma ON ma.id = primary_credit.media_asset_id
            JOIN editions e      ON e.id  = ma.edition_id
            JOIN works w         ON w.id  = e.work_id
            WHERE primary_credit.person_id = @personId
              AND w.collection_id IS NOT NULL;
            """;
        cmd.Parameters.Add("@personId", SqliteType.Blob).Value = GuidSql.ToBlob(personId);

        var collectionIds = new HashSet<Guid>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                collectionIds.Add(GuidSql.FromDb(reader.GetValue(0)));
            }
        }

        return collectionIds;
    }

    /// <summary>Every primary credit of the library, as (person, file, role).</summary>
    public IReadOnlyList<PersonPrimaryCreditRow> GetPrimaryCredits()
    {
        using var connection = db.CreateConnection();
        return connection.Query<PersonPrimaryCreditRow>(
            "SELECT DISTINCT person_id AS PersonId, media_asset_id AS AssetId, role AS Role FROM primary_person_media_credits;").ToList();
    }

    /// <summary>The ids of every file of every Work in a collection.</summary>
    public List<Guid> GetAssetIdsOfCollection(Guid collectionId) => ReadAssetIds("""
        -- readiness: membership lookup from a person or collection id to files, not a listing
        SELECT ma.id
        FROM media_assets ma
        JOIN editions e ON e.id = ma.edition_id
        JOIN works w    ON w.id = e.work_id
        WHERE w.collection_id = @id;
        """, collectionId);

    /// <summary>The ids of every file of a Work.</summary>
    public List<Guid> GetAssetIdsOfWork(Guid workId) => ReadAssetIds("""
        SELECT ma.id
        FROM media_assets ma
        JOIN editions e ON e.id = ma.edition_id
        WHERE e.work_id = @id;
        """, workId);

    /// <summary>The people credited on the given files.</summary>
    public IReadOnlySet<Guid> GetCanonicalPersonIdsForAssets(Guid[] assetIds)
    {
        using var connection = db.CreateConnection();
        var people = connection.Query<Guid>(
            $"""
            WITH {PersonCreditSql.ScopedCreditsCte("asset_credits", "SELECT unhex(value) FROM json_each(@assetIds)", "work_people_")}
            SELECT DISTINCT person_id FROM asset_credits;
            """,
            new { assetIds = GuidSql.ToJsonHexArray(assetIds) });
        return people.ToHashSet();
    }

    /// <summary>The people credited on the given files that belong to a collection.</summary>
    public IReadOnlySet<Guid> GetCanonicalPersonIdsForCollection(Guid collectionId, Guid[] assetIds)
    {
        using var connection = db.CreateConnection();
        var people = connection.Query<Guid>(
            $"""
            -- readiness: membership lookup from a person or collection id to files, not a listing
            WITH {PersonCreditSql.ScopedCreditsCte("asset_credits", "SELECT unhex(value) FROM json_each(@assetIds)", "collection_people_")}
            SELECT DISTINCT credit.person_id
            FROM asset_credits credit
            JOIN media_assets asset ON asset.id=credit.media_asset_id
            JOIN editions edition ON edition.id=asset.edition_id
            JOIN works work ON work.id=edition.work_id
            LEFT JOIN collection_items item
                ON item.work_id=work.id AND item.collection_id=@collectionId
            WHERE (work.collection_id=@collectionId OR item.collection_id=@collectionId);
            """,
            new
            {
                collectionId,
                assetIds = GuidSql.ToJsonHexArray(assetIds),
            });
        return people.ToHashSet();
    }

    private List<Guid> ReadAssetIds(string query, Guid id)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = query;
        cmd.Parameters.Add("@id", SqliteType.Blob).Value = GuidSql.ToBlob(id);

        var assetIds = new List<Guid>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                assetIds.Add(GuidSql.FromDb(reader.GetValue(0)));
            }
        }

        return assetIds;
    }
}
