using System.Text.Json;
using Dapper;
using MediaEngine.Api.Services;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Contracts.Ingestion;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Services;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The daily check for missing files leaves a file that Library is moving right now alone (batched write-back D11): its record is not
/// deleted while its file is between the old place and the new one, and a file that really is gone is still cleaned up.
/// </summary>
public sealed class LibraryReconciliationMoveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_reconcile_move_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly MediaFileWriteIntentRepository _intents;
    private readonly Guid _work = Guid.NewGuid();
    private readonly Guid _edition = Guid.NewGuid();

    public LibraryReconciliationMoveTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _intents = new MediaFileWriteIntentRepository(_database);
        var work = _work;
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id,media_type,work_kind) VALUES(@work,'Music','child');", new { work });
        connection.Execute("INSERT INTO editions(id,work_id) VALUES(@edition,@work);", new { edition = _edition, work });
    }

    public void Dispose()
    {
        _configuration.Dispose();
        TestTemp.ReleaseSqlitePool(Path.Combine(_root, "library.db"));
        try { _database.Dispose(); } catch (ObjectDisposedException) { /* Already closed by the pool sweep. */ }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { /* The OS temp sweep removes it. */ }
    }

    [Fact]
    public async Task AFileInTheMiddleOfAMove_IsNotTreatedAsMissing_AndItsRecordIsKept()
    {
        var moving = AddAsset(Path.Combine(_root, "old", "song.flac"));
        var gone = AddAsset(Path.Combine(_root, "old", "really-gone.flac"));
        await RequestMoveAsync(moving);

        // The file has left its old place and Library has not followed yet: the old path no longer exists.
        var result = await CreateService().ReconcileAsync();

        Assert.Equal(1, result.MissingCount);
        Assert.True(AssetExists(moving));
        Assert.False(AssetExists(gone));
    }

    [Fact]
    public async Task WithoutAMoveInProgress_AFileThatIsGone_IsStillCleanedUp()
    {
        var asset = AddAsset(Path.Combine(_root, "old", "song.flac"));

        var result = await CreateService().ReconcileAsync();

        Assert.Equal(1, result.MissingCount);
        Assert.False(AssetExists(asset));
    }

    [Fact]
    public async Task UnregisteredArrivalProtectsTheOldRecordAndReadOnlySidecar()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "music")).FullName;
        // Keep this source verifiable so the arrival check itself has to protect the moved file.
        var sibling = Path.Combine(source, "sibling.flac");
        File.WriteAllText(sibling, "sibling");
        AddAsset(sibling, Hashing.Sha256Hex("sibling"));
        var arrival = Path.Combine(source, "renamed.flac");
        await File.WriteAllTextAsync(arrival, "the same bytes at their new path");
        var hash = (await new MediaEngine.Ingestion.AssetHasher().ComputeAsync(arrival, default)).Hex;
        var original = AddAsset(Path.Combine(source, "old.flac"));
        var sidecar = Path.Combine(source, "library.xml");
        await File.WriteAllTextAsync(sidecar, "<library/>");
        using (var db = _database.CreateConnection())
        {
            db.Execute("UPDATE media_assets SET content_hash = @hash WHERE id = @original", new { hash, original });
        }

        ConfigureSource(source, Guid.NewGuid().ToString("D"), vault: false);

        var result = await CreateService().ReconcileAsync();
        Assert.Equal(0, result.MissingCount);
        Assert.True(AssetExists(original));
        Assert.Equal("<library/>", await File.ReadAllTextAsync(sidecar));
    }

    [Fact]
    public async Task ARecordOwnedByAnUnresolvedLibraryIsRetained()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_root, "share")).FullName;
        var id = AddAsset(Path.Combine(empty, "missing.flac"));
        using (var db = _database.CreateConnection())
        {
            db.Execute("UPDATE media_assets SET library_id=@library WHERE id=@id", new { library = Guid.NewGuid().ToString("D"), id });
        }

        var result = await CreateService().ReconcileAsync();
        Assert.Equal(0, result.MissingCount);
        Assert.True(AssetExists(id));
    }

    [Fact]
    public async Task AVerifiedSourceCannotAuthorizeRemovalOfAnotherSourcesLastRecord()
    {
        var online = Directory.CreateDirectory(Path.Combine(_root, "online")).FullName;
        var empty = Directory.CreateDirectory(Path.Combine(_root, "empty")).FullName;
        ConfigureSource(online, Guid.NewGuid().ToString("D"), vault: false);
        var libraries = _configuration.LoadLibraries();
        libraries.Libraries.Single().Sources.Add(new LibrarySourceConfig
        {
            Id = Guid.NewGuid().ToString("D"),
            Path = empty,
            ManagementMode = LibrarySourceManagementModes.ExistingLibrary,
        });
        _configuration.SaveLibraries(libraries);

        var survivor = Path.Combine(online, "known.flac");
        File.WriteAllText(survivor, "known");
        AddAsset(survivor, Hashing.Sha256Hex("known"));
        var deleted = AddAsset(Path.Combine(online, "deleted.flac"));
        var last = AddAsset(Path.Combine(empty, "last.flac"));

        var result = await CreateService().ReconcileAsync();
        Assert.Equal(1, result.MissingCount);
        Assert.False(AssetExists(deleted));
        Assert.True(AssetExists(last));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AnUnmountedShare_KeepsEveryRecordUntilKnownFilesReturn(bool vault, bool paused)
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "share")).FullName;
        var libraryId = Guid.NewGuid().ToString("D");
        ConfigureSource(source, libraryId, vault, paused);
        var album = Directory.CreateDirectory(Path.Combine(source, "album")).FullName;
        var ids = Enumerable.Range(0, 32).Select(index =>
        {
            var path = Path.Combine(album, $"{index}.flac");
            File.WriteAllText(path, $"track {index}");
            return AddAsset(path, Hashing.Sha256Hex($"track {index}"));
        }).ToArray();
        using (var db = _database.CreateConnection())
        {
            db.Execute("UPDATE media_assets SET library_id = @libraryId", new { libraryId });
            if (vault)
            {
                db.Execute("""
                    INSERT INTO vault_libraries(library_id,lookup_source,adults_confirmed_at,created_at,updated_at)
                    VALUES(@libraryId,'none',@now,@now,@now);
                    """, new { libraryId, now = DateTimeOffset.UtcNow.ToString("O") });
            }
        }

        var profile = Guid.NewGuid();
        var asset = ids[1];
        using (var db = _database.CreateConnection())
        {
            db.Execute("""
                UPDATE works SET wikidata_match_locked=1, wikidata_qid='Q123' WHERE id=@work;
                INSERT INTO profiles(id, display_name, created_at) VALUES(@profile,'Listener',@now);
                INSERT INTO user_states(user_id,asset_id,progress_pct) VALUES(@profile,@asset,42);
                INSERT INTO consumption_history(id,profile_id,asset_id,session_key,experience,started_at,updated_at,progress_pct)
                    VALUES(randomblob(16),@profile,@asset,'play','listen',@now,@now,42);
                INSERT INTO audiobook_bookmarks(id,profile_id,work_id,asset_id,position_seconds,created_at)
                    VALUES(randomblob(16),@profile,@work,@asset,123,@now);
                """, new { profile, asset, work = _work, now = DateTimeOffset.UtcNow.ToString("O") });
        }

        void AssertStateKept()
        {
            using var db = _database.CreateConnection();
            Assert.Equal(1, db.ExecuteScalar<int>("""
                SELECT count(*) FROM media_assets a JOIN editions e ON e.id=a.edition_id
                JOIN works w ON w.id=e.work_id
                JOIN user_states u ON u.asset_id=a.id AND u.user_id=@profile
                JOIN consumption_history h ON h.asset_id=a.id AND h.profile_id=@profile
                JOIN audiobook_bookmarks b ON b.asset_id=a.id AND b.profile_id=@profile AND b.work_id=w.id
                WHERE a.id=@asset AND e.id=@edition AND w.id=@work AND w.wikidata_match_locked=1 AND w.wikidata_qid='Q123'
                  AND u.progress_pct=42 AND h.session_key='play' AND h.progress_pct=42 AND b.position_seconds=123
                """, new { profile, asset, work = _work, edition = _edition }));
        }

        IReconciliationService service = CreateService();
        var detached = Path.Combine(_root, "disconnected");
        Directory.Move(source, detached);
        await service.ReconcileAsync(default);
        Assert.All(ids, id => Assert.True(AssetExists(id)));
        AssertStateKept();

        // Unmounting also commonly leaves the mount point itself reachable.
        Directory.CreateDirectory(source);
        var offline = await TriggerReconciliationAsync();
        Assert.Equal(ids.Length, ids.Count(AssetExists));
        Assert.Equal(vault ? 0 : ids.Length, offline.TotalScanned);
        Assert.Equal(0, offline.MissingCount);

        AssertStateKept();

        // A fallback can contain unrelated files and even reuse a known path.
        Directory.CreateDirectory(album);
        File.WriteAllText(Path.Combine(album, "unrelated.flac"), "another file");
        File.WriteAllText(Path.Combine(album, "0.flac"), "wrong 0");
        Assert.Equal(0, (await service.ReconcileAsync()).MissingCount);
        Assert.Equal(ids.Length, ids.Count(AssetExists));
        AssertStateKept();

        Directory.Move(source, Path.Combine(_root, "fallback"));
        Directory.Move(detached, source);
        Assert.Equal(0, (await service.ReconcileAsync()).MissingCount);
        Assert.Equal(ids.Length, ids.Count(AssetExists));
        AssertStateKept();

        // A renamed file is waiting for discovery, even if another file verifies this source.
        var original = Path.Combine(album, "0.flac");
        var renamed = Path.Combine(album, "renamed.flac");
        File.Move(original, renamed);
        Assert.Equal(0, (await service.ReconcileAsync()).MissingCount);
        Assert.True(AssetExists(ids[0]));
        File.Delete(renamed);
        if (paused)
        {
            Assert.Equal(0, (await service.ReconcileAsync()).MissingCount);
            Assert.True(AssetExists(ids[0]));
            var libraries = _configuration.LoadLibraries();
            libraries.Libraries.Single().Sources.Single().ScanEnabled = true;
            _configuration.SaveLibraries(libraries);
            service = CreateService();
        }

        var online = await service.ReconcileAsync(default);
        Assert.Equal(vault ? 0 : 1, online.MissingCount);
        Assert.False(AssetExists(ids[0]));
        Assert.All(ids.Skip(1), id => Assert.True(AssetExists(id)));
        AssertStateKept();
    }

    // Exercise the Dashboard's mapped POST handler in process. The endpoint inventory separately
    // verifies the authorization policy. No host, provider or installed data store is started here.
    private async Task<ReconciliationResultResponse> TriggerReconciliationAsync()
    {
        await using var app = MappedEndpointInventoryTests.BuildEndpointOnlyApplication();
        var route = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>(), endpoint => endpoint.RoutePattern.RawText == "/ingestion/reconcile");
        await using var services = new ServiceCollection().AddLogging().AddSingleton(CreateService()).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/ingestion/reconcile";
        await using var body = new MemoryStream();
        context.Response.Body = body;
        await route.RequestDelegate!(context);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        return Assert.IsType<ReconciliationResultResponse>(JsonSerializer.Deserialize<ReconciliationResultResponse>(body.ToArray()));
    }

    private void ConfigureSource(string source, string libraryId, bool vault, bool paused = false)
    {
        _configuration.SaveLibraries(new LibrariesConfiguration
        {
            StorageLocations = [new ServerStorageLocationConfig { Id = "media", Label = "Media", Path = _root, AllowWrite = true }],
            ViewStorage = new ViewStorageConfig { StorageLocationId = "media", RelativeRoot = "View" },
            Libraries = [new LibraryFolderConfig
            {
                Id = libraryId, IsVault = vault, Name = "Music", Kind = LibraryKinds.Catalogued,
                Category = "Music", MediaTypes = ["Music"],
                Sources = [new LibrarySourceConfig
                {
                    Id = Guid.NewGuid().ToString("D"), Path = source,
                    ManagementMode = LibrarySourceManagementModes.ExistingLibrary,
                    ScanEnabled = !paused,
                }],
            }],
        });
    }

    private Guid AddAsset(string path, string? contentHash = null)
    {
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("""
            INSERT INTO media_assets(id,edition_id,content_hash,file_path_root) VALUES(@asset,@edition,@hash,@path);
            """, new { asset, edition = _edition, hash = contentHash ?? Guid.NewGuid().ToString("N"), path });
        return asset;
    }

    private bool AssetExists(Guid asset)
    {
        using var connection = _database.CreateConnection();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM media_assets WHERE id=@asset;", new { asset }) > 0;
    }

    private async Task RequestMoveAsync(Guid asset)
    {
        using var connection = _database.CreateConnection();
        using var transaction = connection.BeginTransaction();
        MediaFileWriteIntentRepository.UpsertAsset(
            connection, transaction, asset, "library_move", "move:1", DateTimeOffset.UtcNow, requestMove: true);
        transaction.Commit();
        var claimed = (await _intents.ClaimNextMoveAsync(TimeSpan.FromMinutes(5)))!;
        await _intents.RecordMovePlannedAsync(claimed.Id, Path.Combine(_root, "old", "song.flac"), Path.Combine(_root, "new", "song.flac"), null);
    }

    private LibraryReconciliationService CreateService()
    {
        var collections = new CollectionRepository(_database);
        var canonicals = new CanonicalValueRepository(_database);
        var activity = new SystemActivityRepository(_database);
        var assignment = new CollectionAssignmentService(
            collections, canonicals, new WorkRepository(_database), NullLogger<CollectionAssignmentService>.Instance);
        var finalization = new CollectionFinalizationService(
            assignment, new NoParentResolver(), activity, NullLogger<CollectionFinalizationService>.Instance);
        var importFolders = new AutoOrganizeFactory.NoImportFolder();
        return new LibraryReconciliationService(
            new MediaAssetRepository(_database),
            new MetadataClaimRepository(_database),
            canonicals,
            activity,
            new PersonRepository(_database),
            new ReviewQueueRepository(_database),
            collections,
            new NoEvents(),
            new WorkHierarchyMaintenanceService(_database),
            new WorkIdentityReconciliationService(_database),
            new CollectionBackfillService(collections, finalization, NullLogger<CollectionBackfillService>.Instance),
            _configuration,
            new AssetPathService(_root),
            _database,
            new LibraryFolderResolver(new StaticMonitor(new IngestionOptions
            {
                LibraryFolders = _configuration.LoadLibraries().Libraries.Select(LibraryFolderEntryFactory.Create).ToArray(),
            })),
            new ScheduledTaskRunner(new ScheduledTaskRunRepository(_database), NullLogger<ScheduledTaskRunner>.Instance),
            NullLogger<LibraryReconciliationService>.Instance,
            importFolders,
            new MediaEngine.Ingestion.Services.ImportFilingJournal(importFolders, NullLogger<MediaEngine.Ingestion.Services.ImportFilingJournal>.Instance),
            _intents);
    }

    private sealed class NoParentResolver : IParentCollectionResolver
    {
        public Task ResolveParentCollectionAsync(Guid collectionId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoEvents : IEventPublisher
    {
        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull => Task.CompletedTask;
    }

    private sealed class StaticMonitor(IngestionOptions value) : IOptionsMonitor<IngestionOptions>
    {
        public IngestionOptions CurrentValue => value;
        public IngestionOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<IngestionOptions, string?> listener) => null;
    }
}
