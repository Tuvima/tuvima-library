using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Configuration;

/// <summary>
/// The settings of the small extras (spec small-extras), loaded from <c>config/small-extras.json</c>. The values below apply when the
/// file is missing or unusable, so a fresh install behaves the same.
/// </summary>
public sealed class SmallExtrasConfiguration
{
    [JsonPropertyName("household_message")]
    public HouseholdMessageConfiguration HouseholdMessage { get; set; } = new();

    [JsonPropertyName("theme_music")]
    public ThemeMusicConfiguration ThemeMusic { get; set; } = new();

    [JsonPropertyName("weekly_digest")]
    public WeeklyDigestConfiguration WeeklyDigest { get; set; } = new();
}

/// <summary>How long a household message is kept and how long it may be.</summary>
public sealed class HouseholdMessageConfiguration
{
    [JsonPropertyName("retention_days")]
    public int RetentionDays { get; set; } = 30;

    [JsonPropertyName("max_length")]
    public int MaxLength { get; set; } = 280;
}

/// <summary>Which files count as a theme tune, and how loud it plays.</summary>
public sealed class ThemeMusicConfiguration
{
    [JsonPropertyName("file_names")]
    public List<string> FileNames { get; set; } = ["theme", "theme-music", "theme_music"];

    [JsonPropertyName("extensions")]
    public List<string> Extensions { get; set; } = [".mp3", ".m4a", ".flac", ".ogg", ".opus", ".wav"];

    [JsonPropertyName("volume")]
    public double Volume { get; set; } = 0.25;
}

/// <summary>When the weekly digest is built and how long its card stays on Home.</summary>
public sealed class WeeklyDigestConfiguration
{
    [JsonPropertyName("day")]
    public string Day { get; set; } = "monday";

    [JsonPropertyName("hour")]
    public int Hour { get; set; } = 8;

    [JsonPropertyName("card_visible_days")]
    public int CardVisibleDays { get; set; } = 1;

    [JsonPropertyName("keep_days")]
    public int KeepDays { get; set; } = 60;
}
