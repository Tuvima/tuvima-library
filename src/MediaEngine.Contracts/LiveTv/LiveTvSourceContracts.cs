using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.LiveTv;

/// <summary>Whether Live TV is in use at all. Live TV shows in Watch only once a tuner or source has been added (spec live-tv-and-dvr D1).</summary>
public sealed class LiveTvStatusDto
{
    [JsonPropertyName("has_sources")]
    public bool HasSources { get; set; }

    [JsonPropertyName("source_count")]
    public int SourceCount { get; set; }
}

/// <summary>The kinds of source.</summary>
public static class LiveTvSourceKindNames
{
    public const string NetworkTuner = "network_tuner";
    public const string Iptv = "iptv";
}

/// <summary>A source as the Live TV settings show it. Never carries a playlist or guide address or a stream address.</summary>
public sealed class LiveTvSourceDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    /// <summary><c>network_tuner</c> or <c>iptv</c>.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary><c>active</c> or <c>paused</c>.</summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = "active";

    /// <summary>Network tuners: the box's model, for example "HDHomeRun Connect 4".</summary>
    [JsonPropertyName("device_model")]
    public string? DeviceModel { get; set; }

    /// <summary>Network tuners: the box's address on the home network.</summary>
    [JsonPropertyName("device_address")]
    public string? DeviceAddress { get; set; }

    [JsonPropertyName("tuner_count")]
    public int TunerCount { get; set; }

    /// <summary>How many streams this source allows at once (spec D12).</summary>
    [JsonPropertyName("streams_at_once")]
    public int StreamsAtOnce { get; set; }

    /// <summary><c>address</c> or <c>file</c>; null for a tuner.</summary>
    [JsonPropertyName("playlist_location_kind")]
    public string? PlaylistLocationKind { get; set; }

    /// <summary><c>address</c> or <c>file</c>; null when the source has no guide file or address.</summary>
    [JsonPropertyName("guide_location_kind")]
    public string? GuideLocationKind { get; set; }

    /// <summary>Minutes between scheduled refreshes; 0 means only when asked.</summary>
    [JsonPropertyName("refresh_interval_minutes")]
    public int RefreshIntervalMinutes { get; set; }

    [JsonPropertyName("next_refresh_at")]
    public DateTimeOffset? NextRefreshAt { get; set; }

    [JsonPropertyName("last_refresh_at")]
    public DateTimeOffset? LastRefreshAt { get; set; }

    [JsonPropertyName("last_good_refresh_at")]
    public DateTimeOffset? LastGoodRefreshAt { get; set; }

    /// <summary>True when the last refresh worked, false when it failed (the last good list is kept), null before the first refresh.</summary>
    [JsonPropertyName("last_refresh_ok")]
    public bool? LastRefreshOk { get; set; }

    /// <summary>A plain sentence about the last refresh. Never holds an address or a login.</summary>
    [JsonPropertyName("last_refresh_note")]
    public string? LastRefreshNote { get; set; }

    [JsonPropertyName("guide_last_import_at")]
    public DateTimeOffset? GuideLastImportAt { get; set; }

    /// <summary>True when a refresh of this source is queued or running.</summary>
    [JsonPropertyName("refresh_running")]
    public bool RefreshRunning { get; set; }

    /// <summary>Channels in ticked groups (hidden ones included).</summary>
    [JsonPropertyName("channel_count")]
    public int ChannelCount { get; set; }

    [JsonPropertyName("visible_channel_count")]
    public int VisibleChannelCount { get; set; }

    [JsonPropertyName("group_count")]
    public int GroupCount { get; set; }

    [JsonPropertyName("enabled_group_count")]
    public int EnabledGroupCount { get; set; }

    /// <summary>Channels that have a guide to match against and found no match.</summary>
    [JsonPropertyName("unmatched_channel_count")]
    public int UnmatchedChannelCount { get; set; }
}

public sealed class LiveTvSourcesResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvSourceDto> Items { get; set; } = [];
}

/// <summary>A network tuner found on the home network, waiting for the person to confirm it.</summary>
public sealed class DiscoveredTunerDto
{
    [JsonPropertyName("device_id")]
    public string DeviceId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("model")]
    public string Model { get; set; } = "";

    [JsonPropertyName("address")]
    public string Address { get; set; } = "";

    [JsonPropertyName("tuner_count")]
    public int TunerCount { get; set; }

    /// <summary>True when this box is already a source.</summary>
    [JsonPropertyName("already_added")]
    public bool AlreadyAdded { get; set; }
}

/// <summary>Asks for a scan of the home network. With an address, only that box is asked (for a box the scan cannot reach).</summary>
public sealed class DiscoverTunersRequest
{
    [JsonPropertyName("address")]
    public string? Address { get; set; }
}

