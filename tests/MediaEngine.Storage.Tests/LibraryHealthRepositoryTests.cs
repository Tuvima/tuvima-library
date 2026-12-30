using Dapper;
using MediaEngine.Contracts.Review;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Tests;

public sealed class LibraryHealthRepositoryTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"library-health-{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _db;
    private readonly LibraryHealthRepository _health;
    private readonly Guid _provider = Guid.NewGuid();

    public LibraryHealthRepositoryTests()
    {
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(_path);
        _db.InitializeSchema();
        _health = new LibraryHealthRepository(_db);
        using var conn = _db.CreateConnection();
        conn.Execute("INSERT INTO metadata_providers(id,name,version) VALUES(@provider,'Source','1')", new { provider = _provider });
    }

    private Guid Seed(string media, string? current = null, string? display = null)
    {
        var asset = Guid.NewGuid();
        using var conn = _db.CreateConnection();
        conn.Execute("""
            INSERT INTO works(id,media_type,display_overrides_json) VALUES(@work,@media,@display);
            INSERT INTO editions(id,work_id,format_label) VALUES(@edition,@work,'Original');
            INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,library_id)
            VALUES(@asset,@edition,@path,@path,'shared');
            INSERT INTO canonical_values(entity_id,key,value,last_scored_at) VALUES(@asset,'title',@media,'initial');
            INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value)
            VALUES(@claim,@asset,@provider,'description','New detail');
            INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value,is_current)
            VALUES(@old,@asset,@provider,'description','Retired detail',0);
            INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value)
            VALUES(@identity,@asset,@provider,'wikidata_qid','Q100');
            """, new
        {
            asset,
            media,
            display,
            work = Guid.NewGuid(),
            edition = Guid.NewGuid(),
            path = asset.ToString("N"),
            claim = Guid.NewGuid(),
            old = Guid.NewGuid(),
            identity = Guid.NewGuid(),
            provider = _provider
        });
        if (current is not null)
        {
            conn.Execute("""
                INSERT INTO canonical_values(entity_id,key,value,last_scored_at,is_conflicted,needs_review,winning_provider_id)
                VALUES(@asset,'description',@current,'initial',1,1,@provider)
                """, new { asset, current, provider = _provider });
        }
        return asset;
    }

    private Task<HealthReview> Review() => _health.ReviewAsync(0, 0, default);

    private static HealthChange Select(HealthField field, bool replace = false) =>
        new(field.EntityId, field.Key, Assert.Single(field.Alternatives).ClaimId, field.Revision, replace);

    private string? Detail(Guid id)
    {
        using var conn = _db.CreateConnection();
        return conn.ExecuteScalar<string>("SELECT value FROM canonical_values WHERE entity_id=@id AND key='description'", new { id });
    }

    [Fact]
    public async Task BookRepairsKeepSalesCopyOutOfThePreviewAndLeaveSourceEvidenceIntact()
    {
        var id = Seed("Books");
        const string raw = "#1 bestseller! A lighthouse falls silent.";
        using var conn = _db.CreateConnection();
        conn.Execute("UPDATE metadata_claims SET claim_value=@raw WHERE entity_id=@id AND claim_key='description' AND is_current=1", new { raw, id });
        var field = Assert.Single((await Review()).Fields);
        Assert.Equal("A lighthouse falls silent.", Assert.Single(field.Alternatives).Value);
        Assert.Equal(raw, conn.ExecuteScalar<string>("SELECT claim_value FROM metadata_claims WHERE entity_id=@id AND claim_key='description' AND is_current=1", new { id }));
    }

    [Fact]
    public async Task MixedBatchRequiresExplicitReplacementAndRestoresTheOriginalProvenance()
    {
        var book = Seed("Books");
        var movie = Seed("Movies", "Earlier detail");
        var skipped = Seed("Music");
        var list = (await Review()).Fields;
        Assert.Equal(3, list.Length);
        var missing = list.Single(f => f.EntityId == book);
        var existing = list.Single(f => f.EntityId == movie);
        Assert.Equal("Source", existing.Source);
        Assert.Equal("New detail", Assert.Single(missing.Alternatives).Value);
        await Assert.ThrowsAsync<HealthConflictException>(() =>
            _health.ApplyAsync(new([Select(missing), Select(existing)]), default));
        Assert.Null(Detail(book));
        Assert.Empty((await Review()).History);

        var changes = await _health.ApplyAsync(new([Select(missing), Select(existing, true)]), default);
        var batch = changes.First().RepairId;
        Assert.Equal(2, (await Review()).History.Length);
        Assert.Equal("New detail", Detail(book));
        Assert.Equal("New detail", Detail(movie));
        Assert.Null(Detail(skipped));
        await _health.UndoAsync(new(batch, book), default);
        Assert.Null(Detail(book));
        Assert.Equal("New detail", Detail(movie));
        Assert.Single((await Review()).History);
        await _health.UndoAsync(new(batch, null), default);
        Assert.Equal("Earlier detail", Detail(movie));
        Assert.Empty((await Review()).History);
        using var conn = _db.CreateConnection();
        Assert.Equal(1, conn.ExecuteScalar<int>("""
            SELECT count(*) FROM canonical_values WHERE entity_id=@movie AND key='description'
                AND last_scored_at='initial' AND is_conflicted=1 AND needs_review=1 AND winning_provider_id=@provider
            """, new { movie, provider = _provider }));
        Assert.Equal(0, conn.ExecuteScalar<int>("SELECT count(*) FROM metadata_claims WHERE is_current=1 AND is_user_locked=1"));
    }

    [Fact]
    public async Task AManualOverrideOrNewLockedClaimProtectsTheFieldEvenFromAStalePreview()
    {
        var first = Seed("Movies", "Old", """{"description":"My own"}""");
        var second = Seed("Books");
        var list = (await Review()).Fields;
        var mine = list.Single(f => f.EntityId == first);
        var stale = list.Single(f => f.EntityId == second);
        Assert.True(mine.Protected);
        Assert.Equal("My own", mine.Current);
        await Assert.ThrowsAsync<HealthConflictException>(() => _health.ApplyAsync(new([Select(mine, true)]), default));
        using var conn = _db.CreateConnection();
        conn.Execute("""
            INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value,is_user_locked)
            VALUES(@id,@second,@provider,'description','Chosen',1)
            """, new { id = Guid.NewGuid(), second, provider = _provider });
        await Assert.ThrowsAsync<HealthConflictException>(() => _health.ApplyAsync(new([Select(stale)]), default));
        Assert.True((await Review()).Fields.Single(f => f.EntityId == second).Protected);
    }

    [Fact]
    public async Task ConcurrentChangeToLastItemRollsBackWholeUndo()
    {
        var first = Seed("Movies");
        var second = Seed("Books");
        var list = (await Review()).Fields;
        var changes = await _health.ApplyAsync(new([Select(list.Single(f => f.EntityId == first)),
            Select(list.Single(f => f.EntityId == second))]), default);
        using var conn = _db.CreateConnection();
        conn.Execute("UPDATE canonical_values SET value='Another decision' WHERE entity_id=@second AND key='description'", new { second });
        await Assert.ThrowsAsync<HealthConflictException>(() => _health.UndoAsync(new(changes[0].RepairId, null), default));
        Assert.Equal("New detail", Detail(first));
        Assert.Equal("Another decision", Detail(second));
        Assert.Equal(2, (await Review()).History.Length);
    }

    [Fact]
    public async Task InterruptedBatchLeavesNeitherLocksNorPartialReceipts()
    {
        Seed("Books");
        Seed("Movies");
        var list = (await Review()).Fields;
        using var conn = _db.CreateConnection();
        conn.Execute("""
            CREATE TRIGGER interrupt_repair BEFORE INSERT ON library_health_changes
            WHEN EXISTS(SELECT 1 FROM library_health_changes)
            BEGIN SELECT RAISE(ABORT,'interrupted'); END;
            """);
        await Assert.ThrowsAsync<SqliteException>(() => _health.ApplyAsync(new([Select(list[0]), Select(list[1])]), default));
        var review = await Review();
        Assert.Empty(review.History);
        Assert.All(review.Fields, field => { Assert.Null(field.Current); Assert.False(field.Protected); });
    }

    [Fact]
    public async Task VaultChangeHidesHistoryAndBlocksBothWrites()
    {
        var first = Seed("Movies");
        Seed("Books");
        var list = (await Review()).Fields;
        var changes = await _health.ApplyAsync(new([Select(list.Single(f => f.EntityId == first))]), default);
        var other = Select(list.Single(f => f.EntityId != first));
        using var conn = _db.CreateConnection();
        conn.Execute("""
            INSERT INTO vault_libraries(library_id,adults_confirmed_at,created_at,updated_at)
            VALUES('shared',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
            """);
        var review = await Review();
        Assert.Empty(review.Fields);
        Assert.Empty(review.History);
        await Assert.ThrowsAsync<HealthConflictException>(() => _health.ApplyAsync(new([other]), default));
        await Assert.ThrowsAsync<HealthConflictException>(() => _health.UndoAsync(new(changes[0].RepairId, null), default));
    }

    public void Dispose()
    {
        _db.Dispose();
        File.Delete(_path);
    }
}
