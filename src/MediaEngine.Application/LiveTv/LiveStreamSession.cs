using MediaEngine.Contracts.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>One running live stream, held in memory only: a stream does not survive an Engine restart, and its pieces are removed at start-up.</summary>
internal sealed class LiveStreamSession
{
    private readonly object _gate = new();
    private string _state = LiveTvStreamStates.Starting;
    private string? _endedReason;
    private DateTimeOffset _lastTouched;

    public LiveStreamSession(Guid id, Guid channelId, string channelName, Guid sourceId, LiveTvCaller owner, DateTimeOffset tunedInAt, string directory)
    {
        Id = id;
        ChannelId = channelId;
        ChannelName = channelName;
        SourceId = sourceId;
        Owner = owner;
        TunedInAt = tunedInAt;
        Directory = directory;
        _lastTouched = tunedInAt;
    }

    public Guid Id { get; }

    public Guid ChannelId { get; }

    public string ChannelName { get; }

    public Guid SourceId { get; }

    public LiveTvCaller Owner { get; }

    public DateTimeOffset TunedInAt { get; }

    public string Directory { get; }

    public LiveStreamPlan? Plan { get; set; }

    public CancellationTokenSource Stop { get; } = new();

    public Task? Run { get; set; }

    public string State
    {
        get { lock (_gate) { return _state; } }
    }

    public string? EndedReason
    {
        get { lock (_gate) { return _endedReason; } }
    }

    public DateTimeOffset LastTouched
    {
        get { lock (_gate) { return _lastTouched; } }
    }

    public void Touch(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (now > _lastTouched)
            {
                _lastTouched = now;
            }
        }
    }

    public void MarkLive()
    {
        lock (_gate)
        {
            if (_state == LiveTvStreamStates.Starting)
            {
                _state = LiveTvStreamStates.Live;
            }
        }
    }

    /// <summary>Ends the stream once; the first reason wins. True when this call ended it.</summary>
    public bool End(string state, string reason)
    {
        lock (_gate)
        {
            if (_state is LiveTvStreamStates.Ended or LiveTvStreamStates.Failed)
            {
                return false;
            }

            _state = state;
            _endedReason = reason;
            return true;
        }
    }

    public bool IsOver => State is LiveTvStreamStates.Ended or LiveTvStreamStates.Failed;
}
