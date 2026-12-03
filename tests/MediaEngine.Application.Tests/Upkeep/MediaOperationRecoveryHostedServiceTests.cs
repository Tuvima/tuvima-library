using MediaEngine.Application.Upkeep;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

/// <summary>
/// The rescue of tasks in the shared media-operations list: a task whose worker died while the Engine keeps running is handed
/// back within one rescue interval, and a task still being worked on is never taken from its worker.
/// </summary>
public sealed class MediaOperationRecoveryHostedServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_operation_rescue_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly MediaOperationRepository _operations;

    public MediaOperationRecoveryHostedServiceTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _operations = new MediaOperationRepository(_database, new WorkSignal());
    }

    public void Dispose()
    {
        _database.Dispose();
        TryDelete(_path);
        TryDelete(_path + "-wal");
        TryDelete(_path + "-shm");
    }

    [Fact]
    public async Task RunningService_HandsBackATaskWhoseLeaseLapsed_WithoutARestart()
    {
        var service = NewService();
        await service.StartAsync(CancellationToken.None);
        try
        {
            // A worker claims the task after start-up, then dies: nothing renews the lease or the heartbeat.
            var task = await EnsureQueuedAsync();
            var claimed = await _operations.LeaseNextAsync("dead-worker", [], 1, TimeSpan.FromMilliseconds(150));
            Assert.Equal(task.Id, Assert.Single(claimed).Id);

            var handedBack = await WaitForStatusAsync(task.Id, "interrupted", TimeSpan.FromSeconds(10));

            Assert.True(handedBack, "The task whose worker died stayed claimed while the Engine kept running.");
            Assert.Null((await _operations.GetByIdAsync(task.Id))!.LeaseOwner);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task RunningService_LeavesATaskAloneWhileItsWorkerKeepsTheHeartbeatFresh()
    {
        // A wide grace (3 s) so a loaded test machine that stalls the heartbeat loop for a few hundred
        // milliseconds does not look like a dead worker; the loop below runs past the grace, so the task
        // only survives because the heartbeat keeps arriving.
        var service = NewService(TimeSpan.FromSeconds(3));
        await service.StartAsync(CancellationToken.None);
        try
        {
            var task = await EnsureQueuedAsync();
            await _operations.LeaseNextAsync("live-worker", [], 1, TimeSpan.FromMilliseconds(100));

            // The lease runs out, but the worker keeps reporting progress, as the document readers do.
            var until = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < until)
            {
                await _operations.HeartbeatAsync(task.Id, 40);
                await Task.Delay(25);
            }

            var current = await _operations.GetByIdAsync(task.Id);
            Assert.Equal("leased", current!.Status);
            Assert.Equal("live-worker", current.LeaseOwner);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task RunningService_LeavesATaskAloneWhileItsLeaseIsStillValid()
    {
        var service = NewService();
        await service.StartAsync(CancellationToken.None);
        try
        {
            var task = await EnsureQueuedAsync();
            await _operations.LeaseNextAsync("slow-worker", [], 1, TimeSpan.FromMinutes(30));

            await Task.Delay(TimeSpan.FromSeconds(1.5));

            Assert.Equal("leased", (await _operations.GetByIdAsync(task.Id))!.Status);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Startup_HandsBackATaskTheDeadEngineHeldEvenThoughItsHeartbeatIsFreshAndItsLeaseValid()
    {
        var task = await EnsureQueuedAsync();
        await _operations.LeaseNextAsync("scrub-worker-of-the-dead-engine", [], 1, TimeSpan.FromHours(2));
        await _operations.HeartbeatAsync(task.Id, 40);
        await Task.Delay(50);

        var service = NewService(engineStartedAt: DateTimeOffset.UtcNow);
        await service.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await WaitForStatusAsync(task.Id, "interrupted", TimeSpan.FromSeconds(10)), "The dead Engine's task was not handed back.");
            Assert.Null((await _operations.GetByIdAsync(task.Id))!.LeaseOwner);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Startup_LeavesATaskAloneThatAWorkerClaimedAfterThisEngineStarted()
    {
        var task = await EnsureQueuedAsync();
        await _operations.LeaseNextAsync("live-worker", [], 1, TimeSpan.FromHours(2));

        var service = NewService(heartbeatGrace: TimeSpan.FromSeconds(30), engineStartedAt: DateTimeOffset.UtcNow.AddMinutes(-1));
        await service.StartAsync(CancellationToken.None);
        try
        {
            await Task.Delay(500);

            var current = (await _operations.GetByIdAsync(task.Id))!;
            Assert.Equal("leased", current.Status);
            Assert.Equal("live-worker", current.LeaseOwner);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("Ready", "succeeded")]
    [InlineData("QidNoMatch", "no_result")]
    public async Task Startup_ResolvesAnInterruptedBridgeTaskWhoseIdentityJobAlreadyFinished(string jobState, string expectedStatus)
    {
        var entityId = Guid.NewGuid();
        await new IdentityJobRepository(_database).CreateAsync(new IdentityJob
        {
            Id = Guid.NewGuid(),
            EntityId = entityId,
            EntityType = "MediaAsset",
            MediaType = "Movies",
            Pass = "Quick",
            State = jobState,
        });
        var bridge = await _operations.EnsureAsync(new MediaOperation
        {
            OperationType = MediaOperationType.IdentityWikidataBridge,
            OperationKind = MediaOperationKind.Identity,
            EntityId = entityId,
            EntityKind = "asset",
            Status = MediaOperationStatus.Running,
            Stage = MediaOperationStage.ProviderLookup,
            QueueName = "identity",
            IdempotencyKey = $"identity:{entityId}:wikidata_bridge:test",
        });
        await _operations.UpdateStageAsync(bridge.Id, MediaOperationStage.ProviderLookup, 40);
        await Task.Delay(50);

        var service = NewService(engineStartedAt: DateTimeOffset.UtcNow);
        await service.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await WaitForStatusAsync(bridge.Id, expectedStatus, TimeSpan.FromSeconds(10)), "The bridge task stayed stranded.");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void RescueInterval_IsAFewMinutes_AndLongerThanTheHeartbeatGrace()
    {
        Assert.InRange(MediaOperationRecoveryHostedService.RescueInterval, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10));
        Assert.True(MediaOperationRecoveryHostedService.HeartbeatGrace >= TimeSpan.FromMinutes(1));
        Assert.True(
            MediaOperationRecoveryHostedService.RescueInterval > MediaOperationRecoveryHostedService.HeartbeatGrace,
            "A task must have time to report in between two looks for lost tasks.");
    }

    private MediaOperationRecoveryHostedService NewService(TimeSpan? heartbeatGrace = null, DateTimeOffset? engineStartedAt = null) =>
        new(_operations, NullLogger<MediaOperationRecoveryHostedService>.Instance,
            rescueInterval: TimeSpan.FromMilliseconds(100), heartbeatGrace: heartbeatGrace ?? TimeSpan.FromMilliseconds(400),
            engineStartedAt: engineStartedAt);

    private Task<MediaOperation> EnsureQueuedAsync() => _operations.EnsureAsync(new MediaOperation
    {
        OperationType = MediaOperationType.IngestionFile,
        OperationKind = MediaOperationKind.Ingestion,
        Status = MediaOperationStatus.Queued,
        Stage = MediaOperationStage.Queued,
        QueueName = "rescue-test",
        Priority = 100,
        PositionKey = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        IdempotencyKey = $"rescue:{Guid.NewGuid():N}",
    });

    private async Task<bool> WaitForStatusAsync(Guid id, string status, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if ((await _operations.GetByIdAsync(id))?.Status == status)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A leftover temp file is not worth failing the test run for.
        }
    }
}
