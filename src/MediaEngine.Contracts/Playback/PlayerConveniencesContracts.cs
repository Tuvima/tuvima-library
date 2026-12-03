using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.Playback;

/// <summary>
/// The ids of the "Skipping and skip lengths" options (spec player-conveniences D4, D5, D8). Like the "Video quality and devices" list, the
/// Engine owns this list and every client draws it, so a new client reads it instead of being rebuilt.
/// </summary>
public static class PlayerConvenienceOptionIds
{
    public const string AutoSkipIntro = "auto_skip_intro";
    public const string AutoSkipCredits = "auto_skip_credits";
    public const string AutoSkipRecap = "auto_skip_recap";
    public const string AutoSkipCommercials = "auto_skip_commercials";
    public const string SkipBackSeconds = "skip_back_seconds";
    public const string SkipForwardSeconds = "skip_forward_seconds";
}

/// <summary>What the player does when a skippable part (intro, credits, recap, commercials) starts: <c>off</c>, <c>ask</c> (the Skip button, the default) or <c>auto</c>.</summary>
public static class AutoSkipModes
{
    public const string Off = "off";
    public const string Ask = "ask";
    public const string Auto = "auto";
}

/// <summary>The kind of a track a person can rename.</summary>
public static class PlaybackTrackKinds
{
    public const string Audio = "audio";
    public const string Subtitle = "subtitle";
}

/// <summary>Where a language choice came from: this show's own choice, the profile's preference, or the file's default (spec player-conveniences D1).</summary>
public static class PlaybackChoiceSources
{
    public const string Show = "show";
    public const string Profile = "profile";
    public const string File = "file";
}

/// <summary>The four auto-skip choices of one profile.</summary>
public sealed class AutoSkipModesDto
{
    [JsonPropertyName("intro")] public string Intro { get; init; } = AutoSkipModes.Ask;
    [JsonPropertyName("credits")] public string Credits { get; init; } = AutoSkipModes.Ask;
    [JsonPropertyName("recap")] public string Recap { get; init; } = AutoSkipModes.Ask;
    [JsonPropertyName("commercials")] public string Commercials { get; init; } = AutoSkipModes.Ask;
}

/// <summary>How subtitles look (spec player-conveniences D2). Sent whole; the values are the ones <c>SubtitleLanguageSettingsDto</c> already uses.</summary>
public sealed class SubtitleStyleDto
{
    /// <summary><c>Small</c>, <c>Medium</c>, <c>Large</c> or <c>ExtraLarge</c>.</summary>
    [JsonPropertyName("size")] public string Size { get; init; } = PlaybackPreferenceValues.Medium;

    /// <summary>One of <see cref="PlaybackPreferenceValues.SubtitleColors"/>.</summary>
    [JsonPropertyName("color")] public string Color { get; init; } = PlaybackPreferenceValues.ColorWhite;

    /// <summary>The colour behind the text; one of <see cref="PlaybackPreferenceValues.SubtitleColors"/>.</summary>
    [JsonPropertyName("background_color")] public string BackgroundColor { get; init; } = PlaybackPreferenceValues.ColorBlack;

    /// <summary>How solid the background is, 0 (none) to 100.</summary>
    [JsonPropertyName("background_opacity")] public int BackgroundOpacity { get; init; } = PlaybackPreferenceValues.DefaultBackgroundOpacity;

    /// <summary><c>Bottom</c> or <c>Top</c>.</summary>
    [JsonPropertyName("position")] public string Position { get; init; } = PlaybackPreferenceValues.Bottom;
}

/// <summary>
/// What a person chose for one show (spec player-conveniences D1, D2): the languages and, optionally, a subtitle look for this show only.
/// A null language means "no choice for this show"; subtitle language <c>off</c> means no subtitles for this show.
/// </summary>
public sealed class ShowPlaybackChoiceDto
{
    [JsonPropertyName("show_id")] public Guid ShowId { get; init; }
    [JsonPropertyName("audio_language")] public string? AudioLanguage { get; init; }
    [JsonPropertyName("subtitle_language")] public string? SubtitleLanguage { get; init; }
    [JsonPropertyName("style")] public SubtitleStyleDto? Style { get; init; }
}

/// <summary>"Use for this show": saves the languages (and optionally the look) being used right now as this show's choice.</summary>
public sealed class SaveShowPlaybackChoiceRequest
{
    [JsonPropertyName("audio_language")] public string? AudioLanguage { get; init; }
    [JsonPropertyName("subtitle_language")] public string? SubtitleLanguage { get; init; }
    [JsonPropertyName("style")] public SubtitleStyleDto? Style { get; init; }
}

