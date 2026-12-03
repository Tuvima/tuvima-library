using System.Text.RegularExpressions;
using MediaEngine.Api.Services;
using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Upkeep;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// A worker that claims several tasks at once and works through them one by one: while it is alive the Engine's rescue of lost
/// tasks must not take the tasks it has not reached yet, nor the one it is on, however long that one takes.
/// </summary>
public sealed class LeasedBatchRunnerTests : IDisposable
{
    private const string Worker = "test-worker:batch";
    private static readonly TimeSpan Lease = TimeSpan.FromMilliseconds(800);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima_leased_batch_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly MediaOperationRepository _operations;

    public LeasedBatchRunnerTests()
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
    public async Task RunAsync_KeepsTasksTheWorkerHasNotReachedYet_WhileTheRescueRuns()
    {
        var batch = await ClaimAsync(2);
        using var rescue = StartRescue();
        var statusWhenReached = new Dictionary<Guid, string>();

        await LeasedBatchRunner.RunAsync(_operations, NullLogger.Instance, Worker, batch, Lease, async operation =>
        {
            statusWhenReached[operation.Id] = (await _operations.GetByIdAsync(operation.Id))!.Status;
            await Task.Delay(2300);
            await _operations.MarkSucceededAsync(operation.Id);
        }, CancellationToken.None, renewEvery: TimeSpan.FromMilliseconds(100));

        // Each later task was waited on for longer than its lease and the heartbeat grace, yet is still the worker's when reached.
        Assert.All(batch, operation => Assert.Equal("leased", statusWhenReached[operation.Id]));
        Assert.All(batch, operation => Assert.Equal("succeeded", _operations.GetByIdAsync(operation.Id).Result!.Status));
    }

    [Fact]
    public async Task RunAsync_KeepsASingleLongTask_WhileTheRescueRuns()
    {
        var batch = await ClaimAsync(1);
        using var rescue = StartRescue();
        string? statusAtTheEnd = null;
        string? ownerAtTheEnd = null;

        await LeasedBatchRunner.RunAsync(_operations, NullLogger.Instance, Worker, batch, Lease, async operation =>
        {
            await _operations.UpdateStageAsync(operation.Id, MediaOperationStage.Parsing, 10);
            await Task.Delay(2300);
            var current = await _operations.GetByIdAsync(operation.Id);
            statusAtTheEnd = current!.Status;
            ownerAtTheEnd = current.LeaseOwner;
            await _operations.MarkSucceededAsync(operation.Id);
        }, CancellationToken.None, renewEvery: TimeSpan.FromMilliseconds(100));

        Assert.Equal("running", statusAtTheEnd);
        Assert.Equal(Worker, ownerAtTheEnd);
    }

    [Fact]
    public async Task RunAsync_DoesNotReviveATaskThatFinishedOrWasPausedMeanwhile()
    {
        var batch = await ClaimAsync(2);
        MediaOperation? pausedWhileWorkerWasBusy = null;

        await LeasedBatchRunner.RunAsync(_operations, NullLogger.Instance, Worker, batch, Lease, async operation =>
        {
            if (operation.Id == batch[0].Id)
            {
                // A person pauses the second task while the worker is on the first.
                await _operations.PauseAsync(batch[1].Id);
                await Task.Delay(300);
                pausedWhileWorkerWasBusy = await _operations.GetByIdAsync(batch[1].Id);
            }

            await _operations.MarkSucceededAsync(operation.Id);
        }, CancellationToken.None, renewEvery: TimeSpan.FromMilliseconds(50));

        Assert.Equal("paused", pausedWhileWorkerWasBusy!.Status);
        Assert.Null(pausedWhileWorkerWasBusy.LeaseOwner);
        Assert.Null(pausedWhileWorkerWasBusy.LeaseExpiresAt);
    }

    [Fact]
    public async Task RunAsync_StopsRenewingOnceTheBatchIsDone_SoALostWorkerIsStillRescued()
    {
        var batch = await ClaimAsync(1);

        await LeasedBatchRunner.RunAsync(_operations, NullLogger.Instance, Worker, batch, Lease, _ => Task.CompletedTask,
            CancellationToken.None, renewEvery: TimeSpan.FromMilliseconds(40));
        await Task.Delay(Lease + TimeSpan.FromMilliseconds(300));

        // The task was never marked finished (the worker "died" after its last item): nothing keeps its lease alive any more.
        Assert.Equal(1, await _operations.ReclaimLapsedLeasesAsync(TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public void EveryWorkerThatClaimsMoreThanOneTaskAtOnce_KeepsTheRestOfItsBatchAlive()
    {
        var root = FindRepoRoot();
        var claimsABatch = new Regex(@"LeaseNextAsync\(.*?batchSize:\s*(?<size>\d+)", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var offenders = new[] { "MediaEngine.Api", "MediaEngine.Application" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(file => (File: file, Source: File.ReadAllText(file)))
            .Where(entry => entry.Source.Contains("operations.LeaseNextAsync(", StringComparison.OrdinalIgnoreCase)
                || entry.Source.Contains("_operations.LeaseNextAsync(", StringComparison.OrdinalIgnoreCase))
            .Where(entry => claimsABatch.Matches(entry.Source).Any(match => int.Parse(match.Groups["size"].Value) > 1))
            .Where(entry => !entry.Source.Contains(nameof(LeasedBatchRunner), StringComparison.Ordinal))
            .Select(entry => Path.GetRelativePath(root, entry.File))
            .ToList();

        Assert.Empty(offenders);
        Assert.Contains(nameof(LeasedBatchRunner), File.ReadAllText(Path.Combine(root, "src", "MediaEngine.Application", "Pipeline", "MediaOperationWorker.cs")), StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }

    private async Task<IReadOnlyList<MediaOperation>> ClaimAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await _operations.EnsureAsync(new MediaOperation
            {
                OperationType = MediaOperationType.IngestionFile,
                OperationKind = MediaOperationKind.Ingestion,
                Status = MediaOperationStatus.Queued,
                Stage = MediaOperationStage.Queued,
                QueueName = "batch-test",
                Priority = 100,
                PositionKey = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + i,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                IdempotencyKey = $"batch:{Guid.NewGuid():N}",
            });
        }

        var claimed = await _operations.LeaseNextAsync(Worker, [], count, Lease);
        Assert.Equal(count, claimed.Count);
        return claimed;
    }

    private RescueHandle StartRescue()
    {
        var service = new MediaOperationRecoveryHostedService(
            _operations,
            NullLogger<MediaOperationRecoveryHostedService>.Instance,
            rescueInterval: TimeSpan.FromMilliseconds(80),
            heartbeatGrace: TimeSpan.FromMilliseconds(1200),
            // These tests are about the rescue while the Engine runs: the batch was claimed after the Engine started.
            engineStartedAt: DateTimeOffset.UtcNow.AddHours(-1));
        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        return new RescueHandle(service);
    }

    private sealed class RescueHandle(MediaOperationRecoveryHostedService service) : IDisposable
    {
        public void Dispose() => service.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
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
