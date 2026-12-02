using System.Globalization;
using System.Text.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Services;
using Microsoft.AspNetCore.Components;

namespace MediaEngine.Web.Services.Playback;

/// <summary>
/// The player conveniences the Dashboard applies from what the Engine serves (spec player-conveniences): this show's language and subtitle
/// look laid over the profile's own, the auto-skip choice for a kind of segment, and the timing nudge steps.
/// </summary>
public static class PlayerConvenienceRules
{
    /// <summary>One nudge step in seconds (D3).</summary>
    public const double NudgeStepSeconds = 0.1;

    /// <summary>
    /// The language and look settings the player starts this title with: this show's own choice first, then the profile's (D1, D2).
    /// The profile's own object is returned untouched when the show changes nothing, so nothing here can write over the profile.
    /// </summary>
    public static SubtitleLanguageSettingsDto? Effective(SubtitleLanguageSettingsDto? profile, PlaybackConveniencesDto? conveniences)
    {
        if (profile is null || conveniences is null)
        {
            return profile;
        }

        var showLanguages = conveniences.ShowChoiceSaved && conveniences.LanguageSource == PlaybackChoiceSources.Show;
        if (!showLanguages && !conveniences.StyleIsShowOnly)
        {
            return profile;
        }

        var copy = Clone(profile);
        if (showLanguages)
        {
            if (!string.IsNullOrWhiteSpace(conveniences.AudioLanguage))
            {
                copy.AudioLanguage = conveniences.AudioLanguage;
            }

            if (string.Equals(conveniences.SubtitleLanguage, "off", StringComparison.OrdinalIgnoreCase))
            {
                copy.ForcedSubtitlesMode = PlaybackPreferenceValues.Never;
            }
            else if (!string.IsNullOrWhiteSpace(conveniences.SubtitleLanguage))
            {
                copy.DefaultSubtitleLanguage = conveniences.SubtitleLanguage;
                copy.AlternateSubtitleLanguages = [];
                copy.ForcedSubtitlesMode = PlaybackPreferenceValues.Always;
            }
        }

        if (conveniences.StyleIsShowOnly)
        {
            ApplyStyle(copy, conveniences.Style);
        }

        return copy;
    }

    /// <summary>A copy of the settings the player can change without touching the profile's own object.</summary>
    public static SubtitleLanguageSettingsDto Clone(SubtitleLanguageSettingsDto source) =>
        JsonSerializer.Deserialize<SubtitleLanguageSettingsDto>(JsonSerializer.Serialize(source, MediaEngineJson.Web), MediaEngineJson.Web)
        ?? new SubtitleLanguageSettingsDto();

    /// <summary>The look of the settings as the Engine's wire shape.</summary>
    public static SubtitleStyleDto StyleOf(SubtitleLanguageSettingsDto look) => new()
    {
        Size = look.SubtitleSize,
        Color = look.SubtitleColor,
        BackgroundColor = look.SubtitleBackgroundColor,
        BackgroundOpacity = look.SubtitleBackground ? look.SubtitleBackgroundOpacity : 0,
        Position = look.SubtitlePosition,
    };

    public static void ApplyStyle(SubtitleLanguageSettingsDto look, SubtitleStyleDto style)
    {
        look.SubtitleSize = style.Size;
        look.SubtitleColor = style.Color;
        look.SubtitleBackgroundColor = style.BackgroundColor;
        look.SubtitleBackgroundOpacity = style.BackgroundOpacity;
        look.SubtitleBackground = style.BackgroundOpacity > 0;
        look.SubtitlePosition = style.Position;
    }

    /// <summary>The mode the profile chose for one kind of segment (<c>intro</c>, <c>recap</c>, <c>credits</c>, <c>post_credits</c>, <c>commercial</c>); other kinds keep the Skip button.</summary>
    public static string AutoSkipMode(string? segmentKind, AutoSkipModesDto? modes)
    {
        modes ??= new AutoSkipModesDto();
        return segmentKind?.ToLowerInvariant() switch
        {
            "intro" => modes.Intro,
            "recap" => modes.Recap,
            "credits" or "post_credits" => modes.Credits,
            "commercial" => modes.Commercials,
            _ => AutoSkipModes.Ask,
        };
    }

    /// <summary>The nudge after one step earlier (negative) or later (positive), in whole 0.1 second steps and never past the Engine's limit.</summary>
    public static double Nudge(double currentSeconds, int steps) =>
        Math.Clamp(Math.Round(currentSeconds + steps * NudgeStepSeconds, 1, MidpointRounding.AwayFromZero), -120d, 120d);

    /// <summary>"On time", "0.3 seconds later" or "1.2 seconds earlier": the words beside the nudge.</summary>
    public static string NudgeWords(double seconds) => seconds switch
    {
        0 => "On time",
        > 0 => $"{seconds.ToString("0.0", CultureInfo.InvariantCulture)} seconds later",
        _ => $"{Math.Abs(seconds).ToString("0.0", CultureInfo.InvariantCulture)} seconds earlier",
    };
}

/// <summary>One track a person can rename in Audio and subtitles: its kind, the Engine's key for it, the name shown now, and whether that name is the person's own.</summary>
public sealed record TrackRenameTarget(string Kind, string Key, string Current, bool HasCustomName);

/// <summary>A rename asked for in Audio and subtitles; a null or blank name puts the Engine's words back.</summary>
public sealed record TrackRename(string Kind, string Key, string? Name);

/// <summary>Everything the conveniences under the Audio and Subtitles lists draw and do, handed from the player to the panel as one value.</summary>
public sealed class AudioSubtitlesConveniencesState
{
    public bool CanUseForShow { get; init; }
    public bool ShowChoiceSaved { get; init; }
    public bool HasSubtitles { get; init; }
    public double OffsetSeconds { get; init; }
    public bool CanSync { get; init; }
    public string? SyncMessage { get; init; }
    public bool Busy { get; init; }
    public IReadOnlyList<TrackRenameTarget> RenameTargets { get; init; } = [];
    public EventCallback<bool> UseForShowChanged { get; init; }
    public EventCallback<int> OnNudge { get; init; }
    public EventCallback OnResetNudge { get; init; }
    public EventCallback OnSync { get; init; }
    public EventCallback<TrackRename> OnRename { get; init; }
}