/// <summary>A person's own name for one track of one file.</summary>
public sealed class TrackNameDto
{
    /// <summary><see cref="PlaybackTrackKinds.Audio"/> or <see cref="PlaybackTrackKinds.Subtitle"/>.</summary>
    [JsonPropertyName("kind")] public string Kind { get; init; } = PlaybackTrackKinds.Audio;
    [JsonPropertyName("key")] public string Key { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
}

/// <summary>Renames one track; a blank name puts the Engine's own words back.</summary>
public sealed class SetTrackNameRequest
{
    [JsonPropertyName("kind")] public string Kind { get; init; } = PlaybackTrackKinds.Audio;
    [JsonPropertyName("key")] public string Key { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string? Name { get; init; }
}

/// <summary>
/// Everything a player needs, for one person and one file, to apply the player conveniences (spec player-conveniences D1-D6): the language to
/// start with and where it came from, the subtitle look, the timing nudge, the auto-skip choices and the person's own track names.
/// Every client reads the same answer, so the choice follows the person to the next episode and to every device.
/// </summary>
public sealed class PlaybackConveniencesDto
{
    [JsonPropertyName("asset_id")] public Guid AssetId { get; init; }

    /// <summary>The show the choices below are kept for (the film itself for a film); null when the file has no title the Engine can place.</summary>
    [JsonPropertyName("show_id")] public Guid? ShowId { get; init; }

    /// <summary>The audio language to start with; null when this show and the profile have no preference (the file's default plays).</summary>
    [JsonPropertyName("audio_language")] public string? AudioLanguage { get; init; }

    /// <summary>The subtitle language to start with, <c>off</c> for none; null when neither this show nor the profile has a preference.</summary>
    [JsonPropertyName("subtitle_language")] public string? SubtitleLanguage { get; init; }

    /// <summary>One of <see cref="PlaybackChoiceSources"/>: whose choice <see cref="AudioLanguage"/> and <see cref="SubtitleLanguage"/> are.</summary>
    [JsonPropertyName("language_source")] public string LanguageSource { get; init; } = PlaybackChoiceSources.File;

    /// <summary>True when this show has its own choice (the "Use for this show" switch is on).</summary>
    [JsonPropertyName("show_choice_saved")] public bool ShowChoiceSaved { get; init; }

    /// <summary>The subtitle look to use: this show's own when it has one, otherwise the profile's.</summary>
    [JsonPropertyName("style")] public SubtitleStyleDto Style { get; init; } = new();

    /// <summary>True when <see cref="Style"/> is this show's own look.</summary>
    [JsonPropertyName("style_is_show_only")] public bool StyleIsShowOnly { get; init; }

    /// <summary>The timing nudge for this file in seconds, in steps of 0.1; positive shows the subtitles later. 0 when never nudged.</summary>
    [JsonPropertyName("subtitle_offset_seconds")] public double SubtitleOffsetSeconds { get; init; }

    [JsonPropertyName("auto_skip")] public AutoSkipModesDto AutoSkip { get; init; } = new();

    /// <summary>How long the "Skipping intro" banner shows, with Undo, before an automatic skip jumps.</summary>
    [JsonPropertyName("auto_skip_notice_seconds")] public double AutoSkipNoticeSeconds { get; init; } = 2;

    [JsonPropertyName("track_names")] public IReadOnlyList<TrackNameDto> TrackNames { get; init; } = [];
}

/// <summary>Nudges the subtitles of one file. Whole 0.1 second steps between -120 and 120; 0 puts them back.</summary>
public sealed class SetSubtitleOffsetRequest
{
    [JsonPropertyName("offset_seconds")] public double OffsetSeconds { get; init; }
}

/// <summary>The timing nudge saved for one file.</summary>
public sealed class SubtitleOffsetDto
{
    [JsonPropertyName("asset_id")] public Guid AssetId { get; init; }
    [JsonPropertyName("offset_seconds")] public double OffsetSeconds { get; init; }
}

/// <summary>Asks the Engine to line one subtitle up against a second one (spec player-conveniences D3). Neither file is changed.</summary>
public sealed class SubtitleSyncRequest
{
    /// <summary>The subtitle that is early or late: its language, or the key of an embedded track (<c>s:3</c>).</summary>
    [JsonPropertyName("track")] public string Track { get; init; } = string.Empty;

    /// <summary>The second subtitle that is known to line up with the picture.</summary>
    [JsonPropertyName("reference_track")] public string ReferenceTrack { get; init; } = string.Empty;
}

/// <summary>The outcome of an automatic sync. When <see cref="Synced"/> is false the message says plainly why and nothing is saved.</summary>
public sealed class SubtitleSyncResultDto
{
    [JsonPropertyName("synced")] public bool Synced { get; init; }

    /// <summary>The nudge worked out, in seconds (only when <see cref="Synced"/>). It is saved for the file and can be undone with the nudge.</summary>
    [JsonPropertyName("offset_seconds")] public double OffsetSeconds { get; init; }

    /// <summary>How many lines of the two subtitles were matched to reach the answer.</summary>
    [JsonPropertyName("matched_lines")] public int MatchedLines { get; init; }

    [JsonPropertyName("message")] public string Message { get; init; } = string.Empty;
}