public sealed class DiscoverTunersResponse
{
    [JsonPropertyName("tuners")]
    public List<DiscoveredTunerDto> Tuners { get; set; } = [];

    /// <summary>A plain sentence when nothing was found or a typed address could not be used.</summary>
    [JsonPropertyName("note")]
    public string? Note { get; set; }
}

/// <summary>The person confirms a box that was found. The Engine asks the box again, so nothing but the address is trusted.</summary>
public sealed class ConfirmTunerRequest
{
    [JsonPropertyName("address")]
    public string Address { get; set; } = "";

    /// <summary>The name to show; the box's own name when left out.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

/// <summary>Adds an IPTV source. The locations are held encrypted and never returned.</summary>
public sealed class AddIptvSourceRequest
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>The playlist (M3U): a web address, or a path to a file on this computer.</summary>
    [JsonPropertyName("playlist_location")]
    public string PlaylistLocation { get; set; } = "";

    [JsonPropertyName("playlist_is_file")]
    public bool PlaylistIsFile { get; set; }

    /// <summary>The optional guide (XMLTV): a web address, or a path to a file. Empty for none.</summary>
    [JsonPropertyName("guide_location")]
    public string? GuideLocation { get; set; }

    [JsonPropertyName("guide_is_file")]
    public bool GuideIsFile { get; set; }

    [JsonPropertyName("streams_at_once")]
    public int StreamsAtOnce { get; set; } = 1;

    [JsonPropertyName("refresh_interval_minutes")]
    public int RefreshIntervalMinutes { get; set; }
}

/// <summary>
/// Changes a source. A part left out (null) keeps its value. A playlist or guide location sent here replaces the saved one; an empty guide
/// location removes the guide.
/// </summary>
public sealed class UpdateLiveTvSourceRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary><c>active</c> or <c>paused</c>.</summary>
    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("streams_at_once")]
    public int? StreamsAtOnce { get; set; }

    [JsonPropertyName("refresh_interval_minutes")]
    public int? RefreshIntervalMinutes { get; set; }

    [JsonPropertyName("playlist_location")]
    public string? PlaylistLocation { get; set; }

    [JsonPropertyName("playlist_is_file")]
    public bool PlaylistIsFile { get; set; }

    [JsonPropertyName("guide_location")]
    public string? GuideLocation { get; set; }

    [JsonPropertyName("guide_is_file")]
    public bool GuideIsFile { get; set; }
}

/// <summary>A refresh was queued.</summary>
public sealed class LiveTvRefreshQueuedResponse
{
    [JsonPropertyName("operation_id")]
    public Guid OperationId { get; set; }

    /// <summary>True when a refresh of this source was already waiting or running, so no second one was queued.</summary>
    [JsonPropertyName("already_queued")]
    public bool AlreadyQueued { get; set; }
}

/// <summary>A group of an IPTV playlist.</summary>
public sealed class LiveTvGroupDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("channel_count")]
    public int ChannelCount { get; set; }

    [JsonPropertyName("is_enabled")]
    public bool IsEnabled { get; set; }
}

public sealed class LiveTvGroupsResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvGroupDto> Items { get; set; } = [];

    [JsonPropertyName("total")]
    public int Total { get; set; }
}

/// <summary>Ticks or unticks groups by name. A group left out keeps its state.</summary>
public sealed class SetLiveTvGroupsRequest
{
    [JsonPropertyName("groups")]
    public List<LiveTvGroupChoiceDto> Groups { get; set; } = [];
}

public sealed class LiveTvGroupChoiceDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("is_enabled")]
    public bool IsEnabled { get; set; }
}

/// <summary>What the Engine knows about USB tuners on this computer (spec: USB tuners are listed when the computer sees one).</summary>
public sealed class UsbTunersResponse
{
    /// <summary>False when this operating system cannot be scanned for USB devices by the Engine.</summary>
    [JsonPropertyName("scan_supported")]
    public bool ScanSupported { get; set; }

    /// <summary>The models supported on this operating system, by name.</summary>
    [JsonPropertyName("supported_models")]
    public List<string> SupportedModels { get; set; } = [];

    /// <summary>Supported tuners the computer sees right now.</summary>
    [JsonPropertyName("found")]
    public List<UsbTunerDto> Found { get; set; } = [];

    [JsonPropertyName("note")]
    public string? Note { get; set; }
}

public sealed class UsbTunerDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("vendor_id")]
    public string VendorId { get; set; } = "";

    [JsonPropertyName("product_id")]
    public string ProductId { get; set; } = "";
}
