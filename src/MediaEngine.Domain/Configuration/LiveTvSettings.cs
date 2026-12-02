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
