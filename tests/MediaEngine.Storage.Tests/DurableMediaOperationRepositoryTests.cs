using Dapper;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Storage.Tests;

public sealed class DurableMediaOperationRepositoryTests : IDisposable
{
    private readonly string _dbPath;
    private readonly DatabaseConnection _db;

    public DurableMediaOperationRepositoryTests()
    {
        DapperConfiguration.Configure();
        _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_operations_{Guid.NewGuid():N}.db");
        _db = new DatabaseConnection(_dbPath);
        _db.InitializeSchema();
        _db.RunStartupChecks();
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch { }
        try { File.Delete(_dbPath); } catch { }
    }

    [Fact]
    public async Task BaselineBacklogCountsOnlyOpenOperationsWithoutIncludingFileNames()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        await repo.EnsureAsync(NewOperation("first", sourcePath: "C:/watch/movie.mkv"));
        await repo.EnsureAsync(NewOperation("second", sourcePath: "C:/watch/another.mkv"));
        using var db = _db.CreateConnection();
        var summary = Assert.Single(MediaOperationRepository.ReadOutstandingCounts(db));
        Assert.Equal(2, summary.Count);
        Assert.Null(summary.EarliestRetry);
        db.Execute("UPDATE media_operations SET status = 'succeeded' WHERE idempotency_key = 'first'");
        db.Execute("UPDATE media_operations SET status = 'retry_waiting', next_retry_at = '2027-01-01T00:00:00Z' WHERE idempotency_key = 'second'");
        var waiting = Assert.Single(MediaOperationRepository.ReadOutstandingCounts(db));
        Assert.Equal(1, waiting.Count);
        Assert.Equal("2027-01-01T00:00:00Z", waiting.EarliestRetry);
        Assert.DoesNotContain("watch", waiting.ToString());
    }

    [Fact]
    public async Task EnsureAsync_IsIdempotentByIdempotencyKey()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var key = $"ingestion:file:C:/watch/movie.mkv:{Guid.NewGuid():N}";

        var first = await repo.EnsureAsync(NewOperation(key, sourcePath: "C:/watch/movie.mkv"));
        var second = await repo.EnsureAsync(NewOperation(key, sourcePath: "C:/watch/movie-renamed.mkv"));

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("C:/watch/movie.mkv", second.SourcePath);
        Assert.Single(await repo.GetQueueAsync("ingestion", 10));
    }

    [Fact]
    public async Task EnsureAsync_KeepsWhoAskedForTheWork_SoItIsJudgedByThemWhenItRunsLater()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var asked = await repo.EnsureAsync(NewOperation($"manual:{Guid.NewGuid():N}"));
        var key = $"manual-text-track:{Guid.NewGuid():N}";

        var created = await repo.EnsureAsync(new MediaOperation
        {
            OperationType = MediaOperationType.TextTrackLyrics,
            OperationKind = MediaOperationKind.TextTrack,
            Status = MediaOperationStatus.Queued,
            QueueName = "text_track",
            RequestedAudience = "adults",
            IdempotencyKey = key,
        });

        Assert.Null(asked.RequestedAudience);
        Assert.Equal("adults", created.RequestedAudience);
        Assert.Equal("adults", (await repo.GetByIdempotencyKeyAsync(key))!.RequestedAudience);
    }

    [Fact]
    public async Task GetByIdempotencyKeyAsync_ReturnsTrackedOperation()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var key = $"ingestion:file:C:/watch/restart.epub:{Guid.NewGuid():N}";
        var created = await repo.EnsureAsync(NewOperation(
            key,
            sourcePath: "C:/watch/restart.epub"));

        var found = await repo.GetByIdempotencyKeyAsync(key);
        var missing = await repo.GetByIdempotencyKeyAsync($"missing:{Guid.NewGuid():N}");

        Assert.NotNull(found);
        Assert.Equal(created.Id, found.Id);
        Assert.Null(missing);
    }

    [Fact]
    public async Task GetActiveBySourcePathAsync_ReturnsInFlightOperationAcrossFingerprintChanges()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var sourcePath = Path.GetFullPath("C:/watch/restart.epub");
        var active = await repo.EnsureAsync(NewOperation(
            $"ingestion:file:{sourcePath}:100:1",
            sourcePath: sourcePath,
            status: MediaOperationStatus.Running));
        await repo.EnsureAsync(NewOperation(
            $"ingestion:file:{sourcePath}:100:0",
            sourcePath: sourcePath,
            status: MediaOperationStatus.Succeeded));

        var found = await repo.GetActiveBySourcePathAsync(sourcePath);

        Assert.NotNull(found);
        Assert.Equal(active.Id, found.Id);
    }

    [Fact]
    public async Task GetActiveBySourcePathAsync_IgnoresOnlyTerminalOperations()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var sourcePath = Path.GetFullPath("C:/watch/completed.epub");
        await repo.EnsureAsync(NewOperation(
            $"ingestion:file:{sourcePath}:100:1",
            sourcePath: sourcePath,
            status: MediaOperationStatus.Succeeded));

        var found = await repo.GetActiveBySourcePathAsync(sourcePath);

        Assert.Null(found);
    }

    [Theory]
    [InlineData(MediaOperationStatus.Pending)]
    [InlineData(MediaOperationStatus.Queued)]
    [InlineData(MediaOperationStatus.Leased)]
    [InlineData(MediaOperationStatus.Running)]
    [InlineData(MediaOperationStatus.RetryWaiting)]
    [InlineData(MediaOperationStatus.FailedRetryable)]
    [InlineData(MediaOperationStatus.Interrupted)]
    [InlineData(MediaOperationStatus.Paused)]
    public async Task GetNewestUnfinishedByEntityAsync_ReturnsAnOperationThatIsNotInATerminalStatus(string status)
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        var saved = await repo.EnsureAsync(NewTextTrackLookup(entityId, status));

        var found = await repo.GetNewestUnfinishedByEntityAsync(entityId, MediaOperationType.TextTrackLyrics);

        Assert.Equal(saved.Id, found?.Id);
    }

    [Theory]
    [InlineData(MediaOperationStatus.Succeeded)]
    [InlineData(MediaOperationStatus.NoResult)]
    [InlineData(MediaOperationStatus.Blocked)]
    [InlineData(MediaOperationStatus.FailedTerminal)]
    [InlineData(MediaOperationStatus.DeadLettered)]
    [InlineData(MediaOperationStatus.Cancelled)]
    public async Task GetNewestUnfinishedByEntityAsync_IgnoresAnOperationInATerminalStatus(string status)
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        await repo.EnsureAsync(NewTextTrackLookup(entityId, status));

        var found = await repo.GetNewestUnfinishedByEntityAsync(entityId, MediaOperationType.TextTrackLyrics);

        Assert.Null(found);
    }

    [Fact]
    public async Task GetLatestBySourcePathAsync_ReturnsTerminalOperationForTrackedPath()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var sourcePath = Path.GetFullPath("C:/watch/completed.epub");
        var terminal = await repo.EnsureAsync(NewOperation(
            $"ingestion:file:{sourcePath}:100:1",
            sourcePath: sourcePath,
            status: MediaOperationStatus.Succeeded));

        var found = await repo.GetLatestBySourcePathAsync(sourcePath);

        Assert.NotNull(found);
        Assert.Equal(terminal.Id, found.Id);
        Assert.Equal(MediaOperationStatus.Succeeded, found.Status);
    }

    [Fact]
    public async Task LeaseNextAsync_LeasesQueuedRowsAndIgnoresActiveLease()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        await repo.EnsureAsync(NewOperation($"ingestion:file:{Guid.NewGuid():N}"));

        var leased = await repo.LeaseNextAsync(
            "worker-1",
            [MediaOperationType.IngestionFile],
            batchSize: 1,
            leaseDuration: TimeSpan.FromMinutes(5));

        var secondLease = await repo.LeaseNextAsync(
            "worker-2",
            [MediaOperationType.IngestionFile],
            batchSize: 1,
            leaseDuration: TimeSpan.FromMinutes(5));

        Assert.Single(leased);
        Assert.Equal(MediaOperationStatus.Leased, leased[0].Status);
        Assert.Equal("worker-1", leased[0].LeaseOwner);
        Assert.Empty(secondLease);
    }

    [Fact]
    public async Task EnsureAsync_StoresOperationIdsAsGuidBlobs()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        var operation = await repo.EnsureAsync(NewOperation(
            $"ingestion:file:{Guid.NewGuid():N}",
            entityId: entityId));

        using var conn = _db.CreateConnection();
        var storageTypes = conn.QuerySingle<(string IdType, string EntityIdType)>("""
            SELECT typeof(id) AS IdType,
                   typeof(entity_id) AS EntityIdType
            FROM media_operations
            WHERE idempotency_key = @key;
            """, new { key = operation.IdempotencyKey });
        var byEntity = await repo.GetByEntityAsync(entityId);

        Assert.Equal("blob", storageTypes.IdType);
        Assert.Equal("blob", storageTypes.EntityIdType);
        Assert.Single(byEntity);
        Assert.Equal(entityId, byEntity[0].EntityId);
    }

    [Fact]
    public async Task TerminalMarkers_SetExpectedStatusAndCompletion()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"identity:{Guid.NewGuid():N}"));

        await repo.MarkSucceededAsync(operation.Id, "completed");
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.NotNull(updated);
        Assert.Equal(MediaOperationStatus.Succeeded, updated.Status);
        Assert.Equal(100, updated.ProgressPercent);
        Assert.NotNull(updated.CompletedAt);
    }

    [Fact]
    public async Task ReclaimStuckAsync_MarksExpiredRunningWorkInterrupted()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation(
            $"plugin:{Guid.NewGuid():N}",
            status: MediaOperationStatus.Running,
            heartbeatAt: DateTimeOffset.UtcNow.AddHours(-1)));

        var reclaimed = await repo.ReclaimStuckAsync(TimeSpan.FromMinutes(10));
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.Equal(1, reclaimed);
        Assert.NotNull(updated);
        Assert.Equal(MediaOperationStatus.Interrupted, updated.Status);
        Assert.Null(updated.LeaseOwner);
    }

    [Fact]
    public async Task ReclaimLapsedLeasesAsync_HandsBackATaskWhoseLeaseLapsedAndWorkerWentQuiet_SoItCanBeLeasedAgain()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("dead-worker", [], 1, TimeSpan.FromMinutes(2));
        BackdateClaim(operation.Id, leaseExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1), heartbeatAt: DateTimeOffset.UtcNow.AddMinutes(-5));

        var reclaimed = await repo.ReclaimLapsedLeasesAsync(TimeSpan.FromMinutes(2));
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.Equal(1, reclaimed);
        Assert.Equal(MediaOperationStatus.Interrupted, updated!.Status);
        Assert.Null(updated.LeaseOwner);
        Assert.Null(updated.LeaseExpiresAt);
        Assert.Equal(operation.Id, Assert.Single(await repo.LeaseNextAsync("next-worker", [], 1, TimeSpan.FromMinutes(2))).Id);
    }

    [Fact]
    public async Task ReclaimLapsedLeasesAsync_LeavesATaskAlone_WhileItsLeaseIsValid()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("busy-worker", [], 1, TimeSpan.FromMinutes(30));
        BackdateClaim(operation.Id, leaseExpiresAt: DateTimeOffset.UtcNow.AddMinutes(20), heartbeatAt: DateTimeOffset.UtcNow.AddMinutes(-10));

        var reclaimed = await repo.ReclaimLapsedLeasesAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(0, reclaimed);
        Assert.Equal(MediaOperationStatus.Leased, (await repo.GetByIdAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task ReclaimLapsedLeasesAsync_LeavesATaskAlone_WhenItsLeaseLapsedButItsWorkerStillReports()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("busy-worker", [], 1, TimeSpan.FromMinutes(2));
        BackdateClaim(operation.Id, leaseExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1), heartbeatAt: DateTimeOffset.UtcNow.AddSeconds(-20));

        var reclaimed = await repo.ReclaimLapsedLeasesAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(0, reclaimed);
        var updated = await repo.GetByIdAsync(operation.Id);
        Assert.Equal(MediaOperationStatus.Leased, updated!.Status);
        Assert.Equal("busy-worker", updated.LeaseOwner);
    }

    [Fact]
    public async Task ReclaimLapsedLeasesAsync_DoesNotTouchRunningWorkThatHoldsNoWorkerLease()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation(
            $"ingestion:{Guid.NewGuid():N}",
            status: MediaOperationStatus.Running,
            heartbeatAt: DateTimeOffset.UtcNow.AddHours(-1)));

        var reclaimed = await repo.ReclaimLapsedLeasesAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(0, reclaimed);
        Assert.Equal(MediaOperationStatus.Running, (await repo.GetByIdAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task RenewLeasesAsync_KeepsTheClaimOfTheOwnerAlive_SoTheRescueLeavesIt()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("batch-worker", [], 1, TimeSpan.FromMinutes(2));
        BackdateClaim(operation.Id, leaseExpiresAt: DateTimeOffset.UtcNow.AddMinutes(-1), heartbeatAt: DateTimeOffset.UtcNow.AddMinutes(-5));

        var renewed = await repo.RenewLeasesAsync("batch-worker", [operation.Id], TimeSpan.FromMinutes(2));
        var reclaimed = await repo.ReclaimLapsedLeasesAsync(TimeSpan.FromMinutes(2));

        Assert.Equal(1, renewed);
        Assert.Equal(0, reclaimed);
        var updated = await repo.GetByIdAsync(operation.Id);
        Assert.Equal(MediaOperationStatus.Leased, updated!.Status);
        Assert.True(updated.LeaseExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task RenewLeasesAsync_DoesNotTouchWorkAnotherWorkerHoldsOrThatIsNoLongerClaimed()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var someoneElses = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        var paused = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("other-worker", [], 2, TimeSpan.FromMinutes(2));
        await repo.PauseAsync(paused.Id);

        var renewed = await repo.RenewLeasesAsync("batch-worker", [someoneElses.Id, paused.Id], TimeSpan.FromMinutes(30));

        Assert.Equal(0, renewed);
        Assert.Equal(MediaOperationStatus.Paused, (await repo.GetByIdAsync(paused.Id))!.Status);
        Assert.True((await repo.GetByIdAsync(someoneElses.Id))!.LeaseExpiresAt < DateTimeOffset.UtcNow.AddMinutes(5));
    }

    [Fact]
    public async Task ReclaimLapsedLeasesAsync_DoesNotReopenFinishedWork()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"rescue:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("worker", [], 1, TimeSpan.FromMinutes(2));
        await repo.MarkSucceededAsync(operation.Id);

        var reclaimed = await repo.ReclaimLapsedLeasesAsync(TimeSpan.Zero);

        Assert.Equal(0, reclaimed);
        Assert.Equal(MediaOperationStatus.Succeeded, (await repo.GetByIdAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task ReclaimOrphanedByEarlierEngineAsync_HandsBackWorkTheDeadEngineHeldEvenWithAFreshHeartbeatAndAValidLease()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"scrub:{Guid.NewGuid():N}"));
        await repo.LeaseNextAsync("scrub-worker", [], 1, TimeSpan.FromHours(2));
        // The previous Engine was killed 20 seconds after its last heartbeat; this Engine starts a moment later.
        BackdateClaim(operation.Id, leaseExpiresAt: DateTimeOffset.UtcNow.AddHours(2), heartbeatAt: DateTimeOffset.UtcNow.AddSeconds(-20));
        BackdateUpdate(operation.Id, DateTimeOffset.UtcNow.AddSeconds(-20));

        var reclaimed = await repo.ReclaimOrphanedByEarlierEngineAsync(DateTimeOffset.UtcNow.AddSeconds(-5));
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.Equal(1, reclaimed);
        Assert.Equal(MediaOperationStatus.Interrupted, updated!.Status);
        Assert.Null(updated.LeaseOwner);
        Assert.Equal(operation.Id, Assert.Single(await repo.LeaseNextAsync("next-worker", [], 1, TimeSpan.FromMinutes(2))).Id);
    }

    [Fact]
    public async Task ReclaimOrphanedByEarlierEngineAsync_LeavesWorkAWorkerClaimedAfterThisEngineStarted()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var engineStartedAt = DateTimeOffset.UtcNow.AddSeconds(-30);
        var leased = await repo.EnsureAsync(NewOperation($"scrub:{Guid.NewGuid():N}"));
        var running = await repo.EnsureAsync(NewOperation($"ingest:{Guid.NewGuid():N}", status: MediaOperationStatus.Running));
        await repo.LeaseNextAsync("live-worker", [], 1, TimeSpan.FromHours(2));
        await repo.UpdateStageAsync(running.Id, MediaOperationStage.ProviderLookup, 10);

        var reclaimed = await repo.ReclaimOrphanedByEarlierEngineAsync(engineStartedAt);

        Assert.Equal(0, reclaimed);
        Assert.Equal(MediaOperationStatus.Leased, (await repo.GetByIdAsync(leased.Id))!.Status);
        Assert.Equal(MediaOperationStatus.Running, (await repo.GetByIdAsync(running.Id))!.Status);
    }

    [Fact]
    public async Task ReclaimOrphanedByEarlierEngineAsync_DoesNotReopenFinishedOrPausedWork()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var finished = await repo.EnsureAsync(NewOperation($"done:{Guid.NewGuid():N}"));
        var paused = await repo.EnsureAsync(NewOperation($"paused:{Guid.NewGuid():N}"));
        await repo.MarkSucceededAsync(finished.Id);
        await repo.PauseAsync(paused.Id);

        var reclaimed = await repo.ReclaimOrphanedByEarlierEngineAsync(DateTimeOffset.UtcNow.AddMinutes(1));

        Assert.Equal(0, reclaimed);
        Assert.Equal(MediaOperationStatus.Succeeded, (await repo.GetByIdAsync(finished.Id))!.Status);
        Assert.Equal(MediaOperationStatus.Paused, (await repo.GetByIdAsync(paused.Id))!.Status);
    }

    [Theory]
    [InlineData("QidResolved", "succeeded")]
    [InlineData("Hydrating", "succeeded")]
    [InlineData("UniverseEnriching", "succeeded")]
    [InlineData("Ready", "succeeded")]
    [InlineData("ReadyWithoutUniverse", "succeeded")]
    [InlineData("QidNoMatch", "no_result")]
    public async Task CloseBridgeOperationsOfFinishedJobsAsync_ResolvesAnInterruptedBridgeTaskWhoseIdentityJobHasMovedPastTheBridge(
        string jobState, string expectedStatus)
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        await CreateJobAsync(entityId, jobState);
        var operation = await repo.EnsureAsync(NewBridgeOperation(entityId, MediaOperationStatus.Interrupted));

        var closed = await repo.CloseBridgeOperationsOfFinishedJobsAsync();
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.Equal(1, closed);
        Assert.Equal(expectedStatus, updated!.Status);
        Assert.NotNull(updated.CompletedAt);
        Assert.Empty(await repo.LeaseNextAsync("any-worker", [], 10, TimeSpan.FromMinutes(2)));
    }

    [Theory]
    [InlineData("Queued")]
    [InlineData("RetailMatched")]
    [InlineData("BridgeSearching")]
    public async Task CloseBridgeOperationsOfFinishedJobsAsync_LeavesABridgeTaskAloneWhileItsIdentityJobStillHasTheBridgeAhead(string jobState)
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        await CreateJobAsync(entityId, jobState);
        var operation = await repo.EnsureAsync(NewBridgeOperation(entityId, MediaOperationStatus.Interrupted));

        var closed = await repo.CloseBridgeOperationsOfFinishedJobsAsync();

        Assert.Equal(0, closed);
        Assert.Equal(MediaOperationStatus.Interrupted, (await repo.GetByIdAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task CloseBridgeOperationsOfFinishedJobsAsync_LeavesOtherInterruptedWorkAndRunningBridgeTasksAlone()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        await CreateJobAsync(entityId, "Ready");
        var otherKind = await repo.EnsureAsync(NewOperation($"scrub:{Guid.NewGuid():N}", status: MediaOperationStatus.Interrupted, entityId: entityId));
        var runningBridge = await repo.EnsureAsync(NewBridgeOperation(entityId, MediaOperationStatus.Running));

        var closed = await repo.CloseBridgeOperationsOfFinishedJobsAsync();

        Assert.Equal(0, closed);
        Assert.Equal(MediaOperationStatus.Interrupted, (await repo.GetByIdAsync(otherKind.Id))!.Status);
        Assert.Equal(MediaOperationStatus.Running, (await repo.GetByIdAsync(runningBridge.Id))!.Status);
    }

    [Fact]
    public async Task CloseBridgeOperationsOfFinishedJobsAsync_JudgesByTheNewestIdentityJobOfTheEntity()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var entityId = Guid.NewGuid();
        await CreateJobAsync(entityId, "Ready", updatedAt: DateTimeOffset.UtcNow.AddMinutes(-10));
        await CreateJobAsync(entityId, "RetailMatched", updatedAt: DateTimeOffset.UtcNow.AddMinutes(-1));
        var operation = await repo.EnsureAsync(NewBridgeOperation(entityId, MediaOperationStatus.Interrupted));

        var closed = await repo.CloseBridgeOperationsOfFinishedJobsAsync();

        Assert.Equal(0, closed);
        Assert.Equal(MediaOperationStatus.Interrupted, (await repo.GetByIdAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task UpdateStageAsync_RevivesInterruptedOperationAsRunning()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation(
            $"identity:wikidata:{Guid.NewGuid():N}",
            status: MediaOperationStatus.Interrupted));

        await repo.UpdateStageAsync(operation.Id, MediaOperationStage.ProviderLookup, 35);
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.NotNull(updated);
        Assert.Equal(MediaOperationStatus.Running, updated.Status);
        Assert.Equal(MediaOperationStage.ProviderLookup, updated.Stage);
        Assert.Equal(35, updated.ProgressPercent);
        Assert.NotNull(updated.StartedAt);
    }

    [Fact]
    public async Task MarkFailedRetryableAsync_IncrementsAttemptCount()
    {
        var repo = new MediaOperationRepository(_db, new WorkSignal());
        var operation = await repo.EnsureAsync(NewOperation($"ingestion:file:{Guid.NewGuid():N}"));
        var nextRetryAt = DateTimeOffset.UtcNow.AddMinutes(5);

        await repo.MarkFailedRetryableAsync(operation.Id, "locked", nextRetryAt);
        var updated = await repo.GetByIdAsync(operation.Id);

        Assert.NotNull(updated);
        Assert.Equal(MediaOperationStatus.RetryWaiting, updated.Status);
        Assert.Equal(1, updated.AttemptCount);
        Assert.Equal("locked", updated.LastError);
        Assert.NotNull(updated.NextRetryAt);
    }

    [Fact]
    public async Task EntityCapabilityState_UsesSingleKeyForNullSubKey()
    {
        var repo = new EntityCapabilityStateRepository(_db);
        var entityId = Guid.NewGuid();

        var first = await repo.EnsureAsync(NewCapability(entityId, subKey: null));
        var second = await repo.EnsureAsync(NewCapability(entityId, subKey: null));

        var states = await repo.GetByEntityAsync(entityId);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(states);
    }

    [Fact]
    public async Task EntityCapabilityState_StoresGuidColumnsAsBlobs()
    {
        var repo = new EntityCapabilityStateRepository(_db);
        var entityId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        await repo.EnsureAsync(NewCapability(entityId));
        await repo.MarkQueuedAsync(entityId, CapabilityId.IdentityWikidataBridge, null, operationId);

        using var conn = _db.CreateConnection();
        var storageTypes = conn.QuerySingle<(string IdType, string EntityIdType, string LastOperationIdType)>("""
            SELECT typeof(id) AS IdType,
                   typeof(entity_id) AS EntityIdType,
                   typeof(last_operation_id) AS LastOperationIdType
            FROM entity_capability_states
            WHERE entity_id = @entityId;
            """, new { entityId });
        var state = await repo.GetAsync(entityId, CapabilityId.IdentityWikidataBridge);

        Assert.Equal("blob", storageTypes.IdType);
        Assert.Equal("blob", storageTypes.EntityIdType);
        Assert.Equal("blob", storageTypes.LastOperationIdType);
        Assert.Equal(operationId, state!.LastOperationId);
    }

    [Fact]
    public async Task MediaOperationEvent_StoresGuidColumnsAsBlobs()
    {
        var repo = new MediaOperationEventRepository(_db);
        var operationId = Guid.NewGuid();
        var entityId = Guid.NewGuid();

        await repo.AddAsync(new MediaOperationEvent
        {
            OperationId = operationId,
            EntityId = entityId,
            EventType = "status_changed",
            NewStatus = MediaOperationStatus.Running,
        });

        using var conn = _db.CreateConnection();
        var storageTypes = conn.QuerySingle<(string IdType, string OperationIdType, string EntityIdType)>("""
            SELECT typeof(id) AS IdType,
                   typeof(operation_id) AS OperationIdType,
                   typeof(entity_id) AS EntityIdType
            FROM media_operation_events
            WHERE operation_id = @operationId;
            """, new { operationId });
        var events = await repo.GetByOperationAsync(operationId);

        Assert.Equal("blob", storageTypes.IdType);
        Assert.Equal("blob", storageTypes.OperationIdType);
        Assert.Equal("blob", storageTypes.EntityIdType);
        Assert.Single(events);
        Assert.Equal(entityId, events[0].EntityId);
    }

    [Fact]
    public async Task InvalidateForCapabilityVersionAsync_MarksOlderVersionStale()
    {
        var repo = new EntityCapabilityStateRepository(_db);
        var entityId = Guid.NewGuid();
        await repo.EnsureAsync(NewCapability(entityId, version: "1.0"));

        await repo.InvalidateForCapabilityVersionAsync(CapabilityId.IdentityWikidataBridge, "2.0");
        var updated = await repo.GetAsync(entityId, CapabilityId.IdentityWikidataBridge);

        Assert.NotNull(updated);
        Assert.Equal(EntityCapabilityStatus.Stale, updated.Status);
        Assert.True(updated.Stale);
        Assert.True(updated.NeedsRerun);
    }

    [Fact]
    public async Task EnsureAndNoResult_CompleteVersionedCapabilityRerun()
    {
        var repo = new EntityCapabilityStateRepository(_db);
        var entityId = Guid.NewGuid();
        await repo.EnsureAsync(NewCapability(entityId, version: "1.0"));
        await repo.InvalidateForCapabilityVersionAsync(CapabilityId.IdentityWikidataBridge, "2.0");

        await repo.EnsureAsync(NewCapability(entityId, version: "2.0"));
        await repo.MarkNoResultAsync(entityId, CapabilityId.IdentityWikidataBridge, null, "No statement");
        var updated = await repo.GetAsync(entityId, CapabilityId.IdentityWikidataBridge);

        Assert.NotNull(updated);
        Assert.Equal("2.0", updated.CapabilityVersion);
        Assert.Equal(EntityCapabilityStatus.NoResult, updated.Status);
        Assert.False(updated.Stale);
        Assert.False(updated.NeedsRerun);
    }

    private static MediaOperation NewTextTrackLookup(Guid entityId, string status) => new()
    {
        OperationType = MediaOperationType.TextTrackLyrics,
        OperationKind = MediaOperationKind.TextTrack,
        EntityId = entityId,
        EntityKind = EntityType.MediaAsset.ToString(),
        Status = status,
        Stage = MediaOperationStage.Queued,
        QueueName = "text_track",
        IdempotencyKey = $"lyrics:{Guid.NewGuid():N}",
    };

    private void BackdateClaim(Guid id, DateTimeOffset leaseExpiresAt, DateTimeOffset heartbeatAt)
    {
        using var conn = _db.CreateConnection();
        conn.Execute(
            "UPDATE media_operations SET lease_expires_at = @leaseExpiresAt, heartbeat_at = @heartbeatAt WHERE id = @id;",
            new { id, leaseExpiresAt = leaseExpiresAt.ToString("O"), heartbeatAt = heartbeatAt.ToString("O") });
    }

    private void BackdateUpdate(Guid id, DateTimeOffset updatedAt)
    {
        using var conn = _db.CreateConnection();
        conn.Execute("UPDATE media_operations SET updated_at = @updatedAt WHERE id = @id;", new { id, updatedAt = updatedAt.ToString("O") });
    }

    private async Task CreateJobAsync(Guid entityId, string state, DateTimeOffset? updatedAt = null)
    {
        var job = new IdentityJob
        {
            Id = Guid.NewGuid(),
            EntityId = entityId,
            EntityType = nameof(EntityType.MediaAsset),
            MediaType = nameof(MediaType.Movies),
            Pass = "Quick",
            State = state,
        };
        await new IdentityJobRepository(_db).CreateAsync(job);
        if (updatedAt is { } stamp)
        {
            using var conn = _db.CreateConnection();
            conn.Execute(
                "UPDATE identity_jobs SET updated_at = @stamp, created_at = @stamp WHERE id = @id;",
                new { id = job.Id, stamp = stamp.ToString("O") });
        }
    }

    private static MediaOperation NewBridgeOperation(Guid entityId, string status) => new()
    {
        OperationType = MediaOperationType.IdentityWikidataBridge,
        OperationKind = MediaOperationKind.Identity,
        EntityId = entityId,
        EntityKind = "asset",
        CapabilityId = CapabilityId.IdentityWikidataBridge,
        ProviderId = "wikidata",
        Status = status,
        Stage = MediaOperationStage.Queued,
        QueueName = "identity",
        PositionKey = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        IdempotencyKey = $"identity:{entityId}:wikidata_bridge:test",
    };

    private static MediaOperation NewOperation(
        string idempotencyKey,
        string? sourcePath = null,
        string status = MediaOperationStatus.Queued,
        DateTimeOffset? heartbeatAt = null,
        Guid? entityId = null) => new()
        {
            OperationType = MediaOperationType.IngestionFile,
            OperationKind = MediaOperationKind.Ingestion,
            EntityId = entityId,
            SourcePath = sourcePath,
            Status = status,
            Stage = MediaOperationStage.Queued,
            QueueName = "ingestion",
            Priority = 100,
            PositionKey = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            HeartbeatAt = heartbeatAt,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = idempotencyKey
        };

    private static EntityCapabilityState NewCapability(
        Guid entityId,
        string? subKey = null,
        string version = "1.0") => new()
        {
            EntityId = entityId,
            EntityKind = "asset",
            CapabilityId = CapabilityId.IdentityWikidataBridge,
            CapabilityKind = MediaOperationKind.Identity,
            CapabilityVersion = version,
            SubKey = subKey,
            Status = EntityCapabilityStatus.Succeeded,
            Requiredness = CapabilityRequiredness.Optional,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
}
