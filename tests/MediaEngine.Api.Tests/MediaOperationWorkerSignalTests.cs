using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Health pass WP21: a worker over the shared task list with nothing to do sleeps until a task of its kind is announced, with a slow
/// safety timer behind it, instead of looking on a short timer. A wait a pass asks for on purpose (back off while busy, wait for a missing
/// tool) and the wait after a failure stay plain timers.
/// </summary>
public sealed class MediaOperationWorkerSignalTests
{
    private static readonly TimeSpan Prompt = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task AnIdleWorker_LooksAgainAtOnce_WhenATaskOfItsKindIsAnnounced_EvenWithASixtySecondSafetyTimer()
    {
        var clock = new SteppingClock(DateTimeOffset.UnixEpoch);
        var signals = new WorkSignal(clock);
        var worker = new Probe(signals) { Safety = TimeSpan.FromSeconds(60) };
        await worker.StartAsync(CancellationToken.None);
        await clock.ExpectTimerAsync(worker, worker.Safety);
        Assert.Equal(1, worker.Polls);

        signals.Raise(Probe.Kind);

        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 2, Prompt));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AnIdleWorker_DoesNotLookAgain_WhenATaskOfAnotherKindIsAnnounced()
    {
        var clock = new SteppingClock(DateTimeOffset.UnixEpoch);
        var signals = new WorkSignal(clock);
        var worker = new Probe(signals) { Safety = TimeSpan.FromSeconds(60) };
        await worker.StartAsync(CancellationToken.None);
        await clock.ExpectTimerAsync(worker, worker.Safety);

        signals.Raise("a-kind-nobody-takes");
        // Wait until the watch has processed the unrelated signal and rearmed its timer.
        Assert.True(await WorkerPin.UntilAsync(() => clock.TimersCreated >= 2, Prompt));

        Assert.Equal(1, worker.Polls);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AnIdleWorker_GivenNoSignal_StillLooksAgainOnTheSafetyTimer()
    {
        var clock = new SteppingClock(DateTimeOffset.UnixEpoch);
        var worker = new Probe(new WorkSignal(clock)) { Safety = TimeSpan.FromMilliseconds(200) };

        await worker.StartAsync(CancellationToken.None);

        clock.Fire(await clock.ExpectTimerAsync(worker, worker.Safety));
        clock.Fire(await clock.ExpectTimerAsync(worker, worker.Safety));
        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 3, Prompt));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ATaskAnnouncedWhileAPassIsRunning_IsLookedAtAfterThePassWithoutWaiting()
    {
        var signals = new WorkSignal();
        using var inPass = new SemaphoreSlim(0);
        using var finishPass = new SemaphoreSlim(0);
        var worker = new Probe(signals)
        {
            Safety = TimeSpan.FromSeconds(60),
            DuringFirstPass = async () =>
            {
                inPass.Release();
                await finishPass.WaitAsync();
            },
        };
        await worker.StartAsync(CancellationToken.None);
        Assert.True(await inPass.WaitAsync(Prompt));

        signals.Raise(Probe.Kind);
        finishPass.Release();

        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 2, Prompt));
        await worker.StopAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(false, 1500)]
    [InlineData(true, 600)]
    public async Task ExplicitAndFailureWaits_AreNotCutShortByASignal(bool fail, int milliseconds)
    {
        var clock = new SteppingClock(DateTimeOffset.UnixEpoch);
        var signals = new WorkSignal(clock);
        var worker = new Probe(signals)
        {
            Safety = TimeSpan.FromSeconds(60),
            FirstWait = TimeSpan.FromMilliseconds(1500),
            FailFirstPass = fail,
            FailureWaitTime = TimeSpan.FromMilliseconds(600),
        };

        await worker.StartAsync(CancellationToken.None);
        try
        {
            var timer = await clock.ExpectTimerAsync(worker, TimeSpan.FromMilliseconds(milliseconds));
            signals.Raise(Probe.Kind);
            Assert.Equal(1, worker.Polls);
            clock.Fire(timer);
            await clock.ExpectTimerAsync(worker, worker.Safety);
            Assert.Equal(2, worker.Polls);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public void TheDefaultSafetyTimer_IsThirtySeconds_NotTheOneToTenSecondTimersTheWorkersHad()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), MediaOperationWorker.DefaultSafetyNet);
    }

    private sealed class Probe(WorkSignal signals) : MediaOperationWorker(null!, signals, NullLogger.Instance)
    {
        public const string Kind = "probe.kind";

        private int _polls;

        public TimeSpan Safety { get; init; } = TimeSpan.FromSeconds(30);
        public TimeSpan? FirstWait { get; init; }
        public bool FailFirstPass { get; init; }
        public TimeSpan FailureWaitTime { get; init; } = TimeSpan.FromMilliseconds(100);
        public Func<Task>? DuringFirstPass { get; init; }

        public int Polls => Volatile.Read(ref _polls);

        protected override TimeSpan FailureWait => FailureWaitTime;

        protected override IReadOnlyList<string> OperationTypes { get; } = [Kind];

        protected override TimeSpan SafetyNet => Safety;

        protected override async Task<TimeSpan> PollAsync(CancellationToken ct)
        {
            var number = Interlocked.Increment(ref _polls);
            if (number == 1 && DuringFirstPass is { } during)
            {
                await during();
            }

            if (number == 1 && FailFirstPass)
            {
                throw new InvalidOperationException("The first pass failed.");
            }

            return number == 1 && FirstWait is { } wait ? wait : UntilWork;
        }

        protected override void LogPollFailure(Exception exception)
        {
        }
    }
}
