using Xunit;

namespace MediaEngine.Ingestion.Tests;

public sealed class HashLeaseTests
{
    [Fact]
    public async Task CancelledWaiterDoesNotReleaseOwnerOrSplitTheQueue()
    {
        var guard = new ConcurrencyGuard();
        using var first = await guard.AcquireHashLockAsync("same", default);
        using var cancel = new CancellationTokenSource();
        var abandoned = guard.AcquireHashLockAsync("same", cancel.Token);
        var second = guard.AcquireHashLockAsync("same", default);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        Assert.False(second.IsCompleted);
        guard.Cleanup();
        first.Dispose();
        first.Dispose();
        using var owner = await second.WaitAsync(TimeSpan.FromSeconds(5));
        var third = guard.AcquireHashLockAsync("same", default);
        Assert.False(third.IsCompleted);
        owner.Dispose();
        (await third.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        Assert.Equal(0, guard.TotalTrackedLocks);
    }
}
