using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.LiveTv;

/// <summary>How a channel was joined to its guide channel: <c>id</c>, <c>name</c>, <c>unmatched</c> or <c>none</c>.</summary>
public static class LiveTvGuideMatchNames
{
    public const string Id = "id";
    public const string Name = "name";
    public const string Unmatched = "unmatched";
    public const string None = "none";
}

/// <summary>A channel. Never carries a stream address.</summary>
public sealed class LiveTvChannelDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("source_id")]
    public Guid SourceId { get; set; }

    /// <summary>The channel number as the tuner reports it (for example 7.1); null for most IPTV channels.</summary>
    [JsonPropertyName("number")]
    public string? Number { get; set; }

    /// <summary>The name to show: the person's own name when they gave one, else the channel's.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("original_name")]
    public string OriginalName { get; set; } = "";

    /// <summary>The person's own name, or null.</summary>
    [JsonPropertyName("user_name")]
    public string? UserName { get; set; }

    [JsonPropertyName("group")]
    public string? Group { get; set; }

    [JsonPropertyName("sort_order")]
    public int SortOrder { get; set; }

    [JsonPropertyName("is_hidden")]
    public bool IsHidden { get; set; }

    /// <summary><c>id</c>, <c>name</c>, <c>unmatched</c> or <c>none</c>.</summary>
    [JsonPropertyName("guide_match")]
    public string GuideMatch { get; set; } = LiveTvGuideMatchNames.None;
}

public sealed class LiveTvChannelsResponse
{
    [JsonPropertyName("items")]
    public List<LiveTvChannelDto> Items { get; set; } = [];

    [JsonPropertyName("total")]
    public int Total { get; set; }
}

/// <summary>Renames and hides channels. A name left out keeps the name; an empty name goes back to the channel's own.</summary>
public sealed class EditLiveTvChannelsRequest
{
    [JsonPropertyName("channels")]
    public List<EditLiveTvChannelDto> Channels { get; set; } = [];
}

public sealed class EditLiveTvChannelDto
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("is_hidden")]
    public bool? IsHidden { get; set; }
}

/// <summary>Puts the listed channels first, in this order; the source's other channels follow in the order they had.</summary>
public sealed class ReorderLiveTvChannelsRequest
{
    [JsonPropertyName("channel_ids")]
    public List<Guid> ChannelIds { get; set; } = [];
}
