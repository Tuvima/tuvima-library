using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Music;

/// <summary>One song in a similar-songs or radio answer. <see cref="Artist"/> is the credit line ("Artist feat. Artist"); <see cref="Reasons"/> are codes (same-mood, similar-sound, same-artist, same-genre, same-era, same-album) the Dashboard turns into chips.</summary>
public sealed class MusicSongDto
{
    [JsonPropertyName("work_id")]
    public Guid WorkId { get; set; }

    [JsonPropertyName("asset_id")]
    public Guid? AssetId { get; set; }

    [JsonPropertyName("album_id")]
    public Guid? AlbumId { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = "";

    [JsonPropertyName("album")]
    public string? Album { get; set; }

    [JsonPropertyName("cover_url")]
    public string? CoverUrl { get; set; }

    [JsonPropertyName("reasons")]
    public List<string> Reasons { get; set; } = [];

    [JsonPropertyName("score")]
    public double Score { get; set; }
}

/// <summary>How far the background fingerprinting has got ("Analysing your music: 4,210 of 12,800").</summary>
public sealed class MusicAnalysisProgressDto
{
    [JsonPropertyName("total_songs")]
    public int TotalSongs { get; set; }

    [JsonPropertyName("analysed")]
    public int Analysed { get; set; }

    [JsonPropertyName("sound_analysis_available")]
    public bool SoundAnalysisAvailable { get; set; }

    [JsonPropertyName("is_complete")]
    public bool IsComplete { get; set; }
}

/// <summary>"Similar songs" for one song. <see cref="TagsOnly"/> is true when no sound analysis was used, so the list says so.</summary>
public sealed class SimilarSongsResponse
{
    [JsonPropertyName("items")]
    public List<MusicSongDto> Items { get; set; } = [];

    [JsonPropertyName("tags_only")]
    public bool TagsOnly { get; set; }

    [JsonPropertyName("analysis")]
    public MusicAnalysisProgressDto Analysis { get; set; } = new();
}

/// <summary>What a radio starts from: <see cref="Kind"/> is song, album, playlist (with <see cref="Id"/>) or artist, genre, mood (with <see cref="Text"/>).</summary>
public sealed class StartRadioRequest
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("id")]
    public Guid? Id { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }
}

/// <summary>A radio's batch of songs: the first batch starts with the seed; each next batch is the next songs to keep ready.</summary>
public sealed class RadioBatchResponse
{
    [JsonPropertyName("session_id")]
    public Guid SessionId { get; set; }

    [JsonPropertyName("seed_kind")]
    public string SeedKind { get; set; } = "";

    [JsonPropertyName("seed_label")]
    public string SeedLabel { get; set; } = "";

    [JsonPropertyName("variety")]
    public string Variety { get; set; } = "Mixed";

    [JsonPropertyName("items")]
    public List<MusicSongDto> Items { get; set; } = [];

    [JsonPropertyName("analysis")]
    public MusicAnalysisProgressDto Analysis { get; set; } = new();
}

/// <summary>A person's radio choice: Familiar, Mixed or Adventurous.</summary>
public sealed class RadioSettingsDto
{
    [JsonPropertyName("variety")]
    public string Variety { get; set; } = "Mixed";
}

/// <summary>Saves a person's radio choice.</summary>
public sealed class SaveRadioSettingsRequest
{
    [JsonPropertyName("variety")]
    public string Variety { get; set; } = "Mixed";
}

/// <summary>One track a CUE sheet lists for a one-file album.</summary>
public sealed class CueTrackDto
{
    [JsonPropertyName("number")]
    public int Number { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = "";

    [JsonPropertyName("start_seconds")]
    public double StartSeconds { get; set; }

    [JsonPropertyName("duration_seconds")]
    public double? DurationSeconds { get; set; }
}

/// <summary>The tracks of the CUE sheet beside a one-file album.</summary>
public sealed class CueTracksResponse
{
    [JsonPropertyName("work_id")]
    public Guid WorkId { get; set; }

    [JsonPropertyName("asset_id")]
    public Guid AssetId { get; set; }

    [JsonPropertyName("album_title")]
    public string? AlbumTitle { get; set; }

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("tracks")]
    public List<CueTrackDto> Tracks { get; set; } = [];
}

/// <summary>Whether the optional internet radio directory is on. It is off until an administrator turns it on.</summary>
public sealed class InternetRadioStatusDto
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
}

/// <summary>An administrator's switch for internet radio.</summary>
public sealed class SetInternetRadioEnabledRequest
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }
}

/// <summary>One internet radio station as the directory described it. <see cref="StreamUrl"/> is an http or https address the player opens directly.</summary>
public sealed class InternetRadioStationDto
{
    [JsonPropertyName("station_id")]
    public string StationId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("stream_url")]
    public string StreamUrl { get; set; } = "";

    [JsonPropertyName("homepage_url")]
    public string? HomepageUrl { get; set; }

    [JsonPropertyName("favicon_url")]
    public string? FaviconUrl { get; set; }

    [JsonPropertyName("country")]
    public string? Country { get; set; }

    [JsonPropertyName("tags")]
    public string? Tags { get; set; }

    [JsonPropertyName("codec")]
    public string? Codec { get; set; }

    [JsonPropertyName("bitrate_kbps")]
    public int? BitrateKbps { get; set; }
}

/// <summary>A list of internet radio stations (a search result, or a person's favourites).</summary>
public sealed class InternetRadioStationsResponse
{
    [JsonPropertyName("stations")]
    public List<InternetRadioStationDto> Stations { get; set; } = [];
}
