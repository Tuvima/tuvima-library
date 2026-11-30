using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Storage;

/// <summary>
/// Writes one summary of the write queue to the Engine log each time it is asked, but only when writes happened
/// since the last summary (health pass D18, WP21a). One header line, then one line per caller with the longest
/// total hold first:
/// <code>
/// Write queue, last 5 min: 3 writes from 2 callers; longest wait 1500 ms; waits over 1 s: 1; longest hold 400 ms
/// Beta.Bulk: 1 writes, wait avg 20 ms max 20 ms, hold avg 400 ms max 400 ms, total hold 400 ms
/// </code>
/// </summary>
public sealed class WriteQueueSummaryWriter
{
    private readonly WriteQueueMeasurements _measurements;
    private readonly ILogger _logger;
    private readonly TimeSpan _window;

    /// <param name="measurements">The measurements to summarise (the window restarts each time).</param>
    /// <param name="logger">Where the summary goes.</param>
    /// <param name="window">The interval the caller asks at; named in the header line.</param>
    public WriteQueueSummaryWriter(WriteQueueMeasurements measurements, ILogger logger, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(logger);
        _measurements = measurements;
        _logger = logger;
        _window = window;
    }

    /// <summary>Logs the summary of the window that just ended; logs nothing when no write happened.</summary>
    public void WriteIfAny() => Write(_window);

    /// <summary>
    /// Logs what was recorded since the last summary, for a window that did not run its full length
    /// (the Engine is stopping); the header says "since the last summary". Logs nothing when no write happened.
    /// </summary>
    public void WriteFinalIfAny() => Write(null);

    private void Write(TimeSpan? window)
    {
        var callers = _measurements.TakeSummary();
        if (callers.Count == 0)
        {
            return;
        }

        var text = Format(callers, window);
        _logger.LogInformation("{WriteQueueSummary}", text);
    }

    internal static string Format(IReadOnlyList<WriteQueueCallerSummary> callers, TimeSpan? window)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(inv, $"Write queue, {(window is { } w ? $"last {w.TotalMinutes:0.#} min" : "since the last summary")}: ")
            .Append(inv, $"{callers.Sum(c => c.Count)} writes from {callers.Count} callers; ")
            .Append(inv, $"longest wait {Ms(callers.Max(c => c.MaxWait))}; ")
            .Append(inv, $"waits over 1 s: {callers.Sum(c => c.WaitsOverOneSecond)}; ")
            .Append(inv, $"longest hold {Ms(callers.Max(c => c.MaxHold))}");

        foreach (var c in callers.OrderByDescending(c => c.TotalHold).ThenBy(c => c.Caller, StringComparer.Ordinal))
        {
            text.Append('\n')
                .Append(inv, $"{c.Caller}: {c.Count} writes, ")
                .Append(inv, $"wait avg {Ms(c.AverageWait)} max {Ms(c.MaxWait)}, ")
                .Append(inv, $"hold avg {Ms(c.AverageHold)} max {Ms(c.MaxHold)}, ")
                .Append(inv, $"total hold {Ms(c.TotalHold)}");
        }

        return text.ToString();
    }

    private static string Ms(TimeSpan value) => $"{Math.Round(value.TotalMilliseconds).ToString("0", CultureInfo.InvariantCulture)} ms";
}
