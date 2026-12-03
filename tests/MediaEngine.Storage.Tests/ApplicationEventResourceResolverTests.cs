using Dapper;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Events;
using MediaEngine.TestSupport;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// The one question the outside event list asks of an item: which library and which area (Read, Watch, Listen) does it sit in.
/// Senders pass whichever id they hold: a file's id (a new file) or the title's Work id (a manual save, a retail match), so both must answer.
/// </summary>
public sealed class ApplicationEventResourceResolverTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_event_resolver_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly ApplicationEventResourceResolver _resolver;

    public ApplicationEventResourceResolverTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _resolver = new ApplicationEventResourceResolver(_database);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    [Fact]
    public async Task Resolve_AFilesId_AnswersWithItsLibraryAndArea()
    {
        var library = Guid.NewGuid();
        var (_, assetId) = AddTitle("Movies", library);

        var provenance = await _resolver.ResolveAsync(assetId);

        Assert.Equal(new ApplicationEventResourceProvenance(library, AccountFeatureId.Watch), provenance);
    }

    [Fact]
    public async Task Resolve_ATitlesWorkId_AnswersWithTheLibraryAndAreaOfItsFile()
    {
        var library = Guid.NewGuid();
        var (workId, _) = AddTitle("Books", library);

        var provenance = await _resolver.ResolveAsync(workId);

        Assert.Equal(new ApplicationEventResourceProvenance(library, AccountFeatureId.Read), provenance);
    }

    [Fact]
    public async Task Resolve_ATitleWhoseFilesHaveNoLibraryYet_AnswersNothing()
    {
        var (workId, assetId) = AddTitle("Music", library: null);

        Assert.Null(await _resolver.ResolveAsync(workId));
        Assert.Null(await _resolver.ResolveAsync(assetId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resolve_ATitleWithFilesInAVaultLibraryAndAnOrdinaryOne_AnswersWithTheVaultLibrary(bool vaultSortsFirst)
    {
        // Either library may sort first; the Vault one must win, so the producer drops the title's events (Videos spec D17).
        var low = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var high = Guid.Parse("ffffffff-0000-0000-0000-000000000001");
        var (vault, ordinary) = vaultSortsFirst ? (low, high) : (high, low);
        MakeVaultLibrary(vault);
        var (workId, _) = AddTitle("Movies", ordinary);
        AddFileToTitle(workId, vault);

        var provenance = await _resolver.ResolveAsync(workId);

        Assert.Equal(vault, provenance?.LibraryId);
    }

    [Fact]
    public async Task HoldsFiles_IsTrueForAFileAndATitleWithFiles_AndFalseForAnythingElse()
    {
        var (workId, assetId) = AddTitle("Movies", Guid.NewGuid());

        Assert.True(await _resolver.HoldsFilesAsync(assetId));
        Assert.True(await _resolver.HoldsFilesAsync(workId));
        Assert.False(await _resolver.HoldsFilesAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Resolve_AnIdNothingHolds_AnswersNothing()
    {
        Assert.Null(await _resolver.ResolveAsync(Guid.NewGuid()));
    }

    private void MakeVaultLibrary(Guid library)
    {
        var admin = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO profiles(id,display_name,avatar_color,role,created_at) VALUES(@admin,'Admin','#7C4DFF','Administrator',@now);",
            new { admin, now });
        connection.Execute(
            "INSERT INTO vault_libraries(library_id, lookup_source, lookup_server_id, adults_confirmed_at, created_by_profile_id, created_at, updated_at) VALUES(@id,'none',NULL,@now,@admin,@now,@now);",
            new { id = library.ToString("D"), admin, now });
    }

    private void AddFileToTitle(Guid workId, Guid library)
    {
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Copy');
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id)
            VALUES (@assetId, @editionId, @hash, @path, @library);
            """,
            new
            {
                workId,
                editionId,
                assetId,
                hash = Guid.NewGuid().ToString("N"),
                path = Path.Combine(Path.GetTempPath(), "event-resolver", assetId.ToString("N")),
                library = library.ToString("D"),
            });
    }

    private (Guid WorkId, Guid AssetId) AddTitle(string mediaType, Guid? library)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, collection_id, media_type, work_kind) VALUES (@workId, NULL, @mediaType, 'standalone');
            INSERT INTO editions (id, work_id, format_label) VALUES (@editionId, @workId, 'Edition');
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, library_id)
            VALUES (@assetId, @editionId, @hash, @path, @library);
            """,
            new
            {
                workId,
                editionId,
                assetId,
                mediaType,
                hash = Guid.NewGuid().ToString("N"),
                path = Path.Combine(Path.GetTempPath(), "event-resolver", assetId.ToString("N")),
                library = library?.ToString("D"),
            });
        return (workId, assetId);
    }
}
