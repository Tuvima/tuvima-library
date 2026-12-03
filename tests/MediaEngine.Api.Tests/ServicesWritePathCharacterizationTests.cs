using System.Reflection;
using System.Runtime.CompilerServices;
using Dapper;
using MediaEngine.Api.Services;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Upkeep;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what three services store and delete, through their own methods and a real temporary data store, so their query text can
/// move into the data store module (WP18 group 11) without changing a single row they leave behind: the rejected-file cleanup pass,
/// the storage maintenance run (counted and applied) and the enrichment refresh calendar (seeding, listing, queueing). They were
/// written against the code before it moved and pass unchanged after it.
/// </summary>
public sealed class ServicesWritePathCharacterizationTests : IDisposable
{
    private const BindingFlags NonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"services_writes_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _db;
    private readonly ConfigurationDirectoryLoader _loader;

    public ServicesWritePathCharacterizationTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _loader = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        var core = _loader.LoadCore();
        core.LibraryRoot = Path.Combine(_root, "library");
        _loader.SaveCore(core);
    }

    public void Dispose()
    {
        _loader.Dispose();
        try { _db.Dispose(); } catch { }
        TestTemp.ReleaseSqlitePool(Path.Combine(_root, "library.db"));
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // ── Rejected-file cleanup ────────────────────────────────────────────────

    [Fact]
    public async Task TheRejectedFileCleanup_RemovesAnExpiredFileItsRowsAndWhatItLeavesEmpty_AndKeepsEverythingElse()
    {
        var staging = Directory.CreateDirectory(Path.Combine(_root, "library", ".data", "staging", "rejected")).FullName;
        var old = DateTimeOffset.UtcNow.AddDays(-90).ToString("o");

        // 1. Everything of this rejection goes: file, review entry, asset, edition, work and its now-empty series.
        var seriesGone = Guid.NewGuid();
        SeedCollection(seriesGone);
        var gone = SeedRejectedWork(seriesGone, old, Path.Combine(staging, "gone.mkv"), "Gone Title");
        SeedReview(gone.AssetId);

        // 2. A rejected work that still has another edition keeps the work (cleared) and its series; only the staged edition goes.
        var seriesStays = Guid.NewGuid();
        SeedCollection(seriesStays);
        var shared = SeedRejectedWork(seriesStays, old, Path.Combine(staging, "shared.mkv"), "Shared Title");
        var survivorAsset = SeedAssetOnNewEdition(shared.WorkId, Path.Combine(_root, "library", "Movies", "keep.mkv"));

        // 3. Not yet expired.
        var recent = SeedRejectedWork(null, DateTimeOffset.UtcNow.AddDays(-1).ToString("o"), Path.Combine(staging, "recent.mkv"), "Recent");

        // 4. Expired, but the file is not under the rejected staging folder: protected, nothing touched.
        var outside = SeedRejectedWork(null, old, Path.Combine(_root, "library", "Movies", "original.mkv"), "Original", writeFile: true);

        var activity = new RecordingActivityLog();
        var service = NewCleanup(activity);

        var result = await RunCleanupAsync(service);

        Assert.Equal(2, ItemsProcessed(result));
        Assert.False(File.Exists(gone.Path));
        Assert.False(File.Exists(shared.Path));
        Assert.True(File.Exists(recent.Path));
        Assert.True(File.Exists(outside.Path));

        using var connection = _db.CreateConnection();
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM review_queue WHERE entity_id = @id", gone.AssetId));
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM media_assets WHERE id = @id", gone.AssetId));
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM editions WHERE id = @id", gone.EditionId));
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM works WHERE id = @id", gone.WorkId));
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM collections WHERE id = @id", seriesGone));

        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM media_assets WHERE id = @id", shared.AssetId));
        Assert.Equal(0, Count(connection, "SELECT COUNT(*) FROM editions WHERE id = @id", shared.EditionId));
        Assert.Equal(1, Count(connection, "SELECT COUNT(*) FROM media_assets WHERE id = @id", survivorAsset));
        var keptWork = connection.QuerySingle<(string? State, string? At)>(
            "SELECT curator_state AS State, rejected_at AS At FROM works WHERE id = @id", new { id = shared.WorkId });
        Assert.Null(keptWork.State);
        Assert.Null(keptWork.At);
        Assert.Equal(1, Count(connection, "SELECT COUNT(*) FROM collections WHERE id = @id", seriesStays));

        foreach (var untouched in new[] { recent, outside })
        {
            Assert.Equal(1, Count(connection, "SELECT COUNT(*) FROM media_assets WHERE id = @id", untouched.AssetId));
            Assert.Equal(1, Count(connection, "SELECT COUNT(*) FROM editions WHERE id = @id", untouched.EditionId));
            Assert.Equal("rejected", connection.ExecuteScalar<string>("SELECT curator_state FROM works WHERE id = @id", new { id = untouched.WorkId }));
        }

        Assert.Equal(2, activity.Entries.Count);
        var entry = Assert.Single(activity.Entries, e => e.EntityId == gone.WorkId);
        Assert.Equal(SystemActionType.AutoPurge, entry.ActionType);
        Assert.Equal("Gone Title", entry.CollectionName);
    }

    private object NewCleanup(RecordingActivityLog activity)
    {
        var service = RuntimeHelpers.GetUninitializedObject(typeof(RejectedFileCleanupService));
        void Set(string field, object value) => typeof(RejectedFileCleanupService).GetField(field, NonPublic)!.SetValue(service, value);
        Set("_db", _db);
        Set("_activityRepo", activity);
        Set("_collections", new CollectionRepository(_db));
        Set("_configLoader", _loader);
        Set("_logger", NullLogger<RejectedFileCleanupService>.Instance);
        return service;
    }

    private static async Task<object?> RunCleanupAsync(object service)
    {
        var task = (Task)typeof(RejectedFileCleanupService).GetMethod("RunCleanupPassAsync", NonPublic)!.Invoke(service, [CancellationToken.None])!;
        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }

    private static int? ItemsProcessed(object? result) => (int?)result!.GetType().GetProperty("ItemsProcessed")!.GetValue(result);

    private void SeedCollection(Guid id)
    {
        using var connection = _db.CreateConnection();
        connection.Execute("INSERT INTO collections (id, display_name, collection_type) VALUES (@id, 'Series', 'Series');", new { id });
    }

    private (Guid WorkId, Guid EditionId, Guid AssetId, string Path) SeedRejectedWork(Guid? collection, string rejectedAt, string path, string title, bool writeFile = true)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (writeFile)
        {
            File.WriteAllBytes(path, [1, 2, 3]);
        }

        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, media_type, work_kind, curator_state, rejected_at, collection_id)
            VALUES (@workId, 'Movies', 'standalone', 'rejected', @rejectedAt, @collection);
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@assetId, @editionId, @hash, @path);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'title', @title, CURRENT_TIMESTAMP);
            """,
            new { workId, editionId, assetId, rejectedAt, collection, path, title, hash = Guid.NewGuid().ToString("N") });
        return (workId, editionId, assetId, path);
    }

    private Guid SeedAssetOnNewEdition(Guid workId, string path)
    {
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@assetId, @editionId, @hash, @path);
            """,
            new { workId, editionId, assetId, path, hash = Guid.NewGuid().ToString("N") });
        return assetId;
    }

    private void SeedReview(Guid assetId)
    {
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO review_queue (id, entity_id, entity_type, trigger) VALUES (@id, @assetId, 'MediaAsset', 'LowConfidence');",
            new { id = Guid.NewGuid(), assetId });
    }

    private static int Count(System.Data.IDbConnection connection, string sql, Guid id) => connection.ExecuteScalar<int>(sql, new { id });

    // ── Storage maintenance ──────────────────────────────────────────────────

    [Fact]
    public async Task TheStorageMaintenanceRun_CountsWhatIsExpiredWithoutChangingAnything_WhenItIsADryRun()
    {
        var seeded = SeedMaintenanceData();

        var result = await NewMaintenance().RunAsync(new StorageMaintenanceRequest(DryRun: true, SearchCacheMaxAgeDays: 5, ImageCacheRetentionDays: 7), CancellationToken.None);

        Assert.True(result.DryRun);
        Assert.Equal(2, result.Steps.Single(step => step.Name == "Provider response cache").AffectedRows);
        Assert.Equal(1, result.Steps.Single(step => step.Name == "Search result cache").AffectedRows);
        Assert.Equal(2, result.Steps.Single(step => step.Name == "Image cache").AffectedRows);
        Assert.Equal(2, result.Steps.Single(step => step.Name == "UI settings cache").AffectedRows);

        using var connection = _db.CreateConnection();
        Assert.Equal(3, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM provider_response_cache;"));
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM search_results_cache;"));
        Assert.Equal(5, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM image_cache;"));
        Assert.True(File.Exists(seeded.OrphanFile));
        Assert.True(File.Exists(seeded.ReferencedFile));
    }

    [Fact]
    public async Task TheStorageMaintenanceRun_PurgesExpiredCachesAndOrphanedImages_AndKeepsReferencedUserAndRecentOnes()
    {
        var seeded = SeedMaintenanceData();
        var activity = new RecordingActivityLog();

        var result = await NewMaintenance(activity).RunAsync(new StorageMaintenanceRequest(SearchCacheMaxAgeDays: 5, ImageCacheRetentionDays: 7), CancellationToken.None);

        Assert.False(result.DryRun);
        Assert.Equal(2, result.Steps.Single(step => step.Name == "Provider response cache").AffectedRows);
        Assert.Equal(1, result.Steps.Single(step => step.Name == "Search result cache").AffectedRows);
        Assert.Equal(2, result.Steps.Single(step => step.Name == "Image cache").AffectedRows);

        using var connection = _db.CreateConnection();
        Assert.Equal(["fresh"], connection.Query<string>("SELECT cache_key FROM provider_response_cache ORDER BY cache_key;").ToArray());
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM search_results_cache;"));
        Assert.Equal(
            ["referenced", "recent", "user"],
            connection.Query<string>("SELECT content_hash FROM image_cache ORDER BY CASE content_hash WHEN 'referenced' THEN 0 WHEN 'recent' THEN 1 ELSE 2 END;").ToArray());
        Assert.False(File.Exists(seeded.OrphanFile));
        Assert.True(File.Exists(seeded.ReferencedFile));
        Assert.True(File.Exists(seeded.OutsideFile));
        Assert.Single(activity.Entries);
    }

    private (string OrphanFile, string ReferencedFile, string OutsideFile) SeedMaintenanceData()
    {
        var assets = new AssetPathService(Path.Combine(_root, "library")).AssetsRoot;
        Directory.CreateDirectory(assets);
        var orphan = Path.Combine(assets, "orphan.jpg");
        var referenced = Path.Combine(assets, "referenced.jpg");
        var outside = Path.Combine(_root, "elsewhere.jpg");
        File.WriteAllBytes(orphan, [1]);
        File.WriteAllBytes(referenced, [2]);
        File.WriteAllBytes(outside, [3]);
        var past = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
        var future = DateTimeOffset.UtcNow.AddDays(1).ToString("O");
        var oldImage = DateTimeOffset.UtcNow.AddDays(-30).ToString("O");

        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO provider_response_cache (cache_key, provider_id, query_hash, response_json, fetched_at, expires_at) VALUES
                ('stale-1', 'p', 'h1', '{}', @past, @past),
                ('stale-2', 'p', 'h2', '{}', @past, @past),
                ('fresh', 'p', 'h3', '{}', @past, @future);
            INSERT INTO search_results_cache (entity_id, results_json, searched_at) VALUES
                (@oldEntity, '[]', @tenDays),
                (@newEntity, '[]', @past);
            INSERT INTO image_cache (content_hash, file_path, downloaded_at, is_user_override) VALUES
                ('orphan', @orphan, @oldImage, 0),
                ('missing', @missing, @oldImage, 0),
                ('referenced', @referenced, @oldImage, 0),
                ('user', @outside, @oldImage, 1),
                ('recent', @outside, @past, 0);
            INSERT INTO entity_assets (id, entity_id, entity_type, asset_type, local_image_path)
            VALUES (@assetRow, @entity, 'Work', 'CoverArt', @referenced);
            INSERT INTO ui_settings_cache (scope, settings) VALUES ('one', '{}'), ('two', '{}');
            """,
            new
            {
                past,
                future,
                oldImage,
                tenDays = DateTimeOffset.UtcNow.AddDays(-10).ToString("O"),
                oldEntity = Guid.NewGuid(),
                newEntity = Guid.NewGuid(),
                orphan,
                missing = Path.Combine(assets, "missing.jpg"),
                referenced,
                outside,
                assetRow = Guid.NewGuid(),
                entity = Guid.NewGuid(),
            });
        return (orphan, referenced, outside);
    }

    private StorageMaintenanceService NewMaintenance(RecordingActivityLog? activity = null) => new(
        _db, _loader, new UISettingsCacheRepository(_db), activity ?? new RecordingActivityLog(), NullLogger<StorageMaintenanceService>.Instance);

    // ── Enrichment refresh calendar ──────────────────────────────────────────

    [Fact]
    public async Task TheRefreshCalendar_SeedsPeopleAndWorksThatHaveAWikidataId_AndListsThemWithTheirCounts()
    {
        var person = SeedPerson("Seeded Person", "Q10");
        SeedPerson("No Wikidata Person", null);
        var work = SeedWorkWithQid("Seeded Work", "Q20");
        SeedWorkWithQid("Catalogue Only", "Q21", catalogOnly: true);

        var response = await NewSchedule().GetAsync(null, null, 50, CancellationToken.None);

        Assert.Equal(2, response.TotalCount);
        Assert.Equal(2, response.Items.Count);
        var seededPerson = Assert.Single(response.Items, item => item.EntityId == person);
        Assert.Equal("Person", seededPerson.EntityType);
        Assert.Equal("people", seededPerson.Stage);
        Assert.Equal("people.default", seededPerson.PolicyKey);
        Assert.Equal("Seeded Person", seededPerson.EntityName);
        Assert.Equal("Scheduled", seededPerson.Status);
        var seededWork = Assert.Single(response.Items, item => item.EntityId == work);
        Assert.Equal("Work", seededWork.EntityType);
        Assert.Equal("universe", seededWork.Stage);
        Assert.Equal("Seeded Work", seededWork.EntityName);
        Assert.Equal(2, response.OverdueCount);

        var people = await NewSchedule().GetAsync("person", "scheduled", 50, CancellationToken.None);
        Assert.Equal(person, Assert.Single(people.Items).EntityId);
        Assert.Equal(1, people.TotalCount);

        using var connection = _db.CreateConnection();
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM enrichment_refresh_schedule;"));
    }

    [Fact]
    public async Task TheRefreshCalendar_ReschedulesAnItemWhoseQueuedRefreshWasNeverObserved_AndKeepsARecentOneQueued()
    {
        var stale = SeedPerson("Stale", "Q30");
        var fresh = SeedPerson("Fresh", "Q31");
        await NewSchedule().GetAsync(null, null, 50, CancellationToken.None);
        using (var connection = _db.CreateConnection())
        {
            connection.Execute(
                "UPDATE enrichment_refresh_schedule SET status = 'Queued', last_attempt_at = @at WHERE entity_id = @id;",
                new { id = stale, at = DateTimeOffset.UtcNow.AddHours(-48).ToString("O") });
            connection.Execute(
                "UPDATE enrichment_refresh_schedule SET status = 'Queued', last_attempt_at = @at WHERE entity_id = @id;",
                new { id = fresh, at = DateTimeOffset.UtcNow.AddHours(-1).ToString("O") });
        }

        await NewSchedule().GetAsync(null, null, 50, CancellationToken.None);

        using var check = _db.CreateConnection();
        var staleRow = check.QuerySingle<(string Status, int Failures, string Reason)>(
            "SELECT status AS Status, failure_count AS Failures, reason AS Reason FROM enrichment_refresh_schedule WHERE entity_id = @id;", new { id = stale });
        Assert.Equal("Scheduled", staleRow.Status);
        Assert.Equal(1, staleRow.Failures);
        Assert.Equal("Queue completion was not observed; eligible for retry", staleRow.Reason);
        Assert.Equal("Queued", check.ExecuteScalar<string>("SELECT status FROM enrichment_refresh_schedule WHERE entity_id = @id;", new { id = fresh }));
    }

    [Fact]
    public async Task TheRefreshCalendar_ReadsOneItemByItsWorkOrItsFileOrItsPerson_AndNothingForAnUnknownOne()
    {
        var person = SeedPerson("One Person", "Q40");
        var work = SeedWorkWithQid("One Work", "Q41");
        var asset = SeedAsset(work);
        var service = NewSchedule();

        var byPerson = await service.GetForEntityAsync("Person", person, CancellationToken.None);
        var byWork = await service.GetForEntityAsync("Work", work, CancellationToken.None);
        var byAsset = await service.GetForEntityAsync("MediaAsset", asset, CancellationToken.None);
        var unknown = await service.GetForEntityAsync("Work", Guid.NewGuid(), CancellationToken.None);

        Assert.Equal("One Person", byPerson!.EntityName);
        Assert.Equal(work, byWork!.EntityId);
        Assert.Equal("Work", byWork.EntityType);
        Assert.Equal(work, byAsset!.EntityId);
        Assert.Null(unknown);

        using var connection = _db.CreateConnection();
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM enrichment_refresh_schedule;"));
    }

    [Fact]
    public async Task TheRefreshCalendar_QueueingAWork_MarksItQueuedWithTheOperationAndReason_AndLogsIt()
    {
        var work = SeedWorkWithQid("Queued Work", "Q50");
        var hydration = new RecordingHydration();
        var activity = new RecordingActivityLog();
        var service = NewSchedule(hydration: hydration, activity: activity);

        var queued = await service.QueueNowAsync("Work", work, "Manual", CancellationToken.None);

        Assert.NotNull(queued);
        Assert.Equal(work, Assert.Single(hydration.Enqueued));
        using var connection = _db.CreateConnection();
        var row = connection.QuerySingle<(string Status, string Reason, Guid? Operation, string? Attempt)>(
            "SELECT status AS Status, reason AS Reason, operation_id AS Operation, last_attempt_at AS Attempt FROM enrichment_refresh_schedule WHERE entity_id = @id;",
            new { id = work });
        Assert.Equal("Queued", row.Status);
        Assert.Equal("Manual", row.Reason);
        Assert.Equal(queued!.OperationId, row.Operation);
        Assert.NotNull(row.Attempt);
        var entry = Assert.Single(activity.Entries);
        Assert.Equal(SystemActionType.HydrationEnqueued, entry.ActionType);
        Assert.Equal(work, entry.EntityId);
    }

    [Fact]
    public async Task TheRefreshCalendar_QueueingWhatIsDue_QueuesEveryScheduledItemOnce()
    {
        SeedPerson("Due Person", "Q60");
        var work = SeedWorkWithQid("Due Work", "Q61");
        var harvesting = new RecordingHarvesting();
        var hydration = new RecordingHydration();
        var service = NewSchedule(hydration: hydration, harvesting: harvesting);

        var queued = await service.QueueDueAsync(10, CancellationToken.None);

        Assert.Equal(2, queued);
        Assert.Equal(work, Assert.Single(hydration.Enqueued));
        Assert.Single(harvesting.Requests);
        using var connection = _db.CreateConnection();
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM enrichment_refresh_schedule WHERE status = 'Queued';"));
        Assert.Equal(0, await service.QueueDueAsync(10, CancellationToken.None));
    }

    private EnrichmentRefreshScheduleService NewSchedule(
        RecordingHydration? hydration = null,
        RecordingHarvesting? harvesting = null,
        RecordingActivityLog? activity = null) => new(
        _db,
        _loader,
        new PersonRepository(_db),
        new CanonicalValueRepository(_db),
        harvesting ?? new RecordingHarvesting(),
        hydration ?? new RecordingHydration(),
        activity ?? new RecordingActivityLog());

    private Guid SeedPerson(string name, string? qid)
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            "INSERT INTO persons (id, name, wikidata_qid, created_at) VALUES (@id, @name, @qid, @now);",
            new { id, name, qid, now = DateTimeOffset.UtcNow.AddDays(-3).ToString("O") });
        return id;
    }

    private Guid SeedWorkWithQid(string title, string qid, bool catalogOnly = false)
    {
        var id = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO works (id, media_type, work_kind, curator_state, is_catalog_only) VALUES (@id, 'Movies', 'standalone', 'accepted', @catalogOnly);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES
                (@id, 'wikidata_qid', @qid, CURRENT_TIMESTAMP),
                (@id, 'title', @title, CURRENT_TIMESTAMP);
            """,
            new { id, title, qid, catalogOnly = catalogOnly ? 1 : 0 });
        return id;
    }

    private Guid SeedAsset(Guid work)
    {
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute(
            """
            INSERT INTO editions (id, work_id) VALUES (@edition, @work);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);
            """,
            new { work, edition, asset, hash = Guid.NewGuid().ToString("N"), path = Path.Combine(_root, $"{asset:N}.mkv") });
        return asset;
    }

    private sealed class RecordingHydration : IHydrationPipelineService
    {
        public List<Guid> Enqueued { get; } = [];

        public ValueTask<Guid> EnqueueAsync(HarvestRequest request, CancellationToken ct = default)
        {
            Enqueued.Add(request.EntityId);
            return ValueTask.FromResult(Guid.NewGuid());
        }

        public Task<HydrationResult> RunSynchronousAsync(HarvestRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("The refresh only queues work.");
    }

    private sealed class RecordingHarvesting : IMetadataHarvestingService
    {
        public List<HarvestRequest> Requests { get; } = [];

        public int PendingCount => 0;

        public ValueTask EnqueueAsync(HarvestRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return ValueTask.CompletedTask;
        }

        public Task ProcessSynchronousAsync(HarvestRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }
}
