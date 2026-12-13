using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Libraries;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Providers;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins how the lyrics and subtitle worker uses the shared task list: its claim, how it keeps the rest of a batch alive, how it
/// finishes a task and the waits of its loop (health pass WP17: written before the move to the shared base, unchanged by it).
/// </summary>
public sealed class TextTrackWorkerPinTests : IDisposable
{
    private readonly WorkSignal _signals = new();
    private readonly LibraryMoveTestWorld _world = new(withFiles: true);
    private readonly RecordingOperationRepository _operations;
    private readonly TextTrackRefreshOperationWorker _worker;
    private readonly ThrowingSource _source = new();
    private readonly Guid _assetId;

    public TextTrackWorkerPinTests()
    {
        var files = _world.Files!;
        _operations = new RecordingOperationRepository(new MediaOperationRepository(files.Database, _signals));
        var enrichment = new TextTrackEnrichmentWorker(
            new MediaAssetRepository(files.Database),
            new WorkRepository(files.Database),
            new CanonicalValueRepository(files.Database),
            new BridgeIdRepository(files.Database),
            new TextTrackRepository(files.Database),
            [_source],
            new AssetPathService(Path.Combine(files.Managed, ".library")),
            NullLogger<TextTrackEnrichmentWorker>.Instance);
        _worker = new TextTrackRefreshOperationWorker(_operations, _signals, enrichment, NullLogger<TextTrackRefreshOperationWorker>.Instance);
        var album = _world.AddParent("Music", "The Best Of");
        var path = MoveFileWorld.WriteFile(files.Managed, "inbox/001 Song.flac", "audio");
        _assetId = _world.AddChild(album, "Music", "Song", 1, filePath: path).Item3!.Value;
        _world.Put(_assetId, "media_type", "Music");
        _world.Put(_assetId, "title", "Song");
        _world.Put(_assetId, "artist", "Artist");
    }

    public void Dispose() => _world.Dispose();

    private Task<MediaOperation> QueueAsync(string type, Guid? entityId) => _operations.EnsureAsync(new MediaOperation
    {
        OperationType = type,
        OperationKind = MediaOperationKind.TextTrack,
        EntityId = entityId,
        EntityKind = entityId is null ? null : EntityType.MediaAsset.ToString(),
        Status = MediaOperationStatus.Queued,
        Stage = MediaOperationStage.Queued,
        QueueName = "text_track",
        IdempotencyKey = $"pin:{Guid.NewGuid():N}",
    });

    [Fact]
    public async Task AnEmptyList_IsClaimedFourAtATimeForTwoMinutes_AndTheWorkerWaitsForTheNextRequest()
    {
        await _worker.StartAsync(CancellationToken.None);
        await WorkerPin.AssertWaitsForWorkAsync(_operations, _signals, MediaOperationType.TextTrackSubtitles, looks: 1);
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.All(leases, lease =>
        {
            Assert.Equal(WorkerPin.Owner("text-tracks"), lease.Owner);
            Assert.Equal([MediaOperationType.TextTrackLyrics, MediaOperationType.TextTrackSubtitles], lease.Types);
            Assert.Equal(4, lease.BatchSize);
            Assert.Equal(TimeSpan.FromMinutes(2), lease.Duration);
        });
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task ATaskQueuedWhileTheWorkerIsIdle_IsClaimedWithinASecond_WithoutAShortTimer()
    {
        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 1, TimeSpan.FromSeconds(10)));
        await Task.Delay(300);
        var idle = _operations.LeaseCount;

