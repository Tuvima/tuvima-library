using MediaEngine.Providers.Services;

namespace MediaEngine.Providers.Tests;

public sealed class SharedWalkMemoTests
{
    [Fact]
    public async Task SameKeyAskedByManyCallers_RunsTheLookupOnce()
    {
        var memo = new SharedWalkMemo<int[]>(TimeSpan.FromMinutes(5));
        var runs = 0;
        Task<int[]> Walk() { Interlocked.Increment(ref runs); return Task.FromResult(new[] { 1, 2 }); }

        var answers = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => memo.GetAsync("show", Walk, a => a.Length > 0, CancellationToken.None)));

        Assert.Equal(1, runs);
        Assert.All(answers, a => Assert.Equal(2, a.Length));
    }

    [Fact]
    public async Task EmptyAnswer_IsNotRemembered_SoTheNextCallerTriesAgain()
    {
        var memo = new SharedWalkMemo<int[]>(TimeSpan.FromMinutes(5));
        var runs = 0;
        Task<int[]> Walk() { runs++; return Task.FromResult(Array.Empty<int>()); }

        await memo.GetAsync("show", Walk, a => a.Length > 0, CancellationToken.None);
        await memo.GetAsync("show", Walk, a => a.Length > 0, CancellationToken.None);

        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task FailureIsSharedWithCurrentWaitersAndOnlyTheNextArrivalRetries()
    {
        var memo = new SharedWalkMemo<int>(TimeSpan.FromMinutes(1));
        var signal = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<int> Fetch() => memo.GetAsync("album", () =>
        {
            Interlocked.Increment(ref calls);
            return signal.Task;
        }, _ => true, default);

        var tracks = Enumerable.Range(0, 6).Select(_ => Fetch()).ToArray();
        signal.SetException(new InvalidOperationException("offline"));
        foreach (var track in tracks)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => track);
        }

        Assert.Equal(1, calls);
        Assert.Equal(3, await memo.GetAsync("album", () => Task.FromResult(3), _ => true, default));
    }

    [Fact]
    public async Task OnlyTheLastWaitingCallerCanCancelTheTransportAndTheNextRequestCanStart()
    {
        var memo = new SharedWalkMemo<int>(TimeSpan.FromMinutes(5));
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        // Observe the transport task itself. A second cancellation registration can
        // be disposed by the delay's continuation before its callback gets to run.
        Task<int>? transport = null;
        Task<int> Fetch(CancellationToken token) => transport = WaitForCancellationAsync(token);

        static async Task<int> WaitForCancellationAsync(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            return -1;
        }

        var a = memo.GetAsync("show", Fetch, _ => true, first.Token);
        var b = memo.GetAsync("show", Fetch, _ => true, second.Token);
        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.NotNull(transport);
        Assert.False(transport.IsCompleted);
        await second.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(transport.IsCanceled);
        Assert.Equal(42, await memo.GetAsync("show", () => Task.FromResult(42), _ => true, default));
    }

    [Fact]
    public async Task LateWaiterSharesOnlyTheLimiterDelayEvenForANestedRead()
    {
        var outer = new SharedWalkMemo<int>(TimeSpan.Zero);
        var inner = new SharedWalkMemo<int>(TimeSpan.Zero);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<int> Read()
        {
            using (StageTimeoutClock.PauseAmbient())
            {
                await gate.Task;
            }

            released.SetResult();
            return await result.Task;
        }
        var lead = outer.GetAsync("show", () => inner.GetAsync("read", Read, _ => true, default), _ => true, default);
        using var clock = StageTimeoutClock.Start(default, TimeSpan.FromMilliseconds(250));
        var follower = outer.GetAsync("show", () => Task.FromResult(-1), _ => true, clock.Token);
        await Task.Delay(500, CancellationToken.None);
        Assert.False(follower.IsCompleted);
        gate.SetResult();
        await released.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follower.WaitAsync(TimeSpan.FromSeconds(3)));
        result.SetResult(42);
        Assert.Equal(42, await lead);
    }

    [Fact]
    public async Task FailedLookup_IsNotRemembered()
    {
        var memo = new SharedWalkMemo<int[]>(TimeSpan.FromMinutes(5));
        var runs = 0;
        Task<int[]> Walk() { runs++; return runs == 1 ? Task.FromException<int[]>(new InvalidOperationException("boom")) : Task.FromResult(new[] { 7 }); }

        await Assert.ThrowsAsync<InvalidOperationException>(() => memo.GetAsync("show", Walk, a => a.Length > 0, CancellationToken.None));
        var second = await memo.GetAsync("show", Walk, a => a.Length > 0, CancellationToken.None);

        Assert.Equal(new[] { 7 }, second);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task ACallerThatCancels_StopsWaiting_WhileTheLookupFinishesForOthers()
    {
        var memo = new SharedWalkMemo<int[]>(TimeSpan.FromMinutes(5));
        var release = new TaskCompletionSource<int[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();

        var cancelled = memo.GetAsync("show", () => release.Task, a => a.Length > 0, cts.Token);
        var other = memo.GetAsync("show", () => release.Task, a => a.Length > 0, CancellationToken.None);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        release.SetResult([3]);
        Assert.Equal(new[] { 3 }, await other);
    }
}
