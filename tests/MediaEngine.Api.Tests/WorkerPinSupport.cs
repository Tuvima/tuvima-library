using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Hosting;

namespace MediaEngine.Api.Tests;

/// <summary>Shared pieces of the tests that pin how each background worker uses the shared task list (health pass WP17).</summary>
internal static class WorkerPin
{
    /// <summary>Observe the delay the worker actually armed, then release it without depending on thread scheduling.</summary>
    public static async Task AssertFailureWaitAsync(
        BackgroundService worker, RecordingOperationRepository operations, SteppingClock clock,
        int seconds, WorkSignal? signals = null, string? wakeType = null, int looks = 2)
    {
        operations.FailNextLeases(1);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var timer = await clock.ExpectTimerAsync(worker, TimeSpan.FromSeconds(seconds));
            Assert.Equal(1, operations.LeaseCount);
            clock.Fire(timer);
            Assert.True(await UntilAsync(() => operations.LeaseCount >= looks, TimeSpan.FromSeconds(10)));
            if (signals is not null && wakeType is not null)
            {
                await AssertWaitsForWorkAsync(operations, signals, wakeType, looks);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>The claim owner text a worker writes, which is stored on the task row: the machine name and the worker's own suffix.</summary>
    public static string Owner(string suffix) => Environment.MachineName + ":" + suffix;

    public static Task<MediaOperation> QueueAsync(
        IMediaOperationRepository operations, string type, Guid? entityId, string kind = MediaOperationKind.Maintenance, string queue = "default") =>
        operations.EnsureAsync(new MediaOperation
        {
            OperationType = type,
            OperationKind = kind,
            EntityId = entityId,
            EntityKind = entityId is null ? null : "Item",
            Status = MediaOperationStatus.Queued,
            Stage = MediaOperationStage.Queued,
            QueueName = queue,
            IdempotencyKey = $"pin:{Guid.NewGuid():N}",
        });

    /// <summary>Clears a retry wait so the next claim can take the task again, keeping every count it has built up.</summary>
    public static void SkipRetryWait(IDatabaseConnection database, Guid id)
    {
        using var connection = database.CreateConnection();
        connection.Execute("UPDATE media_operations SET next_retry_at = NULL WHERE id = @id;", new { id });
    }

    /// <summary>The retry time lies this far from now, give or take a little for the test's own running time.</summary>
    public static void AssertRetryIn(DateTimeOffset? nextRetryAt, TimeSpan expected)
    {
        Assert.NotNull(nextRetryAt);
        var wait = nextRetryAt!.Value - DateTimeOffset.UtcNow;
        Assert.InRange(wait, expected - TimeSpan.FromSeconds(20), expected + TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// An idle worker does not look again on a timer (health pass WP21): after <paramref name="looks"/> claims the count stays put, a
    /// task of the worker's kind being announced wakes it at once, and a task of another kind does not.
    /// </summary>
    public static async Task AssertWaitsForWorkAsync(RecordingOperationRepository operations, WorkSignal signals, string type, int looks)
    {
        Assert.True(await UntilAsync(() => operations.LeaseCount >= looks, TimeSpan.FromSeconds(20)));
        await Task.Delay(1500);
        Assert.Equal(looks, operations.LeaseCount);

        signals.Raise("a-kind-nobody-takes");
        await Task.Delay(500);
        Assert.Equal(looks, operations.LeaseCount);

        signals.Raise(type);
        Assert.True(await UntilAsync(() => operations.LeaseCount > looks, TimeSpan.FromSeconds(5)));
    }

    public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }

    public static async Task<MediaOperation> ReloadAsync(IMediaOperationRepository operations, Guid id) =>
        (await operations.GetByIdAsync(id))!;
}
