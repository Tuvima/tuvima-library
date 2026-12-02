namespace MediaEngine.Storage.LiveTv;

/// <summary>The kinds of Live TV source (spec live-tv-and-dvr).</summary>
public static class LiveTvSourceKinds
{
    /// <summary>An antenna box on the home network (HDHomeRun style).</summary>
    public const string NetworkTuner = "network_tuner";

    /// <summary>An IPTV provider's playlist and optional guide.</summary>
    public const string Iptv = "iptv";
}

/// <summary>Whether a source's playlist or guide is an address or a file on this computer.</summary>
public static class LiveTvLocationKinds
{
    public const string Address = "address";
    public const string File = "file";

    public static bool IsKnown(string? kind) => kind is Address or File;
}

public static class LiveTvSourceStatuses
{
    public const string Active = "active";
    public const string Paused = "paused";
}

/// <summary>How a channel was joined to its guide channel.</summary>
public static class LiveTvGuideMatches
{
    /// <summary>No guide to match against.</summary>
    public const string None = "none";

    /// <summary>Matched by the playlist's own channel id.</summary>
    public const string Id = "id";

    /// <summary>Matched by name.</summary>
    public const string Name = "name";

    /// <summary>A guide exists and nothing matched.</summary>
    public const string Unmatched = "unmatched";
}

/// <summary>Where a guide entry came from.</summary>
public static class LiveTvGuideOrigins
{
    /// <summary>The tuner's own on-air guide.</summary>
    public const string Tuner = "tuner";

    /// <summary>A guide file or address (XMLTV) the person supplied.</summary>
    public const string Xmltv = "xmltv";
}

/// <summary>A Live TV source row. Holds no playlist or guide address: those are in the encrypted keys store.</summary>
public sealed class LiveTvSource
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = LiveTvSourceKinds.Iptv;
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = LiveTvSourceStatuses.Active;
    public string? DeviceId { get; set; }
    public string? DeviceModel { get; set; }
    public string? DeviceAddress { get; set; }
    public int TunerCount { get; set; }
    public int MaxStreams { get; set; } = 1;
    public string? PlaylistLocationKind { get; set; }
    public string? GuideLocationKind { get; set; }
    public int RefreshIntervalMinutes { get; set; }
    public DateTimeOffset? NextRefreshAt { get; set; }
    public DateTimeOffset? LastRefreshAt { get; set; }
    public DateTimeOffset? LastGoodRefreshAt { get; set; }
    public bool? LastRefreshOk { get; set; }
    public string? LastRefreshNote { get; set; }
    public DateTimeOffset? GuideLastImportAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A group of an IPTV playlist and whether the person ticked it.</summary>
public sealed class LiveTvGroup
{
    public Guid SourceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int ChannelCount { get; set; }
    public bool IsEnabled { get; set; }
}

/// <summary>A channel row. <see cref="StreamUrlProtected"/> is machine-encrypted and never leaves the Engine.</summary>
public sealed class LiveTvChannel
{
    public Guid Id { get; set; }
    public Guid SourceId { get; set; }
    public string SourceChannelKey { get; set; } = string.Empty;
    public string? ProviderChannelId { get; set; }
    public string? GuideNumber { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string? UserName { get; set; }
    public string? GroupName { get; set; }
    public int SortOrder { get; set; }
    public bool IsHidden { get; set; }
    public string? StreamUrlProtected { get; set; }
    public string? GuideChannelId { get; set; }
    public string GuideMatch { get; set; } = LiveTvGuideMatches.None;
    public DateTimeOffset? MissingSince { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>The name shown: the person's own name when they gave one.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(UserName) ? OriginalName : UserName;
}

/// <summary>One channel as a refresh found it. The stream address arrives already machine-encrypted.</summary>
public sealed record RefreshedChannel(
    string Key,
    string? ProviderChannelId,
    string? GuideNumber,
    string Name,
    string? GroupName,
    string? StreamUrlProtected);

/// <summary>What applying a refresh did, for the plain note and the tests.</summary>
public sealed record RefreshApplyResult(int Added, int Updated, int NoLongerListed, int Groups);

/// <summary>Which channels a list asks for.</summary>
public sealed class LiveTvChannelQuery
{
    public Guid? SourceId { get; init; }

    /// <summary>Only these channels, when set.</summary>
    public IReadOnlyList<Guid>? ChannelIds { get; init; }

    /// <summary>True for the watching list: not hidden, in a ticked group, from an active source. False for the administrator's list, which keeps hidden channels.</summary>
    public bool WatchableOnly { get; init; }

    public string? Search { get; init; }
    public int Limit { get; init; } = 100;
    public int Offset { get; init; }
}

public sealed record LiveTvChannelPage(IReadOnlyList<LiveTvChannel> Items, int Total);

/// <summary>A person's edit to one channel. A null <see cref="UserName"/> leaves the name alone; an empty one clears it.</summary>
public sealed record LiveTvChannelEdit(Guid ChannelId, string? UserName, bool? IsHidden);

/// <summary>A source's channel numbers.</summary>
public sealed record LiveTvSourceCounts(int Channels, int Visible, int Hidden, int Groups, int EnabledGroups, int Unmatched);

/// <summary>A guide entry row.</summary>
public sealed class LiveTvGuideEntry
{
    public long Id { get; set; }
    public Guid ChannelId { get; set; }
    public Guid SourceId { get; set; }
    public string Origin { get; set; } = LiveTvGuideOrigins.Xmltv;
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public string? Description { get; set; }
    public string? Category { get; set; }
    public string? ContentRating { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
}
