using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Configuration;

/// <summary>
/// How Live TV sources are found, refreshed and kept, loaded from <c>config/live_tv.json</c> (spec live-tv-and-dvr WP1, WP1b, WP2).
/// Everything here has a safe default, so a missing file means the values below.
/// </summary>
public sealed class LiveTvSettings
{
    /// <summary>How long a scan of the home network waits for network tuners to answer.</summary>
    [JsonPropertyName("discovery_timeout_ms")]
    public int DiscoveryTimeoutMs { get; set; } = 2500;

    /// <summary>How long one request to a tuner, a playlist or a guide file may take before it counts as failed.</summary>
    [JsonPropertyName("request_timeout_seconds")]
    public int RequestTimeoutSeconds { get; set; } = 60;

    /// <summary>The largest playlist Library reads. A larger one is refused with a plain sentence.</summary>
    [JsonPropertyName("max_playlist_bytes")]
    public long MaxPlaylistBytes { get; set; } = 100L * 1024 * 1024;

    /// <summary>The largest guide file Library reads, counted after unpacking a compressed one.</summary>
    [JsonPropertyName("max_guide_bytes")]
    public long MaxGuideBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>The most channels one source may hold.</summary>
    [JsonPropertyName("max_channels_per_source")]
    public int MaxChannelsPerSource { get; set; } = 100_000;

    /// <summary>
    /// A playlist with at least this many channels is a big playlist: every group in it starts hidden and the person ticks the ones to use
    /// (D11). A smaller one starts with every group shown.
    /// </summary>
    [JsonPropertyName("big_playlist_channel_threshold")]
    public int BigPlaylistChannelThreshold { get; set; } = 500;

    /// <summary>The refresh schedules a person may choose, in minutes between refreshes. 0 means only when asked (hourly, every night, weekly).</summary>
    [JsonPropertyName("refresh_intervals_minutes")]
    public List<int> RefreshIntervalsMinutes { get; set; } = [0, 60, 1440, 10080];

    /// <summary>How often the scheduler looks for a source whose refresh is due.</summary>
    [JsonPropertyName("scheduler_tick_seconds")]
    public int SchedulerTickSeconds { get; set; } = 60;

    /// <summary>After a failed refresh, how many minutes before the scheduled refresh tries again (never later than the schedule itself).</summary>
    [JsonPropertyName("failed_refresh_retry_minutes")]
    public int FailedRefreshRetryMinutes { get; set; } = 30;

    /// <summary>The most streams at once a person may set for one source.</summary>
    [JsonPropertyName("max_streams_limit")]
    public int MaxStreamsLimit { get; set; } = 50;

    /// <summary>How many days a channel that a refresh no longer lists is kept (hidden) before it is removed, so a provider hiccup never loses the person's renames.</summary>
    [JsonPropertyName("missing_channel_retention_days")]
    public int MissingChannelRetentionDays { get; set; } = 30;

    /// <summary>How many hours of guide before now are kept, so "now" always has its row.</summary>
    [JsonPropertyName("guide_past_hours")]
    public int GuidePastHours { get; set; } = 3;

    /// <summary>How many days of guide ahead of now are kept. Anything the guide holds beyond that is dropped.</summary>
    [JsonPropertyName("guide_future_days")]
    public int GuideFutureDays { get; set; } = 14;

    /// <summary>How long each piece of a live stream is, in seconds. Shorter starts sooner; longer is lighter on the Engine.</summary>
    [JsonPropertyName("live_segment_seconds")]
    public int LiveSegmentSeconds { get; set; } = 4;

    /// <summary>How many minutes a live stream keeps so a viewer can pause and rewind to when they tuned in (never longer than they have watched).</summary>
    [JsonPropertyName("live_buffer_minutes")]
    public int LiveBufferMinutes { get; set; } = 120;

    /// <summary>A live stream nobody has fetched or asked about for this many minutes ends and gives its tuner back. A viewer who paused keeps it this long.</summary>
    [JsonPropertyName("live_idle_minutes")]
    public int LiveIdleMinutes { get; set; } = 30;

