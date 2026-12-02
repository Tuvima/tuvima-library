using System.Text.Json.Serialization;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Contracts.LiveTv;

/// <summary>The states of a live stream.</summary>
public static class LiveTvStreamStates
{
    /// <summary>The tuner is being opened and the first pieces are being made.</summary>
    public const string Starting = "starting";

    /// <summary>Playing; the picture is as live as the viewer chooses to be.</summary>
    public const string Live = "live";

    /// <summary>Over. <see cref="LiveTvStreamDto.EndedReason"/> says why in a plain sentence.</summary>
    public const string Ended = "ended";

    /// <summary>The channel did not start. <see cref="LiveTvStreamDto.EndedReason"/> says why.</summary>
    public const string Failed = "failed";
}

/// <summary>Starts a channel as a live stream (spec live-tv-and-dvr WP3). The device reports itself as it does for any video.</summary>
public sealed class StartLiveStreamRequest
{
    [JsonPropertyName("channel_id")]
    public Guid ChannelId { get; set; }

    /// <summary>The player's own name for itself (for example <c>web</c> or <c>android</c>); a paired device's own id wins.</summary>
    [JsonPropertyName("client")]
    public string? Client { get; set; }

    /// <summary>Which browser report to use for a Dashboard player (the same value the video manifest takes).</summary>
    [JsonPropertyName("browser")]
    public string? Browser { get; set; }

    [JsonPropertyName("connection_path")]
    public string? ConnectionPath { get; set; }

    [JsonPropertyName("provider")]
    public string? Provider { get; set; }

    [JsonPropertyName("bandwidth_mbps")]
    public double? BandwidthMbps { get; set; }

    [JsonPropertyName("latency_ms")]
    public int? LatencyMs { get; set; }
}

/// <summary>One live stream: what it is, where to play it, the live badge, and how far back a viewer may go.</summary>
public sealed class LiveTvStreamDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("channel_id")]
    public Guid ChannelId { get; set; }

    [JsonPropertyName("channel_name")]
    public string ChannelName { get; set; } = "";

    /// <summary>One of <see cref="LiveTvStreamStates"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = LiveTvStreamStates.Starting;

    /// <summary>True while the stream is running: the player shows the live badge and a "Live" button that jumps back to the live edge.</summary>
    [JsonPropertyName("is_live")]
    public bool IsLive { get; set; }

    /// <summary>The playlist address, relative to the Engine, once the first pieces exist. Null while starting, after the stream ends and when it failed.</summary>
    [JsonPropertyName("hls_url")]
    public string? HlsUrl { get; set; }

    /// <summary>When the viewer tuned in. Rewinding goes back to here and no further.</summary>
    [JsonPropertyName("tuned_in_at")]
    public DateTimeOffset TunedInAt { get; set; }

    /// <summary>How many seconds of the stream exist now (tune-in to the live edge); a viewer may pause or rewind anywhere inside it.</summary>
    [JsonPropertyName("buffered_seconds")]
    public double BufferedSeconds { get; set; }

    /// <summary>The most seconds the Engine keeps for rewinding.</summary>
    [JsonPropertyName("max_rewind_seconds")]
    public double MaxRewindSeconds { get; set; }

    /// <summary>When the playlist address stops working; ask again before this.</summary>
    [JsonPropertyName("expires_at")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>How the stream is made for this player (direct, repackage, convert sound, encode) and the line to show while it is made.</summary>
    [JsonPropertyName("playback_path")]
    public PlaybackPathDto? PlaybackPath { get; set; }

    /// <summary>What is on now on this channel, when the guide has it.</summary>
    [JsonPropertyName("now")]
    public LiveTvProgramDto? Now { get; set; }

    /// <summary>What is on next.</summary>
    [JsonPropertyName("next")]
    public LiveTvProgramDto? Next { get; set; }

    /// <summary>True when the caller may start a recording from here ("Record this").</summary>
    [JsonPropertyName("can_record")]
    public bool CanRecord { get; set; }

    /// <summary>True when a recording of this channel is already running.</summary>
    [JsonPropertyName("is_recording")]
    public bool IsRecording { get; set; }

    /// <summary>Why a stream that ended or failed did, in a plain sentence. Null while it runs.</summary>
    [JsonPropertyName("ended_reason")]
    public string? EndedReason { get; set; }
}

/// <summary>What is using a tuner or a stream of a source (spec D7, D12).</summary>
public sealed class LiveTvTunerUseDto
{
    /// <summary>The id to stop: a live stream id or a recording id, by <see cref="Kind"/>.</summary>
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    /// <summary><c>live</c> (someone watching) or <c>recording</c>.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "live";

    [JsonPropertyName("channel_name")]
    public string ChannelName { get; set; } = "";

    /// <summary>The program being recorded; null for a live viewer.</summary>
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    /// <summary>Who is watching or who asked for the recording.</summary>
    [JsonPropertyName("profile_name")]
    public string? ProfileName { get; set; }

    [JsonPropertyName("started_at")]
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>True when the caller may stop it (their own, or any when they are an administrator).</summary>
    [JsonPropertyName("can_stop")]
    public bool CanStop { get; set; }
}

/// <summary>
/// The answer when a source has no stream left: the plain sentence, what is using the streams and the choice to stop one (spec D7). Sent as the
/// body of a 409, never as a silent failure.
/// </summary>
public sealed class LiveTvBusyResponse
{
    /// <summary>A fixed word clients can switch on: <c>tuners_busy</c>.</summary>
    [JsonPropertyName("code")]
    public string Code { get; set; } = "tuners_busy";

    /// <summary>The sentence to show, for example "Both tuners on HDHomeRun are busy: Alex is watching KABC and News at Ten is recording. Stop one to continue."</summary>
    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("source_id")]
    public Guid SourceId { get; set; }

    [JsonPropertyName("source_name")]
    public string SourceName { get; set; } = "";

    /// <summary>How many streams at once the source allows.</summary>
    [JsonPropertyName("limit")]
    public int Limit { get; set; }

    [JsonPropertyName("in_use")]
    public List<LiveTvTunerUseDto> InUse { get; set; } = [];
}

/// <summary>What is using a source right now and how many streams it allows.</summary>
public sealed class LiveTvTunerStatusDto
{
    [JsonPropertyName("source_id")]
    public Guid SourceId { get; set; }

    [JsonPropertyName("source_name")]
    public string SourceName { get; set; } = "";

    [JsonPropertyName("limit")]
    public int Limit { get; set; }

    [JsonPropertyName("in_use")]
    public List<LiveTvTunerUseDto> InUse { get; set; } = [];
}

public sealed class LiveTvTunerStatusResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvTunerStatusDto> Items { get; set; } = [];
}
