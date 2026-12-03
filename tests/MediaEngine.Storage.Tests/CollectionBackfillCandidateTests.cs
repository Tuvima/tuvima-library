using Dapper;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// The start-up collection backfill repairs works that never got a Series or shelf. It must leave alone any work whose
/// identification has not finished (an Engine stopped mid-ingestion and restarted): identification places those works itself,
/// and a pass that ran first would create temporary groups that identification then empties.
/// </summary>
public sealed class CollectionBackfillCandidateTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseConnection _db;

    public CollectionBackfillCandidateTests()
    {
        DapperConfiguration.Configure();
        _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_backfill_candidates_{Guid.NewGuid():N}.db");
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch (IOException) { /* SQLite may retain a pooled handle until test-host exit. */ }
        try { File.Delete(_dbPath); } catch (IOException) { /* Same pooled handle. */ }
    }

    [Theory]
    [InlineData("Queued")]
    [InlineData("RetailSearching")]
    [InlineData("RetailMatched")]
    [InlineData("RetailMatchedNeedsReview")]
    [InlineData("BridgeSearching")]
    [InlineData("QidResolved")]
    [InlineData("Hydrating")]
    [InlineData("UniverseEnriching")]
    public async Task WorkWithUnfinishedIdentityJob_IsNotABackfillCandidate(string jobState)
    {
        var (work, _) = SeedWorkWithAsset(jobState);
        var repository = new CollectionRepository(_db);

        Assert.Equal(0, await repository.CountCollectionBackfillCandidatesAsync());
        var candidates = await repository.GetCollectionBackfillCandidatesAsync(10);
        Assert.DoesNotContain(candidates, candidate => candidate.WorkId == work);
    }

    [Theory]
    [InlineData("Ready")]
    [InlineData("ReadyWithoutUniverse")]
    [InlineData("Failed")]
    [InlineData("RetailNoMatch")]
    [InlineData("QidNoMatch")]
    [InlineData("QidNeedsReview")]
    public async Task WorkWhoseIdentityJobHasFinished_IsStillABackfillCandidate(string jobState)
    {
        var (work, asset) = SeedWorkWithAsset(jobState);
        var repository = new CollectionRepository(_db);

        Assert.Equal(1, await repository.CountCollectionBackfillCandidatesAsync());
        var candidate = Assert.Single(await repository.GetCollectionBackfillCandidatesAsync(10));
        Assert.Equal(work, candidate.WorkId);
        Assert.Equal(asset, candidate.MediaAssetId);
    }

    [Fact]
    public async Task WorkWithNoIdentityJob_IsStillABackfillCandidate()
    {
        var (work, _) = SeedWorkWithAsset(jobState: null);
        var repository = new CollectionRepository(_db);

        var candidate = Assert.Single(await repository.GetCollectionBackfillCandidatesAsync(10));
        Assert.Equal(work, candidate.WorkId);
    }

    [Fact]
    public async Task OnlyTheWorkWithTheUnfinishedJobIsSkipped_WhenFinishedWorksSitBesideIt()
    {
        var (busyWork, _) = SeedWorkWithAsset("Queued");
        var (doneWork, _) = SeedWorkWithAsset("Ready");
        var repository = new CollectionRepository(_db);

        Assert.Equal(1, await repository.CountCollectionBackfillCandidatesAsync());
        var candidates = await repository.GetCollectionBackfillCandidatesAsync(10);
        Assert.Equal([doneWork], candidates.Select(candidate => candidate.WorkId));
        Assert.DoesNotContain(candidates, candidate => candidate.WorkId == busyWork);
    }

    [Fact]
    public async Task WorkIsSkipped_WhenAnyOfItsFilesIsStillBeingIdentified()
    {
        var (work, _) = SeedWorkWithAsset("Ready");
        var secondAsset = Guid.NewGuid();
        using (var conn = _db.CreateConnection())
        {
            var edition = conn.ExecuteScalar<Guid>("SELECT id FROM editions WHERE work_id = @work", new { work });
            conn.Execute(
                "INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,status) VALUES(@asset,@edition,@hash,@path,'Normal');",
                new { asset = secondAsset, edition, hash = secondAsset.ToString(), path = $"{secondAsset}.m4b" });
            conn.Execute(
                "INSERT INTO identity_jobs(id,entity_id,entity_type,media_type,state) VALUES(@id,@asset,'MediaAsset','Audiobooks','RetailSearching');",
                new { id = Guid.NewGuid(), asset = secondAsset });
        }

        var repository = new CollectionRepository(_db);

        Assert.Equal(0, await repository.CountCollectionBackfillCandidatesAsync());
        Assert.Empty(await repository.GetCollectionBackfillCandidatesAsync(10));
    }

    private (Guid Work, Guid Asset) SeedWorkWithAsset(string? jobState)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var conn = _db.CreateConnection();
        conn.Execute(
            "INSERT INTO works(id,media_type) VALUES(@work,'Audiobooks'); INSERT INTO editions(id,work_id) VALUES(@edition,@work);",
            new { work, edition });
        conn.Execute(
            "INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,status) VALUES(@asset,@edition,@hash,@path,'Normal');",
            new { asset, edition, hash = asset.ToString(), path = $"{asset}.m4b" });
        if (jobState is not null)
        {
            conn.Execute(
                "INSERT INTO identity_jobs(id,entity_id,entity_type,media_type,state) VALUES(@id,@asset,'MediaAsset','Audiobooks',@state);",
                new { id = Guid.NewGuid(), asset, state = jobState });
        }

        return (work, asset);
    }
}
