using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace MediaEngine.Storage;

/// <summary>
/// Measures the data store's write queue (health pass D18, WP21a): for each write, how long it waited for its
/// turn, how long it held the turn and which caller it was. Measurement only: it never reorders, delays or
/// refuses a write.
/// </summary>
/// <remarks>
/// The two timings are published through the <see cref="MeterName"/> meter and also kept per caller so
/// <see cref="WriteQueueSummaryWriter"/> can log a steady summary. The data store module cannot use the shell's
/// <c>PerformanceMetrics</c>, so it owns its meter.
/// </remarks>
public sealed class WriteQueueMeasurements
{
    /// <summary>The meter the two write timings are published on.</summary>
    public const string MeterName = "Tuvima.Library.Storage";

    private static readonly TimeSpan SlowWait = TimeSpan.FromSeconds(1);
    private static readonly Meter Meter = new(MeterName, "1.0.0");
    private static readonly Histogram<double> WaitHistogram =
        Meter.CreateHistogram<double>("tuvima.database.write.wait", "ms", "How long a write waited for its turn in the write queue.");
    private static readonly Histogram<double> HoldHistogram =
        Meter.CreateHistogram<double>("tuvima.database.write.hold", "ms", "How long a write held the write queue.");

    private readonly ConcurrentDictionary<string, CallerTotals> _callers = new(StringComparer.Ordinal);

    /// <summary>The instance the Engine's data store connection records to.</summary>
    public static WriteQueueMeasurements Shared { get; } = new();

    /// <summary>Records one finished write for <paramref name="caller"/>.</summary>
    public void Record(string caller, TimeSpan wait, TimeSpan hold)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var tag = new KeyValuePair<string, object?>("caller", caller);
        WaitHistogram.Record(wait.TotalMilliseconds, tag);
        HoldHistogram.Record(hold.TotalMilliseconds, tag);

        _callers.GetOrAdd(caller, static _ => new CallerTotals()).Add(wait, hold, wait > SlowWait);
    }

    /// <summary>Returns what was recorded since the last call, per caller, and starts a new window.</summary>
    public IReadOnlyList<WriteQueueCallerSummary> TakeSummary()
    {
        var result = new List<WriteQueueCallerSummary>();
        foreach (var (caller, totals) in _callers)
        {
            var summary = totals.TakeAndReset(caller);
            if (summary is not null)
            {
                result.Add(summary);
            }
        }

        return result;
    }

    internal static long Now() => Stopwatch.GetTimestamp();

    internal static TimeSpan Between(long start, long end) => Stopwatch.GetElapsedTime(start, end);

    internal static TimeSpan Since(long timestamp) => Stopwatch.GetElapsedTime(timestamp);

    private sealed class CallerTotals
    {
        private readonly object _gate = new();
        private int _count;
        private int _slowWaits;
        private TimeSpan _waitTotal;
        private TimeSpan _waitMax;
        private TimeSpan _holdTotal;
        private TimeSpan _holdMax;

        public void Add(TimeSpan wait, TimeSpan hold, bool slowWait)
        {
            lock (_gate)
            {
                _count++;
                _waitTotal += wait;
                _holdTotal += hold;
                _waitMax = TimeSpan.FromTicks(Math.Max(_waitMax.Ticks, wait.Ticks));
                _holdMax = TimeSpan.FromTicks(Math.Max(_holdMax.Ticks, hold.Ticks));
                _slowWaits += slowWait ? 1 : 0;
            }
        }

        public WriteQueueCallerSummary? TakeAndReset(string caller)
        {
            lock (_gate)
            {
                if (_count == 0)
                {
                    return null;
                }

                var summary = new WriteQueueCallerSummary(
                    caller,
                    _count,
                    _waitTotal / _count,
                    _waitMax,
                    _holdTotal / _count,
                    _holdMax,
                    _holdTotal,
                    _slowWaits);
                _count = 0;
                _slowWaits = 0;
                _waitTotal = _waitMax = _holdTotal = _holdMax = TimeSpan.Zero;
                return summary;
            }
        }
    }
}

/// <summary>One caller's writes over a summary window. "Typical" times are averages.</summary>
public sealed record WriteQueueCallerSummary(
    string Caller,
    int Count,
    TimeSpan AverageWait,
    TimeSpan MaxWait,
    TimeSpan AverageHold,
    TimeSpan MaxHold,
    TimeSpan TotalHold,
    int WaitsOverOneSecond);
