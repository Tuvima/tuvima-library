namespace MediaEngine.Providers.Services;

/// <summary>
/// Share a lookup while anyone needs it. A caller can stop waiting independently.
/// Cancel the transport when the last waiter leaves. Cache only complete, usable answers.
/// </summary>
internal sealed class SharedWalkMemo<T>
{
    private sealed class Pending
    {
        internal readonly CancellationTokenSource Stop = new();
        internal Lazy<Task<T>> Lookup = null!;
        internal Task? Stopping;
        internal int Waiters;
        internal readonly StageTimeoutClock.SharedWait Pacing = new();
    }

    private readonly LookupMemo<T> _answers;
    private readonly Dictionary<string, Pending> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _keepAnswers;

    public SharedWalkMemo(TimeSpan lifetime, TimeProvider? clock = null)
    {
        _keepAnswers = lifetime > TimeSpan.Zero;
        _answers = new(lifetime, clock);
    }

    public Task<T> GetAsync(string key, Func<Task<T>> walk, Func<T, bool> isUsable, CancellationToken ct) =>
        GetAsync(key, _ => walk(), isUsable, ct);

    public async Task<T> GetAsync(string key, Func<CancellationToken, Task<T>> walk, Func<T, bool> isUsable, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Pending shared;
        lock (_active)
        {
            if (_keepAnswers && _answers.TryGet(key, out var known))
            {
                return known;
            }

            if (!_active.TryGetValue(key, out shared!))
            {
                // Publish first so even synchronously completed lookups have an entry to remove.
                shared = new Pending();
                shared.Lookup = new(() => RunAsync(key, shared, walk, isUsable));
                _active.Add(key, shared);
            }
            shared.Waiters++;
        }

        try
        {
            using var waiting = shared.Pacing.Attach();
            return await shared.Lookup.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_active)
            {
                if (--shared.Waiters == 0 && _active.GetValueOrDefault(key) == shared)
                {
                    _active.Remove(key);
                    shared.Stopping = shared.Stop.CancelAsync();
                }
            }
        }
    }

    private async Task<T> RunAsync(string key, Pending shared, Func<CancellationToken, Task<T>> walk, Func<T, bool> isUsable)
    {
        try
        {
            // This assignment is local to RunAsync's execution context, including nested reads.
            StageTimeoutClock.SharedWait.Current.Value = shared.Pacing;
            var answer = await walk(shared.Stop.Token).ConfigureAwait(false);
            if (_keepAnswers && isUsable(answer))
            {
                // An abandoned provider may ignore cancellation and finish after a newer request.
                lock (_active)
                {
                    if (shared.Stopping is null)
                    {
                        _answers.Set(key, answer);
                    }
                }
            }
            return answer;
        }
        finally
        {
            lock (_active)
            {
                if (_active.GetValueOrDefault(key) == shared)
                {
                    _active.Remove(key);
                }
            }
            using (shared.Stop)
            {
                if (shared.Stopping is { } stopping)
                {
                    await stopping.ConfigureAwait(false);
                }
            }
        }
    }
}
