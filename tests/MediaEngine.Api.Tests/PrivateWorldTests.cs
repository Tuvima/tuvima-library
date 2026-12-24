using System.Text.Json;
using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Api.Tests;

public sealed class PrivateWorldTests
{
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _work = Guid.NewGuid();
    private readonly Guid _library = Guid.NewGuid();
    private StoryAccount Scope => new(_owner, _library, _work, _work);
    private PrivateWorld Read(WorldFile file, params WorldChange[] rows) =>
        PrivateWorldEndpoints.Prepare(Scope, file, rows, null, DateTimeOffset.UtcNow, out _);
    private static CrewEdit Example(string version) => new(version, Guid.NewGuid(), Name: "James Holden",
        Vessel: "Canterbury", Type: "spacecraft", Role: "executive_officer", Reference: "Chapter one",
        Confirmed: true, Introduction: true);
    private PrivateWorld Save(WorldFile file, WorldChange[] rows, CrewEdit edit, out WorldChange? row) =>
        PrivateWorldEndpoints.Prepare(Scope, file, rows, edit, DateTimeOffset.UtcNow, out row);

    [Theory]
    [InlineData("Books")]
    [InlineData("Movies")]
    public async Task OfflineSaveRestartRollbackRaceAndUndo(string media)
    {
        DapperConfiguration.Configure();
        var path = Path.Combine(Path.GetTempPath(), $"private-world-{Guid.NewGuid():N}.db");
        var restore = path + ".copy";
        try
        {
            var asset = Guid.NewGuid();
            var edition = Guid.NewGuid();
            var work = _work;
            var library = _library.ToString();
            PrivateWorld result;
            CrewEdit edit;
            using (var db = new DatabaseConnection(path))
            {
                db.InitializeSchema();
                using var sql = db.CreateConnection();
                sql.Execute("INSERT INTO profiles(id,display_name,created_at) VALUES(@owner,'Author',datetime('now'))", new { owner = _owner });
                sql.Execute("""
                    INSERT INTO works (id, media_type, wikidata_match_locked) VALUES (@work,@media,1);
                    INSERT INTO editions (id,work_id) VALUES (@edition,@work);
                    INSERT INTO media_assets (id,edition_id,library_id,content_hash,file_path_root)
                        VALUES (@asset,@edition,@library,'test','synthetic');
                    """, new { asset, edition, work, media, library });
                using var first = new PrivateWorldStore(db);
                using var second = new PrivateWorldStore(db);
                first.Observe();
                second.Observe();
                var file = first.Resolve(work, _owner)!;
                Assert.Equal(asset, file.Asset);
                Assert.Equal(file, first.Resolve(asset, _owner));
                Assert.Null(first.Resolve(Guid.NewGuid(), _owner));
                edit = Example(Read(file).Version);
                result = Save(file, [], edit, out var row);
                Assert.Empty(first.Read(file, _owner));
                Assert.NotNull(row);
                Assert.Equal(2, result.Links.Length);
                Assert.Equal(result.Links[0].From, result.Links[1].To);
                Assert.Equal(result.Links[0].To, result.Links[1].From);
                sql.Execute("CREATE TRIGGER break_save AFTER INSERT ON private_world_changes BEGIN SELECT RAISE(ABORT,'interrupted'); END;");
                first.Observe();
                await Assert.ThrowsAsync<SqliteException>(() => first.AppendAsync(file, _owner, row, default));
                Assert.Empty(first.Read(file, _owner));
                sql.Execute("DROP TRIGGER break_save");
                first.Observe();
                second.Observe();
                var race = await Task.WhenAll(first.AppendAsync(file, _owner, row, default),
                    second.AppendAsync(file, _owner, row, default));
                Assert.Single(race, success => success);
                Assert.Single(first.Read(file, _owner));
                Assert.Empty(first.Read(file, Guid.NewGuid()));
                using var copy = new SqliteConnection($"Data Source={restore}");
                copy.Open();
                sql.BackupDatabase(copy);
            }

            foreach (var dbFile in new[] { path, restore })
            {
                using var reopened = new DatabaseConnection(dbFile);
                reopened.InitializeSchema();
                using var store = new PrivateWorldStore(reopened);
                using var sql = reopened.CreateConnection();
                sql.Execute("UPDATE works SET wikidata_qid='Q123' WHERE id=@work; INSERT INTO editions(id,work_id) VALUES(@id,@work)",
                    new { work, id = Guid.NewGuid() });
                var file = store.Resolve(work, _owner)!;
                var rows = store.Read(file, _owner).ToArray();
                var replay = Save(file, rows, edit, out var retry);
                Assert.Null(retry);
                Assert.Equal(result.Guide, replay.Guide);
                Assert.Equal(result.Receipt, replay.Receipt);
                Assert.Equal(result.Links, replay.Links);
                Assert.NotNull(Save(file, rows, edit with { Operation = Guid.NewGuid() }, out _).Error);
                Assert.NotNull(Save(file, rows, edit with { Name = "Changed" }, out _).Error);
                var undo = new CrewEdit(replay.Version, Guid.NewGuid(), edit.Operation);
                var undone = Save(file, rows, undo, out var reversal);
                Assert.Empty(undone.Links);
                store.Observe();
                Assert.True(await store.AppendAsync(file, _owner, reversal!, default));
                Assert.Empty(Read(file, store.Read(file, _owner).ToArray()).Links);
                Assert.Equal(1, sql.ExecuteScalar<int>("SELECT wikidata_match_locked FROM works WHERE id=@work", new { work }));
                Assert.Equal("synthetic", sql.ExecuteScalar<string>("SELECT file_path_root FROM media_assets WHERE id=@asset", new { asset }));
                store.Observe();
                sql.Execute("UPDATE media_assets SET content_hash='replaced' WHERE id=@asset", new { asset });
                Assert.False(store.Unchanged);
                Assert.Empty(store.Read(store.Resolve(work, _owner)!, _owner));
                sql.Execute("UPDATE media_assets SET is_orphaned=1 WHERE id=@asset", new { asset });
                Assert.Null(store.Resolve(work, _owner));
            }
        }
        finally
        {
            foreach (var file in new[] { path, restore })
            {
                TestTemp.ReleaseSqlitePool(file);
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    File.Delete(file + suffix);
                }
            }
        }
    }

    [Fact]
    public void RewindExcludesEntriesEvidenceAndCounts()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid(), Position = 55 };
        var edit = Example(Read(file).Version) with { Introduction = false, Reveal = 55 };
        var visible = Save(file, [], edit, out var row);
        Assert.Equal(2, visible.Links.Length);
        foreach (var position in new double?[] { null, 0, 54.99 })
        {
            var early = Read(file with { Position = position }, row!);
            Assert.Null(early.Guide);
            Assert.Empty(early.Links);
            var bytes = JsonSerializer.Serialize(early);
            foreach (var marker in new[] { "Holden", "Canterbury", "Chapter one", edit.Operation.ToString() })
            {
                Assert.DoesNotContain(marker, bytes, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void DuplicateRequiresExplicitReuseAndIndependentEvidenceSurvivesUndo()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid() };
        var initial = Example(Read(file).Version);
        var one = Save(file, [], initial, out var first);
        var next = Example(one.Version);
        Assert.NotNull(Save(file, [first!], next, out _).Error);
        next = next with { Character = first!.Character, Craft = first.Craft };
        Assert.NotNull(Save(file, [first], next, out _).Error);
        var two = Save(file, [first], next with { Reference = "Independent evidence" }, out var second);
        Assert.Equal(4, two.Links.Length);
        var left = Save(file, [first, second!], new(two.Version, Guid.NewGuid(), initial.Operation), out _);
        Assert.Equal(2, left.Links.Length);
        Assert.All(left.Links, link => Assert.Equal("Independent evidence", link.Reference));
        Assert.Equal(one.Guide, left.Guide);
        Assert.Equal(first.Craft, second!.Craft);
    }

    [Fact]
    public void OnlyExplicitQualifiedSupportedEditsAreAccepted()
    {
        var file = new WorldFile { Work = _work, Edition = Guid.NewGuid() };
        var edit = Example(Read(file).Version);
        foreach (var bad in new[] { edit with { Reference = " " }, edit with { Type = "ship" },
            edit with { Confirmed = false }, edit with { Character = Guid.NewGuid() },
            edit with { Introduction = false }, edit with { Reveal = 10 }, edit with { Role = "made_up" } })
        {
            Assert.NotNull(Save(file, [], bad, out var change).Error);
            Assert.Null(change);
        }
    }
}
