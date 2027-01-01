using System.Diagnostics;

namespace MediaEngine.Application.Diagnostics;

/// <summary>
/// Tracks user-facing Engine requests so opportunistic background work can yield
/// resources while the Dashboard, playback, or another API client is active.
/// </summary>
public sealed class InteractiveRequestTracker
{
    private long _lastActivityTimestamp = Stopwatch.GetTimestamp();
    private long _lastForegroundCompletion = Stopwatch.GetTimestamp();
    private int _activeRequests;

    public event Action? RequestStarted;

    public int ActiveRequests => Volatile.Read(ref _activeRequests);

    public TimeSpan TimeSinceLastActivity =>
        Stopwatch.GetElapsedTime(Volatile.Read(ref _lastActivityTimestamp));

    public bool HasPressure(TimeSpan quietPeriod) =>
        ActiveRequests > 0 || TimeSinceLastActivity < quietPeriod;

    // A dashboard left open polls even when nobody is interacting with it.
    // Still yield to every in-flight request, including slow polls.
    public bool HasForegroundPressure(TimeSpan quietPeriod) =>
        ActiveRequests > 0 || Stopwatch.GetElapsedTime(Volatile.Read(ref _lastForegroundCompletion)) < quietPeriod;

    public IDisposable Begin(bool statusPoll = false)
    {
        Volatile.Write(ref _lastActivityTimestamp, Stopwatch.GetTimestamp());
        Interlocked.Increment(ref _activeRequests);
        PerformanceMetrics.ActiveInteractiveRequests.Add(1);
        RequestStarted?.Invoke();
        return new RequestLease(this, Stopwatch.GetTimestamp(), statusPoll);
    }

    private void Complete(long startedAt, bool statusPoll)
    {
        var now = Stopwatch.GetTimestamp();
        Volatile.Write(ref _lastActivityTimestamp, now);
        if (!statusPoll)
        {
            Volatile.Write(ref _lastForegroundCompletion, now);
        }
        Interlocked.Decrement(ref _activeRequests);
        PerformanceMetrics.ActiveInteractiveRequests.Add(-1);
        PerformanceMetrics.InteractiveRequestDurationMs.Record(
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
    }

    private sealed class RequestLease(InteractiveRequestTracker owner, long startedAt, bool statusPoll) : IDisposable
    {
        private InteractiveRequestTracker? _owner = owner;

        public void Dispose() =>
            Interlocked.Exchange(ref _owner, null)?.Complete(startedAt, statusPoll);
    }
}
