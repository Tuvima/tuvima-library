using Dapper;
using MediaEngine.Application.ReadServices;
using MediaEngine.Storage;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Pins (health pass D8) for the read service that answers "which Series does this person appear in", written against the unmoved file
/// before the read services moved into the Application module: an unknown person has none, and a credited person has the Series of the
/// works they are credited on.
/// </summary>
public sealed class PersonWorksReadServiceTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_person_works_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;

    public PersonWorksReadServiceTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
    }

    public void Dispose()
    {
        _database.Dispose();
        foreach (var path in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm" })
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // A temp file that cannot be removed is cleaned up by the operating system later.
            }
        }
    }

    [Fact]
    public async Task APersonThatDoesNotExist_HasNoSeries()
    {
        var result = await Service().GetCollectionIdsForPersonAsync(Guid.NewGuid(), CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task APersonWithNoCredits_HasNoSeries()
    {
        var person = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO persons (id, name, created_at) VALUES (@person, 'No Credits', CURRENT_TIMESTAMP);",
                new { person });
        }

        var result = await Service().GetCollectionIdsForPersonAsync(person, CancellationToken.None);

        Assert.Empty(result);
    }

    [Fact]
    public async Task ACreditedPerson_HasTheSeriesOfEachWorkTheyAreCreditedOn_AndNoneFromWorksWithoutASeries()
    {
        var person = Guid.NewGuid();
        var series = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute(
                "INSERT INTO persons (id, name, created_at) VALUES (@person, 'Credited', CURRENT_TIMESTAMP);" +
                "INSERT INTO collections (id, display_name) VALUES (@series, 'A Series');",
                new { person, series });
            Credit(connection, person, collectionId: series);
            Credit(connection, person, collectionId: null);
        }

        var result = await Service().GetCollectionIdsForPersonAsync(person, CancellationToken.None);

        Assert.Equal([series], result.ToArray());
    }

    private PersonWorksReadService Service() => new(new PersonRepository(_database), _database);

    // A work (optionally on a Series) with one file, the person linked to the file and named in the work's cast list.
    private static void Credit(System.Data.IDbConnection connection, Guid person, Guid? collectionId)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        connection.Execute(
            """
            INSERT INTO works (id, media_type, work_kind, collection_id) VALUES (@work, 'Movies', 'standalone', @collectionId);
            INSERT INTO editions (id, work_id) VALUES (@edition, @work);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);
            INSERT INTO person_media_links (media_asset_id, person_id, role) VALUES (@asset, @person, 'Actor');
            INSERT INTO canonical_value_arrays (entity_id, key, ordinal, value) VALUES (@work, 'cast_member', 0, 'Credited');
            """,
            new { work, edition, asset, person, collectionId, hash = Guid.NewGuid().ToString("N"), path = $"/films/{asset:N}.mkv" });
    }
}