        await QueueAsync(MediaOperationType.TextTrackLyrics, _assetId);

        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount > idle, TimeSpan.FromSeconds(1)));
        await _worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ABatch_KeepsEveryTaskNotYetFinishedClaimedForTwoMinutes_AndIsFollowedAtOnceByTheNextClaim()
    {
        var first = await QueueAsync(MediaOperationType.TextTrackLyrics, _assetId);
        var second = await QueueAsync(MediaOperationType.TextTrackLyrics, _assetId);
        var third = await QueueAsync(MediaOperationType.TextTrackLyrics, null);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.Renewals.Count >= 3 && _operations.LeaseCount >= 2, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        Assert.Equal([3, 2, 1], _operations.Renewals.Take(3).Select(renewal => renewal.Ids.Length));
        Assert.All(_operations.Renewals, renewal =>
        {
            Assert.Equal(WorkerPin.Owner("text-tracks"), renewal.Owner);
            Assert.Equal(TimeSpan.FromMinutes(2), renewal.Duration);
        });
        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.Zero, TimeSpan.FromSeconds(0.9));
        Assert.Equal(MediaOperationStatus.NoResult, (await WorkerPin.ReloadAsync(_operations, first.Id)).Status);
        Assert.Equal(MediaOperationStatus.NoResult, (await WorkerPin.ReloadAsync(_operations, second.Id)).Status);
        var targetless = await WorkerPin.ReloadAsync(_operations, third.Id);
        Assert.Equal(MediaOperationStatus.FailedTerminal, targetless.Status);
        Assert.Equal("The queued operation has no media asset target.", targetless.LastError);
    }

    [Fact]
    public async Task AFailureOnOneTask_IsRetriedInFiveMinutes()
    {
        _source.Throw = new InvalidOperationException("the lookup blew up");
        var queued = await QueueAsync(MediaOperationType.TextTrackLyrics, _assetId);

        await _worker.ProcessAsync(queued, CancellationToken.None);

        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.RetryWaiting, after.Status);
        Assert.Equal("the lookup blew up", after.LastError);
        WorkerPin.AssertRetryIn(after.NextRetryAt, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void ASourceThatCannotBeReached_IsTriedThreeTimesInAll_WithFifteenMinutesThenTwoHoursBetween()
    {
        Assert.Equal(3, TextTrackRefreshOperationWorker.MaxUnreachableAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), TextTrackRefreshOperationWorker.UnreachableRetry.Repeating(1));
        Assert.Equal(TimeSpan.FromHours(2), TextTrackRefreshOperationWorker.UnreachableRetry.Repeating(2));
        Assert.Equal(TimeSpan.FromHours(2), TextTrackRefreshOperationWorker.UnreachableRetry.Repeating(3));
        Assert.Null(TextTrackRefreshOperationWorker.UnreachableRetry.After(3));
    }

    [Fact]
    public async Task AfterAnUnexpectedError_TheLoopLooksAgainAfterTwoSeconds()
    {
        _operations.FailNextLeases(1);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 2, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(4));
    }

    private sealed class ThrowingSource : ITextTrackProvider
    {
        public string Name => "pin";

        public TextTrackKind Kind => TextTrackKind.Lyrics;

        public bool IsEnabled => true;

        public Exception? Throw { get; set; }

        public bool CanHandle(MediaType mediaType) => mediaType == MediaType.Music;

        public Task<IReadOnlyList<TextTrackCandidate>> SearchAsync(TextTrackLookup lookup, CancellationToken ct = default) =>
            Throw is { } failure ? throw failure : Task.FromResult<IReadOnlyList<TextTrackCandidate>>([]);

        public Task<TextTrackDownload?> DownloadAsync(TextTrackCandidate candidate, CancellationToken ct = default) =>
            Task.FromResult<TextTrackDownload?>(null);
    }
}

/// <summary>Pins how the folder job worker uses the shared task list (health pass WP17: written before the move to the shared base).</summary>
public sealed class FolderJobWorkerPinTests : IDisposable
{
    private readonly WorkSignal _signals = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tuvima-folder-pin", Guid.NewGuid().ToString("N"));
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _config;
    private readonly MediaOperationRepository _real;
    private readonly RecordingOperationRepository _operations;
    private readonly FolderOrganiseJobWorker _worker;
    private readonly string _libraryId = Guid.NewGuid().ToString("D");
    private readonly string _managedPath;

