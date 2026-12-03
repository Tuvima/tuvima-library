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
        var signals = new WorkSignal();
        var worker = new Probe(signals) { Safety = TimeSpan.FromSeconds(60) };
        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 1, Prompt));
        await Task.Delay(400);
        Assert.Equal(1, worker.Polls);

        signals.Raise(Probe.Kind);

        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 2, Prompt));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AnIdleWorker_DoesNotLookAgain_WhenATaskOfAnotherKindIsAnnounced()
    {
        var signals = new WorkSignal();
        var worker = new Probe(signals) { Safety = TimeSpan.FromSeconds(60) };
        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 1, Prompt));

        signals.Raise("a-kind-nobody-takes");
        await Task.Delay(500);

        Assert.Equal(1, worker.Polls);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AnIdleWorker_GivenNoSignal_StillLooksAgainOnTheSafetyTimer()
    {
        var worker = new Probe(new WorkSignal()) { Safety = TimeSpan.FromMilliseconds(200) };

        await worker.StartAsync(CancellationToken.None);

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
        await inPass.WaitAsync(Prompt);

        signals.Raise(Probe.Kind);
        finishPass.Release();

        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 2, Prompt));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AWaitAPassAsksForOnPurpose_IsNotCutShortByASignal()
    {
        var signals = new WorkSignal();
        var worker = new Probe(signals) { Safety = TimeSpan.FromSeconds(60), FirstWait = TimeSpan.FromMilliseconds(1500) };
        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 1, Prompt));

        signals.Raise(Probe.Kind);
        await Task.Delay(500);
        Assert.Equal(1, worker.Polls);

        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 2, Prompt));
        Assert.InRange(worker.PollTimes[1] - worker.PollTimes[0], TimeSpan.FromMilliseconds(1300), TimeSpan.FromSeconds(4));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AFailedPass_IsRetriedAfterTheFailureWait_NotOnASignalOrTheSafetyTimer()
    {
        var signals = new WorkSignal();
        var worker = new Probe(signals)
        {
            Safety = TimeSpan.FromSeconds(60),
            FailFirstPass = true,
            FailureWaitTime = TimeSpan.FromMilliseconds(600),
        };

        await worker.StartAsync(CancellationToken.None);
        Assert.True(await WorkerPin.UntilAsync(() => worker.Polls >= 2, Prompt));

        Assert.InRange(worker.PollTimes[1] - worker.PollTimes[0], TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3));
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void TheDefaultSafetyTimer_IsThirtySeconds_NotTheOneToTenSecondTimersTheWorkersHad()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), MediaOperationWorker.DefaultSafetyNet);
    }

    private sealed class Probe(WorkSignal signals) : MediaOperationWorker(null!, signals, NullLogger.Instance)
    {
        public const string Kind = "probe.kind";

        private readonly List<DateTimeOffset> _pollTimes = [];
        private int _polls;

        public TimeSpan Safety { get; init; } = TimeSpan.FromSeconds(30);
        public TimeSpan? FirstWait { get; init; }
        public bool FailFirstPass { get; init; }
        public TimeSpan FailureWaitTime { get; init; } = TimeSpan.FromMilliseconds(100);
        public Func<Task>? DuringFirstPass { get; init; }

        public int Polls => Volatile.Read(ref _polls);

        public IReadOnlyList<DateTimeOffset> PollTimes
        {
            get
            {
                lock (_pollTimes)
                {
                    return [.. _pollTimes];
                }
            }
        }

        protected override TimeSpan FailureWait => FailureWaitTime;

        protected override IReadOnlyList<string> OperationTypes { get; } = [Kind];

        protected override TimeSpan SafetyNet => Safety;

        protected override async Task<TimeSpan> PollAsync(CancellationToken ct)
        {
            int number;
            lock (_pollTimes)
            {
                _pollTimes.Add(DateTimeOffset.UtcNow);
                number = _pollTimes.Count;
            }

            if (number == 1 && DuringFirstPass is { } during)
            {
                await during();
            }

            Interlocked.Increment(ref _polls);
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
