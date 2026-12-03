using Dapper;
using MediaEngine.Application.Artwork;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Application.Tests;

/// <summary>
/// Which item owns an asset's cover: a book, audiobook or comic owns its own, anything else uses its parent (a show, an album), and an
/// unknown asset falls back. Pinned before the helper moved out of the connection point (health pass WP19 close-out, D8).
/// </summary>
public sealed class ArtworkOwnerResolverTests : IDisposable
{
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_artwork_owner_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;

    public ArtworkOwnerResolverTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
    }

    [Theory]
    [InlineData("Books")]
    [InlineData("Audiobooks")]
    [InlineData("Comics")]
    public async Task ABookAudiobookOrComic_IsItsOwnArtworkOwner(string mediaType)
    {
        var (parentId, workId, assetId) = Seed(mediaType);

        var owner = await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(assetId, new WorkRepository(_database), CancellationToken.None);

        Assert.Equal(workId, owner);
        Assert.NotEqual(parentId, owner);
    }

    [Theory]
    [InlineData("TV")]
    [InlineData("Music")]
    public async Task AnEpisodeOrTrack_UsesItsParentAsTheArtworkOwner(string mediaType)
    {
        var (parentId, workId, assetId) = Seed(mediaType);

        var owner = await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(assetId, new WorkRepository(_database), CancellationToken.None);

        Assert.Equal(parentId, owner);
        Assert.NotEqual(workId, owner);
    }

    [Fact]
    public async Task AnAssetTheLibraryDoesNotHold_FallsBackToTheGivenOwnerOrToTheAssetItself()
    {
        var unknown = Guid.NewGuid();
        var fallback = Guid.NewGuid();
        var works = new WorkRepository(_database);

        Assert.Equal(fallback, await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(unknown, works, CancellationToken.None, fallback));
        Assert.Equal(unknown, await ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync(unknown, works, CancellationToken.None));
    }

    public void Dispose()
    {
        _database.Dispose();
        using (var pool = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_databasePath}"))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }

        try { File.Delete(_databasePath); } catch (IOException) { }
    }

    private (Guid ParentId, Guid WorkId, Guid AssetId) Seed(string mediaType)
    {
        var parentId = Guid.NewGuid();
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works (id, media_type) VALUES (@parentId, @mediaType);", new { parentId, mediaType });
        connection.Execute("INSERT INTO works (id, media_type, parent_work_id) VALUES (@workId, @mediaType, @parentId);", new { workId, mediaType, parentId });
        connection.Execute("INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);", new { editionId, workId });
        connection.Execute("""
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status)
            VALUES (@assetId, @editionId, @hash, @path, 'Normal');
            """, new { assetId, editionId, hash = assetId.ToString("N"), path = "/library/file" });
        return (parentId, workId, assetId);
    }
}