    public FolderJobWorkerPinTests()
    {
        DapperConfiguration.Configure();
        var allowed = Path.Combine(_root, "allowed");
        _managedPath = Path.Combine(allowed, "Managed");
        Directory.CreateDirectory(_managedPath);
        Directory.CreateDirectory(Path.Combine(_root, "view"));
        _database = new DatabaseConnection(Path.Combine(_root, "tuvima.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _config = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _config.SaveLibraries(new LibrariesConfiguration
        {
            StorageLocations =
            [
                new ServerStorageLocationConfig { Id = "media", Label = "Media", Path = allowed, AllowWrite = true },
                new ServerStorageLocationConfig { Id = "view", Label = "View", Path = Path.Combine(_root, "view"), AllowWrite = true },
            ],
            ViewStorage = new ViewStorageConfig { StorageLocationId = "view", RelativeRoot = "." },
            Libraries =
            [
                new LibraryFolderConfig
                {
                    Id = _libraryId,
                    Name = "Movies",
                    Category = "Movies",
                    Kind = LibraryKinds.Catalogued,
                    KindKey = "movies",
                    Area = LibraryAreas.Watch,
                    Presentation = LibraryPresentations.Catalogue,
                    MetadataPolicy = LibraryMetadataPolicies.Enriched,
                    MediaTypes = ["Movies"],
                    Sources = [],
                },
            ],
        });
        _real = new MediaOperationRepository(_database, _signals);
        _operations = new RecordingOperationRepository(_real);
        var vaultLibraries = new VaultLibraryRepository(_database);
        var tracker = new MediaOperationTracker(
            _real, new MediaOperationEventRepository(_database), new NullPublisher(), NullLogger<MediaOperationTracker>.Instance, vaultLibraries);
        var jobs = new FolderJobService(
            _config, _real, tracker, new FolderOrganiseLogRepository(_database), null!, null!,
            new ServerFolderBrowserService(_config, NullLogger<ServerFolderBrowserService>.Instance),
            NullLogger<FolderJobService>.Instance, vaultLibraries);
        _worker = new FolderOrganiseJobWorker(_operations, _signals, tracker, null!, null!, jobs, NullLogger<FolderOrganiseJobWorker>.Instance);
    }

    public void Dispose()
    {
        _config.Dispose();
        TestTemp.ReleaseSqlitePool(Path.Combine(_root, "tuvima.db"));
        _database.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // The OS temp sweep removes a handle SQLite releases late.
        }
    }

