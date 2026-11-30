using System.Diagnostics.Metrics;
using MediaEngine.Storage.Schema;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// Covers the write queue measurements (health pass D18, WP21a): each write records how long it waited,
/// how long it held the queue and which caller it was, without changing the order writes run in.
/// </summary>
public sealed class WriteQueueMeasurementTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"tuvima_wq_{Guid.NewGuid():N}.db");
    private readonly WriteQueueMeasurements _measurements = new();
    private readonly DatabaseConnection _db;

    public WriteQueueMeasurementTests()
    {
        DapperConfiguration.Configure();
        _db = new DatabaseConnection(
            _dbPath,
            new DataStoreStartupOptions(),
            new SqliteConnectionFactory(_dbPath),
            new ReferenceDataTopUp(),
            new DatabaseIntegrityChecker(),
            new SqliteMaintenanceService())
        {
            WriteQueue = _measurements,
        };
        _db.InitializeSchema();
        _db.RunStartupChecks();
    }

    public void Dispose()
    {
        try { _db.Dispose(); } catch (Exception) { /* best-effort test cleanup */ }
        foreach (var path in new[] { _dbPath, $"{_dbPath}-wal", $"{_dbPath}-shm" })
        {
            try { File.Delete(path); } catch (IOException) { /* best-effort test cleanup */ }
        }
    }

    [Fact]
    public async Task AWriteQueuedBehindAnother_RecordsAWaitAsLongAsTheFirstOnesHold_UnderEachCallersName()
    {
        using var firstHasTheQueue = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        var first = Task.Run(() => FirstQueuedWriter(firstHasTheQueue, releaseFirst));
        Assert.True(firstHasTheQueue.Wait(TimeSpan.FromSeconds(10)));

        // Called on this thread, so the second writer is parked in the queue before the first one's delay starts.
        var second = SecondQueuedWriterAsync();
        await Task.Delay(300);
        releaseFirst.Set();
        await Task.WhenAll(first, second);

        var summary = _measurements.TakeSummary();
        var firstCaller = Assert.Single(summary, c => c.Caller == "WriteQueueMeasurementTests.FirstQueuedWriter");
        var secondCaller = Assert.Single(summary, c => c.Caller == "WriteQueueMeasurementTests.SecondQueuedWriterAsync");
        Assert.Equal(1, firstCaller.Count);
        Assert.Equal(1, secondCaller.Count);
        // The second writer started waiting a moment after the first took the queue, and timers and the
        // stopwatch can come up a few milliseconds short, so allow a margin on "at least as long as the hold".
        var margin = TimeSpan.FromMilliseconds(50);
        Assert.True(firstCaller.MaxHold >= TimeSpan.FromMilliseconds(250), $"first hold {firstCaller.MaxHold}");
        Assert.True(secondCaller.MaxWait >= firstCaller.MaxHold - margin, $"second wait {secondCaller.MaxWait}, first hold {firstCaller.MaxHold}");
        Assert.True(firstCaller.MaxWait < TimeSpan.FromMilliseconds(250), "the first write found the queue free");
    }

    [Fact]
    public async Task ASuccessfulAndAFailedWrite_BothRecordTheirHold()
    {
        await _db.ExecuteWriteAsync((_, _, _) => { });
        await Assert.ThrowsAsync<InvalidOperationException>(FailingWriter);

        var summary = _measurements.TakeSummary();
        Assert.Equal(2, summary.Sum(c => c.Count));
        Assert.All(summary, c => Assert.StartsWith("WriteQueueMeasurementTests.", c.Caller));
        var failed = Assert.Single(summary, c => c.Caller == "WriteQueueMeasurementTests.FailingWriter");
        Assert.Equal(1, failed.Count);
        Assert.True(failed.MaxHold > TimeSpan.Zero, "the failing write's hold was recorded");
    }

    [Fact]
    public async Task AWriteCancelledWhileQueued_RecordsNothing()
    {
        await _db.AcquireWriteLockAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _db.ExecuteWriteAsync((_, _, _) => { }, cts.Token));
        _db.ReleaseWriteLock();

        var summary = _measurements.TakeSummary();
        Assert.Equal(1, Assert.Single(summary).Count);
    }

    [Fact]
    public async Task EachWrite_PublishesItsWaitAndHoldThroughTheStorageMeter()
    {
        var seen = new List<(string Instrument, string? Caller)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == WriteQueueMeasurements.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            string? caller = null;
            foreach (var tag in tags)
            {
                if (tag.Key == "caller")
                {
                    caller = tag.Value as string;
                }
            }

            lock (seen) { seen.Add((instrument.Name, caller)); }
        });
        listener.Start();

        await _db.ExecuteWriteAsync((_, _, _) => { });

        lock (seen)
        {
            Assert.Contains(("tuvima.database.write.wait", "WriteQueueMeasurementTests.EachWrite_PublishesItsWaitAndHoldThroughTheStorageMeter"), seen);
            Assert.Contains(("tuvima.database.write.hold", "WriteQueueMeasurementTests.EachWrite_PublishesItsWaitAndHoldThroughTheStorageMeter"), seen);
        }
    }

    [Fact]
    public void TakingTheSummary_ResetsTheCounts_SoTheNextWindowStartsEmpty()
    {
        _measurements.Record("A.One", TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(7));

        Assert.Single(_measurements.TakeSummary());
        Assert.Empty(_measurements.TakeSummary());
    }

    [Fact]
    public void TheSummaryWriter_LogsNothingWhenNoWriteHappened()
    {
        var log = new SpyLogger();

        new WriteQueueSummaryWriter(_measurements, log, TimeSpan.FromMinutes(5)).WriteIfAny();

        Assert.Empty(log.Messages);
    }

    [Fact]
    public void TheSummaryWriter_LogsOneLinePerCaller_LongestTotalHoldFirst_WithCountsTypicalAndLongestTimes()
    {
        Func<double, TimeSpan> ms = TimeSpan.FromMilliseconds;
        _measurements.Record("Alpha.Save", ms(0), ms(10));
        _measurements.Record("Alpha.Save", ms(1500), ms(30));
        _measurements.Record("Beta.Bulk", ms(20), ms(400));
        var log = new SpyLogger();

        new WriteQueueSummaryWriter(_measurements, log, TimeSpan.FromMinutes(5)).WriteIfAny();

        var message = Assert.Single(log.Messages);
        Assert.Equal(LogLevel.Information, message.Level);
        var lines = message.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            [
                "Write queue, last 5 min: 3 writes from 2 callers; longest wait 1500 ms; waits over 1 s: 1; longest hold 400 ms",
                "Beta.Bulk: 1 writes, wait avg 20 ms max 20 ms, hold avg 400 ms max 400 ms, total hold 400 ms",
                "Alpha.Save: 2 writes, wait avg 750 ms max 1500 ms, hold avg 20 ms max 30 ms, total hold 40 ms",
            ],
            lines);

        // A second pass with no new writes stays quiet.
        new WriteQueueSummaryWriter(_measurements, log, TimeSpan.FromMinutes(5)).WriteIfAny();
        Assert.Single(log.Messages);
    }

    [Fact]
    public void TheFinalSummary_SaysItCoversTheTimeSinceTheLastSummary_NotAFullWindow()
    {
        _measurements.Record("Alpha.Save", TimeSpan.Zero, TimeSpan.FromMilliseconds(10));
        var log = new SpyLogger();

        new WriteQueueSummaryWriter(_measurements, log, TimeSpan.FromMinutes(5)).WriteFinalIfAny();

        var header = Assert.Single(log.Messages).Text.Split('\n')[0].TrimEnd('\r');
        Assert.StartsWith("Write queue, since the last summary: 1 writes from 1 callers;", header);
        Assert.DoesNotContain("last 5 min", header);
    }

    private void FirstQueuedWriter(ManualResetEventSlim hasTheQueue, ManualResetEventSlim release)
        => _db.ExecuteWriteAsync((_, _, _) =>
        {
            hasTheQueue.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
        }).GetAwaiter().GetResult();

    private Task SecondQueuedWriterAsync()
        => _db.ExecuteWriteAsync((_, _, _) => { });

    private Task FailingWriter()
        => _db.ExecuteWriteAsync((_, _, _) => throw new InvalidOperationException("boom"));

    private sealed class SpyLogger : ILogger
    {
        public List<(LogLevel Level, string Text)> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add((logLevel, formatter(state, exception)));
    }
}
