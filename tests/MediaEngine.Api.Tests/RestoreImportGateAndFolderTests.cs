using System.Text.Json.Nodes;
using Dapper;
using MediaEngine.Application.Backups;
using MediaEngine.Contracts.System;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Two promises of a restore (backup and restore spec D24, D25): the first scan waits for the import to end, and a library folder that is
/// not on this computer can be re-pointed (folder paths only) as the restore is scheduled, with everything keyed to the folder following.
/// </summary>
public sealed class RestoreImportGateAndFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-restore-gate-{Guid.NewGuid():N}");

    public RestoreImportGateAndFolderTests() => Directory.CreateDirectory(_root);

    // -- the gate the first scan waits on ------------------------------------------------------------------

    [Fact]
    public async Task TheGate_IsStillClosedWhileTheImportRuns_AndOpensOnlyWhenTheImportStepEnds()
    {
        var (config, dbPath) = NewLibrary("gate-import");
        await StageARestoreAsync(config, dbPath);
        var gate = new RestoreImportGate();
        var openDuringImport = new List<bool>();
        using var fresh = BackupTestKit.OpenStore(dbPath);
        var importer = new PendingRestoreImportService(
            new BackupRestoreRepository(fresh),
            BackupTestKit.Codec(),
            config,
            TimeProvider.System,
            NullLogger<PendingRestoreImportService>.Instance,
            new BackupTestKit.NoRestoredServerKey(),
            gate,
            // Runs once the import has committed, still inside the import step: the scan must not have been let go yet.
            removeStagedFolder: folder =>
            {
                openDuringImport.Add(gate.IsOpen);
                Directory.Delete(folder, recursive: true);
            });
        var scanStarted = gate.WaitUntilOpenAsync(CancellationToken.None);

        Assert.False(gate.IsOpen);
        Assert.False(scanStarted.IsCompleted);

        var outcome = importer.ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.Imported, outcome);
        Assert.Equal([false], openDuringImport);
        Assert.True(gate.IsOpen);
        await scanStarted.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void TheGate_Opens_WhenNothingWasWaitingToBeImported()
    {
        var (config, dbPath) = NewLibrary("gate-nothing");
        var gate = new RestoreImportGate();
        using var database = BackupTestKit.OpenStore(dbPath);

        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(database), BackupTestKit.Codec(), config, TimeProvider.System,
            NullLogger<PendingRestoreImportService>.Instance, new BackupTestKit.NoRestoredServerKey(), gate).ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.NothingPending, outcome);
        Assert.True(gate.IsOpen);
    }

    [Fact]
    public void TheGate_Opens_WhenTheImportFails_SoTheLibraryIsNotHeldBackForever()
    {
        var (config, dbPath) = NewLibrary("gate-failed");
        File.WriteAllText(Path.Combine(config, ".restore-import.json"), "{ not a marker");
        var gate = new RestoreImportGate();
        using var database = BackupTestKit.OpenStore(dbPath);

        var outcome = new PendingRestoreImportService(
            new BackupRestoreRepository(database), BackupTestKit.Codec(), config, TimeProvider.System,
            NullLogger<PendingRestoreImportService>.Instance, new BackupTestKit.NoRestoredServerKey(), gate).ImportIfPending();

        Assert.Equal(PendingRestoreImportOutcome.Failed, outcome);
        Assert.True(gate.IsOpen);
    }

    // -- re-pointing a library folder ----------------------------------------------------------------------

    [Fact]
    public async Task ARestore_RepointsTheLibraryFolders_AndKeepsTheFolderIdsAndPauses()
    {
        var (config, dbPath) = NewLibrary("repoint");
        var movedTo = Directory.CreateDirectory(Path.Combine(_root, "now-here")).FullName;
        var oldMovies = Path.Combine(_root, "old-drive", "Movies");
        WriteLibraries(config, ("movies", [(oldMovies, true), (Path.Combine(oldMovies, "Kids"), false)]));
        string archiveName;
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            archiveName = Path.GetFileName(await BackupTestKit.Service(database, config).CreateAsync(CancellationToken.None));
        }

        ScheduleRestoreResultDto scheduled;
        // The data store is closed before the restore is applied, as it is at start-up: on Windows an open handle blocks the move aside.
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            var service = BackupTestKit.Service(database, config);
            var asked = service.FindMissingFolders(archiveName);
            Assert.Equal([oldMovies], asked.Select(folder => folder.Path));

            scheduled = service.ScheduleRestore(archiveName, folderMoves: [new RestoreFolderMoveDto(oldMovies, movedTo)]);
        }

        DatabaseBackupService.ApplyPendingRestore(config, dbPath);

        var sources = JsonNode.Parse(File.ReadAllText(Path.Combine(config, "libraries.json")))!["libraries"]![0]!["sources"]!.AsArray();
        Assert.Equal(2, scheduled.FoldersRepointed);
        Assert.Equal(movedTo, sources[0]!["path"]!.GetValue<string>());
        Assert.Equal(Path.Combine(movedTo, "Kids"), sources[1]!["path"]!.GetValue<string>());

        // Only the paths moved: each folder keeps its id (so its first check, fixes and progress follow it) and a paused folder stays paused.
        Assert.Equal("source-0", sources[0]!["id"]!.GetValue<string>());
        Assert.Equal("source-1", sources[1]!["id"]!.GetValue<string>());
        Assert.True(sources[0]!["scan_enabled"]!.GetValue<bool>());
        Assert.False(sources[1]!["scan_enabled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AFolderThatIsSkipped_KeepsItsOldPath_AndIsCountedAsOffline()
    {
        var (config, dbPath) = NewLibrary("skipped");
        var oldMovies = Path.Combine(_root, "old-drive", "Movies");
        var here = Directory.CreateDirectory(Path.Combine(_root, "present")).FullName;
        WriteLibraries(config, ("movies", [(oldMovies, true), (here, true)]));
        string archiveName;
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            archiveName = Path.GetFileName(await BackupTestKit.Service(database, config).CreateAsync(CancellationToken.None));
        }

        ScheduleRestoreResultDto scheduled;
        // The data store is closed before the restore is applied, as it is at start-up: on Windows an open handle blocks the move aside.
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            scheduled = BackupTestKit.Service(database, config).ScheduleRestore(archiveName);
        }

        DatabaseBackupService.ApplyPendingRestore(config, dbPath);

        var sources = JsonNode.Parse(File.ReadAllText(Path.Combine(config, "libraries.json")))!["libraries"]![0]!["sources"]!.AsArray();
        Assert.Equal(oldMovies, sources[0]!["path"]!.GetValue<string>());
        Assert.Equal(0, scheduled.FoldersRepointed);
        Assert.Equal(2, scheduled.FoldersToScan);
        Assert.Equal(1, scheduled.FoldersOffline);
    }

    [Fact]
    public async Task AnAnswerThatCannotBeTaken_RefusesTheRestoreWithOneSentence_AndLeavesNothingScheduled()
    {
        var (config, dbPath) = NewLibrary("refused");
        var oldMovies = Path.Combine(_root, "old-drive", "Movies");
        WriteLibraries(config, ("movies", [(oldMovies, true)]));
        string archiveName;
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            archiveName = Path.GetFileName(await BackupTestKit.Service(database, config).CreateAsync(CancellationToken.None));
        }

        var service = ServiceFor(config, dbPath);
        var refused = Assert.Throws<InvalidOperationException>(() =>
            service.ScheduleRestore(archiveName, folderMoves: [new RestoreFolderMoveDto(oldMovies, Path.Combine(_root, "not-there"))]));

        Assert.Contains("could not be found on this computer", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(config, ".restore-pending.json")));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(config, "backups"), "pending-*"));
    }

    [Fact]
    public async Task TheSetupLook_ListsTheMissingFolders_BeforeAnythingIsRestored()
    {
        var (config, dbPath) = NewLibrary("setup-look");
        var oldMovies = Path.Combine(_root, "old-drive", "Movies");
        WriteLibraries(config, ("movies", [(oldMovies, true)]));
        string path;
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            path = await BackupTestKit.Service(database, config).CreateAsync(CancellationToken.None);
        }

        using var second = BackupTestKit.OpenStore(Path.Combine(_root, "setup-look-second.db"));
        var service = BackupTestKit.Service(second, Path.Combine(_root, "setup-look-second-config"));
        await using var stream = File.OpenRead(path);

        var inspection = await service.UploadAndInspectAsync(stream, "backup.zip", new OnboardingRepository(second), CancellationToken.None);

        var folder = Assert.Single(inspection.MissingFolders!);
        Assert.Equal(oldMovies, folder.Path);
        Assert.Equal("Movies", folder.LibraryName);
    }

    // -- helpers -------------------------------------------------------------------------------------------

    private DatabaseBackupService ServiceFor(string config, string dbPath)
    {
        var database = BackupTestKit.OpenStore(dbPath);
        _open.Add(database);
        return BackupTestKit.Service(database, config);
    }

    private readonly List<DatabaseConnection> _open = [];

    private async Task StageARestoreAsync(string config, string dbPath)
    {
        string name;
        using (var database = BackupTestKit.OpenStore(dbPath))
        {
            using var connection = database.CreateConnection();
            connection.Execute(
                "INSERT INTO profiles(id,display_name,avatar_color,role,created_at) VALUES(@id,'Maya','#7C4DFF','Administrator',@now);",
                new { id = Guid.NewGuid(), now = "2026-10-21T12:00:00.0000000+00:00" });
            var service = BackupTestKit.Service(database, config);
            name = Path.GetFileName(await service.CreateAsync(CancellationToken.None));
            service.ScheduleRestore(name);
        }

        DatabaseBackupService.ApplyPendingRestore(config, dbPath);
    }

    private (string Config, string DbPath) NewLibrary(string name)
    {
        var config = Path.Combine(_root, name + "-config");
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "core.json"), "{}");
        return (config, Path.Combine(_root, name + ".db"));
    }

    private static void WriteLibraries(string config, (string Id, (string Path, bool Scan)[] Folders) library)
    {
        var sources = new JsonArray();
        var counter = 0;
        foreach (var folder in library.Folders)
        {
            sources.Add(new JsonObject
            {
                ["id"] = "source-" + counter++,
                ["path"] = folder.Path,
                ["management_mode"] = "existing_library",
                ["scan_enabled"] = folder.Scan,
            });
        }

        var libraries = new JsonObject
        {
            ["schema_version"] = "10.0",
            ["libraries"] = new JsonArray(new JsonObject { ["id"] = library.Id, ["name"] = "Movies", ["kind"] = "catalogued", ["sources"] = sources }),
        };
        File.WriteAllText(Path.Combine(config, "libraries.json"), libraries.ToJsonString());
    }

    public void Dispose()
    {
        foreach (var database in _open)
        {
            database.Dispose();
        }

        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // A temporary folder that is still locked is cleaned up by the operating system later; it must not fail the run.
        }
    }
}
