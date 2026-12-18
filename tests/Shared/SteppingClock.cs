namespace MediaEngine.TestSupport;

/// <summary>
/// A clock in UTC whose timers only fire when the test fires them; firing a timer moves the clock to its due time.
/// </summary>
internal sealed class SteppingClock(DateTimeOffset start) : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<SteppingTimer> _pending = [];
    private DateTimeOffset _now = start;
    private long _timestamp;

    private int _timersCreated;
    public int TimersCreated => Volatile.Read(ref _timersCreated);

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
        {
            return _now;
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

    public void Advance(TimeSpan elapsed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);
        lock (_sync)
        {
            _now += elapsed;
            Interlocked.Add(ref _timestamp, elapsed.Ticks);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_sync)
        {
            var timer = new SteppingTimer(this, callback, state, dueTime, _now + dueTime);
            _pending.Add(timer);
            _timersCreated++;
            return timer;
        }
    }

    /// <summary>The next armed timer, or null once <paramref name="wait"/> has finished without arming one.</summary>
    public async Task<SteppingTimer?> NextTimerAsync(Task wait)
        => (await PendingTimersAsync(wait, 1)).FirstOrDefault();

    /// <summary>Wait for asynchronous rescheduling before inspecting the timers still armed.</summary>
    public async Task<SteppingTimer[]> PendingTimersAsync(Task wait, int minimumCreated)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            lock (_sync)
            {
                if (_timersCreated >= minimumCreated && _pending.Count > 0)
                {
                    return [.. _pending];
                }
            }

            if (wait.IsCompleted)
            {
                return [];
            }

            await Task.Delay(1);
        }

        throw new TimeoutException("The wait never armed a timer.");
    }

    public void Fire(SteppingTimer timer, TimeSpan wallClockShift = default)
    {
        lock (_sync)
        {
            _pending.Remove(timer);
            // A wall-clock correction must not change elapsed time.
            Interlocked.Add(ref _timestamp, Math.Max(0, (timer.FiresAt - _now).Ticks));
            _now = timer.FiresAt + wallClockShift;
        }

        timer.Invoke();
    }

    internal void Remove(SteppingTimer timer)
    {
        lock (_sync)
        {
            _pending.Remove(timer);
        }
    }
}

internal sealed class SteppingTimer(
    SteppingClock clock,
    TimerCallback callback,
    object? state,
    TimeSpan dueTime,
    DateTimeOffset firesAt) : ITimer
{
    public TimeSpan DueTime { get; } = dueTime;

    public DateTimeOffset FiresAt { get; } = firesAt;

    public void Invoke() => callback(state);

    public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

    public void Dispose() => clock.Remove(this);

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
