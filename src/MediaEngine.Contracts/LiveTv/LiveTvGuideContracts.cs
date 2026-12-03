using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.LiveTv;

/// <summary>One program in the guide.</summary>
public sealed class LiveTvProgramDto
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("subtitle")]
    public string? Subtitle { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("category")]
    public string? Category { get; set; }

    /// <summary>The broadcast's own rating, when the guide carries one.</summary>
    [JsonPropertyName("content_rating")]
    public string? ContentRating { get; set; }

    [JsonPropertyName("season_number")]
    public int? SeasonNumber { get; set; }

    [JsonPropertyName("episode_number")]
    public int? EpisodeNumber { get; set; }

    [JsonPropertyName("starts_at")]
    public DateTimeOffset StartsAt { get; set; }

    [JsonPropertyName("ends_at")]
    public DateTimeOffset EndsAt { get; set; }

    /// <summary><c>tuner</c> (the broadcast's own guide) or <c>xmltv</c> (a guide the person supplied).</summary>
    [JsonPropertyName("origin")]
    public string Origin { get; set; } = "";
}

/// <summary>A channel with what is on now and what is next. Both are null when the channel has no guide data ("No guide data").</summary>
public sealed class LiveTvNowNextDto
{
    [JsonPropertyName("channel")]
    public LiveTvChannelDto Channel { get; set; } = new();

    [JsonPropertyName("now")]
    public LiveTvProgramDto? Now { get; set; }

    [JsonPropertyName("next")]
    public LiveTvProgramDto? Next { get; set; }
}

public sealed class LiveTvNowNextResponse
{
    /// <summary>The moment the answer is for.</summary>
    [JsonPropertyName("at")]
    public DateTimeOffset At { get; set; }

    [JsonPropertyName("items")]
    public List<LiveTvNowNextDto> Items { get; set; } = [];

    [JsonPropertyName("total")]
    public int Total { get; set; }
}