    [Fact]
    public async Task AnEmptyList_IsClaimedOneAtATimeForTenMinutes_AndTheWorkerWaitsForTheNextJob()
    {
        await _worker.StartAsync(CancellationToken.None);
        await WorkerPin.AssertWaitsForWorkAsync(_operations, _signals, MediaOperationType.MergeFolder, looks: 1);
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.All(leases, lease =>
        {
            Assert.Equal(WorkerPin.Owner("folder-jobs"), lease.Owner);
            Assert.Equal(
                [MediaOperationType.OrganiseFolder, MediaOperationType.MergeFolder, MediaOperationType.ChangeFolderKind], lease.Types);
            Assert.Equal(1, lease.BatchSize);
            Assert.Equal(TimeSpan.FromMinutes(10), lease.Duration);
        });
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task AJobWithoutAFolder_IsFinishedForGood_AndTheNextClaimFollowsAtOnce()
    {
        var queued = await WorkerPin.QueueAsync(
            _operations, MediaOperationType.OrganiseFolder, null, MediaOperationKind.Maintenance, MediaOperationQueue.FolderJobs);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 2, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.FailedTerminal, after.Status);
        Assert.Equal("The job has no folder.", after.LastError);
        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.Zero, TimeSpan.FromSeconds(0.9));
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task AJobThatWasRunningWhenTheEngineStopped_IsReleasedOnStart_BeforeAnythingIsClaimed()
    {
        var queued = await WorkerPin.QueueAsync(
            _operations, MediaOperationType.MergeFolder, null, MediaOperationKind.Maintenance, MediaOperationQueue.FolderJobs);
        var held = await _real.LeaseNextAsync("dead-engine", [MediaOperationType.MergeFolder], 1, TimeSpan.FromHours(1));
        Assert.Equal(queued.Id, Assert.Single(held).Id);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.CallCount(nameof(IMediaOperationRepository.MarkFailedTerminalAsync)) >= 1, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, _operations.CallCount(nameof(IMediaOperationRepository.InterruptIfRunningAsync)));
        Assert.Equal(MediaOperationStatus.FailedTerminal, (await WorkerPin.ReloadAsync(_operations, queued.Id)).Status);
    }

    [Fact]
    public async Task OnStart_AFolderStuckAsConverting_ForAJobThatIsOver_IsSettledAsConverted()
    {
        var libraries = _config.LoadLibraries();
        var source = new LibrarySourceConfig
        {
            Id = Guid.NewGuid().ToString("D"),
            Path = _managedPath,
            ManagementMode = LibrarySourceManagementModes.ManagedByTuvima,
            AccessMode = LibrarySourceAccessModes.Writable,
            ConversionState = LibrarySourceConversionStates.Converting,
            ConversionOperationId = Guid.NewGuid().ToString("D"),
        };
        libraries.Libraries[0].Sources.Add(source);
        libraries.Libraries[0].PrimaryDestinationSourceId ??= source.Id;
        _config.SaveLibraries(libraries);

        await _worker.StartAsync(CancellationToken.None);
        var settled = await WorkerPin.UntilAsync(
            () => _config.LoadLibraries().Libraries[0].Sources.Single().ConversionState == LibrarySourceConversionStates.Converted,
            TimeSpan.FromSeconds(10));
        await _worker.StopAsync(CancellationToken.None);

        Assert.True(settled);
    }

    [Fact]
    public async Task AfterAnUnexpectedError_TheLoopLooksAgainAfterFiveSeconds()
    {
        _operations.FailNextLeases(1);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 2, TimeSpan.FromSeconds(20)));
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(4.8), TimeSpan.FromSeconds(8));
    }

    private sealed class NullPublisher : IEventPublisher
    {
        public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default)
            where TPayload : notnull => Task.CompletedTask;
    }
}

/// <summary>Pins how the contributor lookup worker uses the shared task list (health pass WP17: written before the move to the shared base).</summary>
public sealed class PeopleEnrichmentWorkerPinTests : IDisposable
{
    private readonly WorkSignal _signals = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_people_pin_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly MediaOperationRepository _real;
    private readonly RecordingOperationRepository _operations;
    private readonly Guard _guard = new();
    private readonly EnrichmentPipelineExecutionGate _gate = new();
    private readonly ServiceProvider _services;
    private readonly PeopleEnrichmentHostedService _worker;

    public PeopleEnrichmentWorkerPinTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _real = new MediaOperationRepository(_database, _signals);
        _operations = new RecordingOperationRepository(_real);
        // The lookup guard decides each job: a library that never looks anything up ends it at once; a guard that throws fails it.
        var people = new PersonEnrichmentWorker(
            null!, null!, null!, null!, null!, null!, null!, NullLogger<PersonEnrichmentWorker>.Instance, lookupGuard: _guard);
        _services = new ServiceCollection()
            .AddSingleton<IMediaOperationRepository>(_operations)
            .AddSingleton(people)
            .BuildServiceProvider();
        _worker = new PeopleEnrichmentHostedService(
            _operations, _signals, _services.GetRequiredService<IServiceScopeFactory>(), _gate, NullLogger<PeopleEnrichmentHostedService>.Instance);
    }

    public void Dispose()
    {
        _services.Dispose();
        TestTemp.ReleaseSqlitePool(_path);
        _database.Dispose();
    }

    private Task<MediaOperation> QueueAsync(string type, Guid? entityId, string status = MediaOperationStatus.Queued) =>
        _real.EnsureAsync(new MediaOperation
        {
            OperationType = type,
            OperationKind = MediaOperationKind.Enrichment,
            EntityId = entityId,
            EntityKind = entityId is null ? null : "MediaAsset",
            Status = status,
            Stage = MediaOperationStage.Queued,
            QueueName = "people",
            IdempotencyKey = $"pin:{Guid.NewGuid():N}",
        });

    [Fact]
    public async Task AFirstPassJob_IsClaimedThreeAtATimeForSixMinutes_AndEndsAsSucceeded()
    {
        _guard.Blocks = true;
        var queued = await QueueAsync(MediaOperationType.EnrichmentPeople, Guid.NewGuid());

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 2, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        var first = _operations.LeaseSnapshot()[0];
        Assert.Equal("PeopleEnrichmentHostedService", first.Owner);
        Assert.Equal([MediaOperationType.EnrichmentPeople], first.Types);
        Assert.Equal(3, first.BatchSize);
        Assert.Equal(TimeSpan.FromMinutes(6), first.Duration);
        var after = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.Succeeded, after.Status);
        Assert.Equal("Contributor lookup completed", after.ResultSummary);
        Assert.Empty(_operations.Renewals);
    }

    [Fact]
    public async Task TheRemainderOfTheCast_IsClaimedOnlyWhenNoFirstPassJobIsWaiting()
    {
        _guard.Blocks = true;
        var queued = await QueueAsync(MediaOperationType.EnrichmentPeopleRemainder, Guid.NewGuid());

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 3, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.Equal([MediaOperationType.EnrichmentPeople], leases[0].Types);
        Assert.Equal([MediaOperationType.EnrichmentPeopleRemainder], leases[1].Types);
        Assert.Equal(3, leases[1].BatchSize);
        Assert.Equal(TimeSpan.FromMinutes(6), leases[1].Duration);
        Assert.Equal(MediaOperationStatus.Succeeded, (await WorkerPin.ReloadAsync(_operations, queued.Id)).Status);
    }

    [Fact]
    public async Task AJobLeftPendingInThePeopleQueue_IsPutBackInTheQueueBeforeTheClaim()
    {
        _guard.Blocks = true;
        var queued = await QueueAsync(MediaOperationType.EnrichmentPeople, Guid.NewGuid(), MediaOperationStatus.Pending);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 2, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);

        Assert.True(_operations.CallCount(nameof(IMediaOperationRepository.RequeueAsync)) >= 1);
        Assert.Equal(MediaOperationStatus.Succeeded, (await WorkerPin.ReloadAsync(_operations, queued.Id)).Status);
    }

    [Fact]
    public async Task WhileTheEnginePausesEnrichment_NothingIsClaimed()
    {
        await _gate.PauseAndDrainAsync(TimeSpan.FromSeconds(5));

        await _worker.StartAsync(CancellationToken.None);
        await Task.Delay(500);

        Assert.Equal(0, _operations.LeaseCount);
        _gate.Resume();
        Assert.True(await WorkerPin.UntilAsync(() => _operations.LeaseCount >= 1, TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AJobWithoutAnEntity_FailsAndIsRetriedInFiveMinutes_ThenNeedsAttentionOnItsThirdAttempt()
    {
        var queued = await QueueAsync(MediaOperationType.EnrichmentPeople, null);

        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _operations.CallCount(nameof(IMediaOperationRepository.MarkFailedRetryableAsync)) >= 1, TimeSpan.FromSeconds(10)));
        var waiting = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.Equal(MediaOperationStatus.RetryWaiting, waiting.Status);
        Assert.Equal("Contributor operation has no entity.", waiting.LastError);
        WorkerPin.AssertRetryIn(waiting.NextRetryAt, TimeSpan.FromMinutes(5));

        WorkerPin.SkipRetryWait(_database, queued.Id);
        _signals.RaiseAll();
        Assert.True(await WorkerPin.UntilAsync(
            () => _real.GetByIdAsync(queued.Id).Result!.Status == MediaOperationStatus.Blocked, TimeSpan.FromSeconds(15)));
        await _worker.StopAsync(CancellationToken.None);

        var blocked = await WorkerPin.ReloadAsync(_operations, queued.Id);
        Assert.StartsWith("Contributor lookup needs attention after repeated failures: ", blocked.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContributorPausePreservesDeadlineAndDoesNotUseFailureBudget()
    {
        var queued = await QueueAsync(MediaOperationType.EnrichmentPeople, Guid.NewGuid());
        _guard.Pause = TimeSpan.FromMinutes(7);
        await _worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => _real.GetByIdAsync(queued.Id).Result!.Status == MediaOperationStatus.RetryWaiting,
            TimeSpan.FromSeconds(10)));
        await _worker.StopAsync(CancellationToken.None);
        var waiting = await WorkerPin.ReloadAsync(_operations, queued.Id);
        WorkerPin.AssertRetryIn(waiting.NextRetryAt, _guard.Pause.Value);
        Assert.Equal(0, waiting.PoisonAttemptCount);
    }

    private sealed class Guard : IExternalLookupGuard
    {
        public bool Blocks { get; set; }
        public TimeSpan? Pause { get; set; }

        public bool BlocksLibrary(string? libraryId) => Blocks;

        public IReadOnlyCollection<string> GetBlockedLibraryIds() => [];

        public Task<bool> BlocksEntityAsync(Guid entityId, CancellationToken ct = default) => Pause is { } pause
            ? throw new MediaEngine.Domain.Jobs.RateLimitedDependencyException("Pause", pause)
            : Task.FromResult(Blocks);
    }
}

