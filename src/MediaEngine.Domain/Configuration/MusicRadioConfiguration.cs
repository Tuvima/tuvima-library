using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Configuration;

/// <summary>
/// The settings of similar songs and radio (spec music-similar-songs-and-radio), loaded from <c>config/music-radio.json</c>. The values
/// below apply when the file is missing or unusable, so a fresh install behaves the same.
/// </summary>
public sealed class MusicRadioConfiguration
{
    [JsonPropertyName("similarity")]
    public SongSimilarityConfiguration Similarity { get; set; } = new();

    [JsonPropertyName("analysis")]
    public SongAnalysisConfiguration Analysis { get; set; } = new();

    [JsonPropertyName("radio")]
    public RadioQueueConfiguration Radio { get; set; } = new();

    [JsonPropertyName("internet_radio")]
    public InternetRadioConfiguration InternetRadio { get; set; } = new();
}

/// <summary>How much each tag counts when two songs are compared.</summary>
public sealed class SongSimilarityConfiguration
{
    [JsonPropertyName("weights")]
    public SongSimilarityWeights Weights { get; set; } = new();

    /// <summary>The lowest score (0 to 1) that still counts as similar.</summary>
    [JsonPropertyName("minimum_score")]
    public double MinimumScore { get; set; } = 0.08;

    /// <summary>How much of the score comes from the sound once both songs have a sound vector (0 to 1); the tags make up the rest.</summary>
    [JsonPropertyName("sound_weight")]
    public double SoundWeight { get; set; } = 0.5;
}

/// <summary>Relative weights of the tag parts of a song comparison.</summary>
public sealed class SongSimilarityWeights
{
    [JsonPropertyName("genre")]
    public double Genre { get; set; } = 0.40;

    [JsonPropertyName("mood")]
    public double Mood { get; set; } = 0.25;

    [JsonPropertyName("artist")]
    public double Artist { get; set; } = 0.20;

    [JsonPropertyName("era")]
    public double Era { get; set; } = 0.10;

    [JsonPropertyName("album")]
    public double Album { get; set; } = 0.05;

    public double Total => Genre + Mood + Artist + Era + Album;
}

/// <summary>How the background fingerprint job paces itself.</summary>
public sealed class SongAnalysisConfiguration
{
    [JsonPropertyName("local_sound")]
    public bool LocalSound { get; set; }

    /// <summary>Opt into production ranking only after blind preference and playback checks.</summary>
    [JsonPropertyName("promote_sound")]
    public bool PromoteSound { get; set; }

    [JsonPropertyName("batch_size")]
    public int BatchSize { get; set; } = 25;

    /// <summary>Seconds between two batches while work remains.</summary>
    [JsonPropertyName("pause_seconds")]
    public int PauseSeconds { get; set; } = 20;

    /// <summary>Seconds the job waits when someone is playing music (it never works during playback).</summary>
    [JsonPropertyName("listening_pause_seconds")]
    public int ListeningPauseSeconds { get; set; } = 120;

    /// <summary>Minutes the job sleeps once every song has a current fingerprint, before it looks for new songs.</summary>
    [JsonPropertyName("idle_minutes")]
    public int IdleMinutes { get; set; } = 10;
}

/// <summary>How a radio keeps its queue.</summary>
public sealed class RadioQueueConfiguration
{
    /// <summary>How many songs a radio keeps ready after the one playing.</summary>
    [JsonPropertyName("batch_size")]
    public int BatchSize { get; set; } = 10;

    [JsonPropertyName("session_hours")]
    public int SessionHours { get; set; } = 12;

    [JsonPropertyName("max_sessions")]
    public int MaxSessions { get; set; } = 200;

    /// <summary>The latest songs a radio never repeats, even when it has played through the whole library and starts over.</summary>
    [JsonPropertyName("never_repeat_last")]
    public int NeverRepeatLast { get; set; } = 25;
}

/// <summary>The optional internet radio directory.</summary>
public sealed class InternetRadioConfiguration
{
    [JsonPropertyName("directory_urls")]
    public List<string> DirectoryUrls { get; set; } =
        ["https://de1.api.radio-browser.info", "https://nl1.api.radio-browser.info", "https://at1.api.radio-browser.info"];

    [JsonPropertyName("search_limit")]
    public int SearchLimit { get; set; } = 30;

    [JsonPropertyName("timeout_seconds")]
    public int TimeoutSeconds { get; set; } = 10;
}
