using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Api.Services;
using MediaEngine.Application.Backups;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Schema.Upgrades;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Api.Tests;

public sealed partial class BackupRestoreFlowTests
{
    [Fact]
    public async Task WorldUpgradeAndPortableRestoreKeepManualUndoButNeverReactivateApprovals()
    {
        var (config, path) = NewLibrary("world");
        var owner = Guid.NewGuid();
        var library = Guid.NewGuid();
        var receipt = Guid.NewGuid();
        var service = Guid.NewGuid();
        DapperConfiguration.Configure();
        using (var old = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            old.Open();
            old.Execute("PRAGMA foreign_keys=ON");
            var steps = DataStoreUpgradeCatalog.ForProduct().Where(s => s.Number <= 131).ToList();
            new DataStoreUpgradeRunner().Run(old, steps, new() { Clock = TimeProvider.System, EngineVersion = "test" });
            old.Execute("""
                INSERT INTO profiles(id,display_name,avatar_color,role,created_at)
                    VALUES(@owner,'Owner','#445566','Administrator',@now);
                INSERT INTO private_world_drafts VALUES(@owner,'lookup/test','v1','synthetic-preview-canary',NULL);
                INSERT INTO ai_services(id,name,origin,model,direct) VALUES(@service,'Test','http://127.0.0.1:56123','fake',1);
                INSERT INTO ai_service_access VALUES(@service,'synthetic-access-canary',unixepoch()+600);
                """, new { owner, service, now = Now });
        }

        Guid Seed(DatabaseConnection database)
        {
            var row = AddMovie(database, "Test voyage", "fixture-hash", "tt0000123", "345", 7500);
            using var sql = database.CreateConnection();
            sql.Execute("UPDATE media_assets SET library_id=@id WHERE id=@asset", new { id = library.ToString(), asset = row.Asset });
            return row.Asset;
        }

        Task<PrivateWorld?> Guide(DatabaseConnection db, Guid asset, CrewEdit? edit = null) =>
            new PrivateWorldService(db).ExecuteAsync(asset, edit, () => Task.FromResult<Guid?>(owner),
                id => Task.FromResult(id == asset), default);

        using var wire = new WorldWire();
        void Off(DatabaseConnection db)
        {
            var host = new WorldRuntimeHost(db, new AiRoutingRepository(db),
                new LmStudioClient(() => throw new InvalidOperationException()), wire, TimeProvider.System);
            Assert.False(host.Active(WorldPurpose.Draft));
            Assert.False(host.Active(WorldPurpose.Question));
            Assert.Null(host.Drafts().Access(owner, library));
        }

        Guid original;
        using (var upgraded = BackupTestKit.OpenStore(path))
        {
            Off(upgraded);
            original = Seed(upgraded);
            var first = await Guide(upgraded, original);
            var saved = await Guide(upgraded, original, new(first!.Version, receipt, Name: "Ira", Vessel: "Dawn",
                Type: "spacecraft", Role: "captain", Reference: "Opening", Confirmed: true, Introduction: true));
            Assert.Equal(receipt, saved!.Receipt);
        }
        using (var restarted = BackupTestKit.OpenStore(path))
        {
            Off(restarted);
            Assert.Equal(2, (await Guide(restarted, original))!.Links.Length);
            var backup = BackupTestKit.Service(restarted, config);
            backup.ScheduleRestore(Path.GetFileName(await backup.CreateAsync(default)));
        }

        DatabaseBackupService.ApplyPendingRestore(config, path);
        using var restored = BackupTestKit.OpenStore(path);
        Assert.Equal(PendingRestoreImportOutcome.Imported, BackupTestKit.Importer(restored, config).ImportIfPending());
        Off(restored);
        using var check = restored.CreateConnection();
        Assert.Equal(0, check.ExecuteScalar<int>("SELECT COUNT(*) FROM ai_service_access"));
        Assert.Equal(0, check.ExecuteScalar<int>("SELECT COUNT(*) FROM private_world_drafts"));
        var returned = Seed(restored);
        new WaitingPersonalStateRepository(restored).RunPass(DateTimeOffset.UtcNow.AddMinutes(1), 100, 90);
        var manual = await Guide(restored, returned);
        Assert.Equal(2, manual!.Links.Length);
        Assert.All(manual.Links, link => Assert.Equal(receipt, link.Id));
        var undone = await Guide(restored, returned, new(manual.Version, Guid.NewGuid(), Undo: receipt, Confirmed: true));
        Assert.Empty(undone!.Links);
        Assert.Equal(0, wire.Posts);
    }
}
