namespace MediaEngine.Storage;

/// <summary>
/// The names of the kinds of work a background worker waits for. A task type from <c>media_operations</c> is its own name
/// (for example <c>text_track.lyrics</c>); the two lists below are named here so the writer and the worker agree.
/// </summary>
public static class WorkSignalKeys
{
    /// <summary>A new row on the application event list (the outbox the live-event forwarder reads).</summary>
    public const string ApplicationEvents = "application-events";

    /// <summary>A file move was asked for, which the file write scheduler does at once (a queued write or filing waits for the scheduled run).</summary>
    public const string FileWrites = "file-writes";

    public const string ReadingSync = "reading-sync";
}

/// <summary>
/// Wakes a background worker when work arrives, so it does not have to look on a short timer whether or not there is any. Whoever adds
/// work calls <see cref="Raise"/> after the work is saved; the worker takes a <see cref="Watch"/> before it looks, and when the look
/// finds nothing it waits on the watch, which ends at once if anything was raised since the watch was taken (so work that arrives
/// between the look and the wait is never missed), or when the worker's slow safety timer runs out, or when a retry that was
/// scheduled has come due (<see cref="WakeAt"/>). The signal lives in memory only: after a restart the first look finds whatever the
/// data store holds, so nothing depends on a signal surviving.
/// </summary>
public sealed class WorkSignal(TimeProvider? clock = null)
{
    private static readonly TimeSpan HintMemory = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _versions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedSet<DateTimeOffset>> _due = new(StringComparer.Ordinal);
    private long _everything;
    private TaskCompletionSource _changed = NewSource();

    /// <summary>Wait on the same clock as the idle timer, ignoring new work during an explicit backoff.</summary>
    public Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, _clock, ct);

    /// <summary>Work of this kind has arrived.</summary>
    public void Raise(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_gate)
        {
            _versions[key] = _versions.GetValueOrDefault(key) + 1;
            Announce();
        }
    }

    /// <summary>Work that every kind of waiter may care about has arrived (for example a paused task was resumed).</summary>
    public void RaiseAll()
    {
        lock (_gate)
        {
            _everything++;
            Announce();
        }
    }

    /// <summary>
    /// Something of this kind that was set aside until a time (a retry) comes due then: a waiter for that kind wakes at that time
    /// instead of at the end of its safety timer, so a retry is tried when it was scheduled and not up to a safety timer later. Waiters
    /// for other kinds are not woken. The time is rounded up to the second.
    /// </summary>
    public void WakeAt(string key, DateTimeOffset due)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var seconds = (due.UtcTicks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond;
        var rounded = new DateTimeOffset(seconds * TimeSpan.TicksPerSecond, TimeSpan.Zero);
        lock (_gate)
        {
            var forget = _clock.GetUtcNow() - HintMemory;
            foreach (var hints in _due.Values)
            {
                hints.RemoveWhere(value => value < forget);
            }

            if (!_due.TryGetValue(key, out var forKey))
            {
                _due[key] = forKey = [];
            }

            forKey.Add(rounded);
            Announce();
        }
    }

    /// <summary>
    /// Starts watching for work of these kinds. Take it before looking for work, then wait on it when the look found none.
    /// </summary>
    public WorkWatch Watch(IReadOnlyList<string> keys)
    {
        lock (_gate)
        {
            return new WorkWatch(this, keys, VersionOf(keys), _clock.GetUtcNow());
        }
    }

    internal async Task WaitAsync(WorkWatch watch, TimeSpan safetyNet, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var deadline = _clock.GetUtcNow() + safetyNet;
        while (true)
        {
            Task changed;
            TimeSpan delay;
            lock (_gate)
            {
                if (VersionOf(watch.Keys) != watch.Version)
                {
                    return;
                }

                var now = _clock.GetUtcNow();
                var until = deadline;
                if (NextHintAfter(watch.Keys, watch.StartedAt) is { } next)
                {
                    if (next <= now)
                    {
                        // A retry came due while the worker was looking: it must look again now.
                        return;
                    }

                    if (next < until)
                    {
                        until = next;
                    }
                }

                delay = until - now;
                if (delay <= TimeSpan.Zero)
                {
                    return;
                }

                changed = _changed.Task;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var timer = Task.Delay(delay, _clock, stop.Token);
            var first = await Task.WhenAny(changed, timer).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (first == timer)
            {
                return;
            }
        }
    }

    /// <summary>The earliest retry time of the watched kinds that falls after the watch began.</summary>
    private DateTimeOffset? NextHintAfter(IReadOnlyList<string> keys, DateTimeOffset after)
    {
        DateTimeOffset? earliest = null;
        foreach (var key in keys)
        {
            if (!_due.TryGetValue(key, out var hints))
            {
                continue;
            }

            var later = hints.GetViewBetween(after, DateTimeOffset.MaxValue);
            if (later.Count > 0 && (earliest is null || later.Min < earliest))
            {
                earliest = later.Min;
            }
        }

        return earliest;
    }

    private long VersionOf(IReadOnlyList<string> keys)
    {
        var version = _everything;
        foreach (var key in keys)
        {
            version += _versions.GetValueOrDefault(key);
        }

        return version;
    }

    private void Announce()
    {
        var old = _changed;
        _changed = NewSource();
        old.TrySetResult();
    }

    private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// What a worker holds while it looks for work: see <see cref="WorkSignal.Watch"/>.
/// </summary>
public readonly struct WorkWatch
{
    private readonly WorkSignal _signal;

    internal WorkWatch(WorkSignal signal, IReadOnlyList<string> keys, long version, DateTimeOffset startedAt)
    {
        _signal = signal;
        Keys = keys;
        Version = version;
        StartedAt = startedAt;
    }

    internal IReadOnlyList<string> Keys { get; }

    internal long Version { get; }

    internal DateTimeOffset StartedAt { get; }

    /// <summary>
    /// Waits until work of the watched kinds is raised after the watch was taken, or a scheduled retry comes due, or
    /// <paramref name="safetyNet"/> has passed, whichever is first. Throws <see cref="OperationCanceledException"/> when
    /// <paramref name="ct"/> is cancelled.
    /// </summary>
    public Task WaitAsync(TimeSpan safetyNet, CancellationToken ct) => _signal.WaitAsync(this, safetyNet, ct);
}