    /// <summary>How long a start waits for the first piece of the live stream before it says the channel did not start.</summary>
    [JsonPropertyName("live_start_timeout_seconds")]
    public int LiveStartTimeoutSeconds { get; set; } = 30;

    /// <summary>How long looking at a channel's stream (to choose how to play it) may take.</summary>
    [JsonPropertyName("live_probe_timeout_seconds")]
    public int LiveProbeTimeoutSeconds { get; set; } = 15;

    /// <summary>How often the recording scheduler looks for a recording to start, one to stop, a rule to apply and the disk to check.</summary>
    [JsonPropertyName("recording_tick_seconds")]
    public int RecordingTickSeconds { get; set; } = 15;

    /// <summary>
    /// New recordings pause while the recordings folder's drive has less free space than this many gigabytes. Nothing already recorded is ever
    /// deleted to make room.
    /// </summary>
    [JsonPropertyName("recording_low_space_gigabytes")]
    public double RecordingLowSpaceGigabytes { get; set; } = 10;

    /// <summary>A recording that is running stops (keeping what it has) when free space falls below this many gigabytes.</summary>
    [JsonPropertyName("recording_stop_space_gigabytes")]
    public double RecordingStopSpaceGigabytes { get; set; } = 2;

    /// <summary>The most minutes a person may start early or end late.</summary>
    [JsonPropertyName("recording_max_padding_minutes")]
    public int RecordingMaxPaddingMinutes { get; set; } = 180;

    /// <summary>How long "Record this" records when the guide does not say when the program ends.</summary>
    [JsonPropertyName("record_now_default_minutes")]
    public int RecordNowDefaultMinutes { get; set; } = 60;

    /// <summary>How many times a recording whose stream drops reconnects before it ends early and says so.</summary>
    [JsonPropertyName("recording_max_reconnects")]
    public int RecordingMaxReconnects { get; set; } = 5;

    /// <summary>How many seconds a recording whose stream dropped waits before it reconnects.</summary>
    [JsonPropertyName("recording_reconnect_seconds")]
    public int RecordingReconnectSeconds { get; set; } = 3;

    /// <summary>A finished recording smaller than this many bytes counts as failed: nothing usable was written.</summary>
    [JsonPropertyName("recording_min_file_bytes")]
    public long RecordingMinFileBytes { get; set; } = 1024 * 1024;

    /// <summary>How many days ahead of now the guide is looked at when applying series rules.</summary>
    [JsonPropertyName("recording_rule_horizon_days")]
    public int RecordingRuleHorizonDays { get; set; } = 7;

    /// <summary>The most series rules one Library holds.</summary>
    [JsonPropertyName("max_recording_rules")]
    public int MaxRecordingRules { get; set; } = 200;

    /// <summary>
    /// The USB tuners Library supports, per operating system (spec: "which are supported per operating system"). A USB tuner needs a driver and
    /// operating system support, so this list is the only thing that decides what is offered. Each entry is a name and the USB vendor and
    /// product ids (four hex digits each). Empty until a list is agreed; an unlisted device is never offered.
    /// </summary>
    [JsonPropertyName("usb_tuners")]
    public UsbTunerSupport UsbTuners { get; set; } = new();
}

/// <summary>The supported USB tuners for each operating system.</summary>
public sealed class UsbTunerSupport
{
    [JsonPropertyName("windows")]
    public List<UsbTunerModel> Windows { get; set; } = [];

    [JsonPropertyName("linux")]
    public List<UsbTunerModel> Linux { get; set; } = [];

    [JsonPropertyName("macos")]
    public List<UsbTunerModel> MacOs { get; set; } = [];
}

/// <summary>One supported USB tuner model.</summary>
public sealed class UsbTunerModel
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The USB vendor id, four hex digits.</summary>
    [JsonPropertyName("vendor_id")]
    public string VendorId { get; set; } = string.Empty;

    /// <summary>The USB product id, four hex digits.</summary>
    [JsonPropertyName("product_id")]
    public string ProductId { get; set; } = string.Empty;
}
