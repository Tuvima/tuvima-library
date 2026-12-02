using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.Integration;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>The player's own stage: starting a channel, playing, or why it could not.</summary>
public enum LiveTvPlayerStage
{
    Idle,
    Starting,
    Playing,
    Busy,
    Failed,
    Ended,
}

/// <summary>
/// One person watching one channel live (spec live-tv-and-dvr WP3, section 4): starts the stream through the Engine's playback ladder, keeps
/// it alive while the viewer is paused, asks again for the playlist address before it expires, and ends it so the tuner is freed. A start
/// that finds no free tuner keeps the Engine's sentence and what is using the tuners, so the person can stop one and try again.
/// </summary>
public sealed class LiveTvPlayerState(IEngineApiClient api, TimeProvider clock) : IAsyncDisposable
{
    private Guid? _channelId;

    public LiveTvPlayerStage Stage { get; private set; } = LiveTvPlayerStage.Idle;

    public LiveTvStreamDto? Stream { get; private set; }

    /// <summary>The address the player loads, on the Dashboard's own origin; null until the first pieces exist.</summary>
    public string? PlayerUrl => Stream is { State: LiveTvStreamStates.Live or LiveTvStreamStates.Starting } stream ? LiveTvStreamUrl.ForPlayer(stream.HlsUrl) : null;

    /// <summary>A plain sentence for a stream that did not start, ended, or was refused.</summary>
    public string? Message { get; private set; }

    /// <summary>When every stream of the source is in use: the sentence and what is using them.</summary>
    public LiveTvBusyResponse? Busy { get; private set; }

    public bool CanRecord => Stream?.CanRecord == true;

    public bool IsRecording => Stream?.IsRecording == true;

    public event Action? Changed;

    /// <summary>Starts the channel. Any stream this state already holds is ended first.</summary>
    public async Task StartAsync(Guid channelId, CancellationToken ct = default)
    {
        await StopAsync();
        _channelId = channelId;
        Stage = LiveTvPlayerStage.Starting;
        Message = null;
        Busy = null;
        Changed?.Invoke();

        var outcome = await api.StartLiveTvStreamAsync(channelId, ct);
        if (outcome.IsOk && outcome.Value is { } stream)
        {
            Apply(stream);
        }
        else if (outcome.Busy is { } busy)
        {
            Busy = busy;
            Message = busy.Message;
            Stage = LiveTvPlayerStage.Busy;
        }
        else
        {
            Message = outcome.Message;
            Stage = LiveTvPlayerStage.Failed;
        }

        Changed?.Invoke();
    }

    /// <summary>Tells the Engine the player is still there (also while paused) and reads the stream again.</summary>
    public async Task KeepAliveAsync(CancellationToken ct = default)
    {
        if (Stream is not { } stream || Stage != LiveTvPlayerStage.Playing)
        {
            return;
        }

        await api.KeepLiveTvStreamAliveAsync(stream.Id, ct);
        await RefreshAsync(ct);
    }

    /// <summary>Reads the stream's state: how far back it goes, what is on now and a fresh playlist address when the old one is close to expiring.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (Stream is not { } stream)
        {
            return;
        }

        var outcome = await api.GetLiveTvStreamAsync(stream.Id, ct);
        if (outcome.IsOk && outcome.Value is { } fresh)
        {
            Apply(fresh);
        }
        else if (!outcome.Unreachable)
        {
            Message = outcome.Message;
            Stage = LiveTvPlayerStage.Ended;
        }

        Changed?.Invoke();
    }

    /// <summary>True when the playlist address stops working within a minute, so the player should ask again.</summary>
    public bool NeedsFreshAddress => Stream?.ExpiresAt is { } expires && expires - clock.GetUtcNow() < TimeSpan.FromMinutes(1);

    /// <summary>Ends the stream and frees its tuner. Safe to call when nothing is running.</summary>
    public async Task StopAsync()
    {
        var stream = Stream;
        Stream = null;
        if (stream is not null)
        {
            await api.StopLiveTvStreamAsync(stream.Id);
        }

        if (Stage is LiveTvPlayerStage.Playing or LiveTvPlayerStage.Starting)
        {
            Stage = LiveTvPlayerStage.Idle;
        }
    }

    /// <summary>"Record this": records the channel now through the Engine.</summary>
    public Task<LiveTvOutcome<LiveTvRecordingDto>> RecordNowAsync(int endLateMinutes, CancellationToken ct = default) =>
        _channelId is { } channel
            ? api.RecordLiveTvNowAsync(new RecordLiveTvNowRequest { ChannelId = channel, EndLateMinutes = endLateMinutes }, ct)
            : Task.FromResult(LiveTvOutcome<LiveTvRecordingDto>.Refused(400, null, "Choose a channel first."));

    private void Apply(LiveTvStreamDto stream)
    {
        Stream = stream;
        switch (stream.State)
        {
            case LiveTvStreamStates.Live:
            case LiveTvStreamStates.Starting:
                Stage = LiveTvPlayerStage.Playing;
                Message = null;
                break;
            case LiveTvStreamStates.Failed:
                Stage = LiveTvPlayerStage.Failed;
                Message = stream.EndedReason ?? "This channel did not start.";
                break;
            default:
                Stage = LiveTvPlayerStage.Ended;
                Message = stream.EndedReason ?? "This stream has ended.";
                break;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
