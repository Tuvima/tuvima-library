namespace MediaEngine.Api.Tests;

/// <summary>
/// A clock in UTC whose timers only fire when the test fires them; firing a timer moves the clock to its due time.
/// </summary>
internal sealed class SteppingClock(DateTimeOffset start) : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<SteppingTimer> _pending = [];
    private DateTimeOffset _now = start;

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
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            lock (_sync)
            {
                if (_pending.Count > 0)
                {
                    return _pending[0];
                }
            }

            if (wait.IsCompleted)
            {
                return null;
            }

            await Task.Delay(1);
        }

        throw new TimeoutException("The wait never armed a timer.");
    }

    public async Task<SteppingTimer> ExpectTimerAsync(Microsoft.Extensions.Hosting.BackgroundService worker, TimeSpan expected)
    {
        var timer = Assert.IsType<SteppingTimer>(await NextTimerAsync(worker.ExecuteTask!));
        Assert.Equal(expected, timer.DueTime);
        return timer;
    }

    public void Fire(SteppingTimer timer, TimeSpan wallClockShift = default)
    {
        lock (_sync)
        {
            _pending.Remove(timer);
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