/// <summary>The contributor lookup worker's waits. Its own class so the long waits run beside the other tests.</summary>
public sealed class PeopleEnrichmentWorkerWaitPinTests : IDisposable
{
    private readonly WorkSignal _signals = new();
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_people_wait_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly RecordingOperationRepository _operations;
    private readonly ServiceProvider _services;
    private readonly PeopleEnrichmentHostedService _worker;

    public PeopleEnrichmentWorkerWaitPinTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _operations = new RecordingOperationRepository(new MediaOperationRepository(_database, _signals));
        var people = new PersonEnrichmentWorker(
            null!, null!, null!, null!, null!, null!, null!, NullLogger<PersonEnrichmentWorker>.Instance);
        _services = new ServiceCollection()
            .AddSingleton<IMediaOperationRepository>(_operations)
            .AddSingleton(people)
            .BuildServiceProvider();
        _worker = new PeopleEnrichmentHostedService(
            _operations, _signals, _services.GetRequiredService<IServiceScopeFactory>(), new EnrichmentPipelineExecutionGate(), NullLogger<PeopleEnrichmentHostedService>.Instance);
    }

    public void Dispose()
    {
        _services.Dispose();
        TestTemp.ReleaseSqlitePool(_path);
        _database.Dispose();
    }

    [Fact]
    public async Task AfterAnError_TheLoopLooksAgainAfterTenSeconds_AndAfterAnEmptyPassItWaitsForWork()
    {
        _operations.FailNextLeases(1);

        await _worker.StartAsync(CancellationToken.None);
        await WorkerPin.AssertWaitsForWorkAsync(_operations, _signals, MediaOperationType.EnrichmentPeopleRemainder, looks: 3);
        await _worker.StopAsync(CancellationToken.None);

        var leases = _operations.LeaseSnapshot();
        Assert.InRange(leases[1].At - leases[0].At, TimeSpan.FromSeconds(9.8), TimeSpan.FromSeconds(15));
    }
}
