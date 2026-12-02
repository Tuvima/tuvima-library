using System.Text.Json;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.PlayerConveniences;

/// <summary>
/// The player conveniences of one person (spec player-conveniences): the choice per show (D1, D2), the subtitle timing nudge per file (D3),
/// the person's own track names (D6) and the plain track words every client shows. The saved choices live in the person's own rows;
/// nothing here changes a media file or a subtitle file.
/// </summary>
public sealed class PlayerConvenienceService(
    IPlayerConvenienceRepository repository,
    IPlaybackShowResolver shows,
    ISubtitleCueSource cues,
    TimeProvider clock)
{
    /// <summary>The longest nudge either way, in seconds.</summary>
    public const double MaxOffsetSeconds = 120;

    private const int MaxLanguageLength = 40;
    private const int MaxTrackNameLength = 80;
    private const int MaxTrackKeyLength = 200;

    private static readonly string[] Sizes =
    [
        PlaybackPreferenceValues.Small, PlaybackPreferenceValues.Medium, PlaybackPreferenceValues.Large, PlaybackPreferenceValues.ExtraLarge,
    ];

    /// <summary>The show the choices of this file are kept for: the top Work above it (the film itself for a film). Null for a file the Engine cannot place or a Vault file.</summary>
    public Task<Guid?> ResolveShowIdAsync(Guid assetId, CancellationToken ct) => shows.ResolveShowIdAsync(assetId, ct);

    /// <summary>Everything the player needs for this person and this file (D1 to D6).</summary>
    public async Task<PlaybackConveniencesDto> GetAsync(Guid profileId, Guid assetId, UserPlaybackSettingsDto settings, CancellationToken ct)
    {
        var showId = await ResolveShowIdAsync(assetId, ct).ConfigureAwait(false);
        var choice = showId is { } show ? await repository.GetShowChoiceAsync(profileId, show, ct).ConfigureAwait(false) : null;
        var offsetMs = await repository.GetSubtitleOffsetMillisecondsAsync(profileId, assetId, ct).ConfigureAwait(false);
        var names = await repository.ListTrackNamesAsync(profileId, assetId, ct).ConfigureAwait(false);

        var subtitles = settings.Subtitles;
        var hasShowLanguage = choice is { AudioLanguage: not null } or { SubtitleLanguage: not null };
        // D1: this show's choice, then the profile's preference, then the file's own default (null: the player keeps the file's default).
        var audio = choice?.AudioLanguage ?? NullIfBlank(subtitles.AudioLanguage);
        var subtitle = choice?.SubtitleLanguage ?? ProfileSubtitleLanguage(subtitles);
        var source = hasShowLanguage ? PlaybackChoiceSources.Show
            : audio is not null || subtitle is not null ? PlaybackChoiceSources.Profile
            : PlaybackChoiceSources.File;
        var showStyle = ReadStyle(choice?.StyleJson);

        return new PlaybackConveniencesDto
        {
            AssetId = assetId,
            ShowId = showId,
            AudioLanguage = audio,
            SubtitleLanguage = subtitle,
            LanguageSource = source,
            ShowChoiceSaved = choice is not null,
            Style = showStyle ?? StyleOf(subtitles),
            StyleIsShowOnly = showStyle is not null,
            SubtitleOffsetSeconds = offsetMs / 1000d,
            AutoSkip = PlayerConvenienceOptionCatalog.ModesOf(settings.Watching),
            TrackNames = [.. names.Select(name => new TrackNameDto { Kind = name.Kind, Key = name.Key, Name = name.Name })],
        };
    }

    /// <summary>"Use for this show": saves the languages (and optionally a look for this show only). Returns the saved choice, or the reason it was refused.</summary>
    public async Task<(ShowPlaybackChoiceDto? Saved, string? Problem)> SaveShowChoiceAsync(
        Guid profileId, Guid assetId, SaveShowPlaybackChoiceRequest request, CancellationToken ct)
    {
        var audio = CleanLanguage(request.AudioLanguage, allowOff: false);
        var subtitle = CleanLanguage(request.SubtitleLanguage, allowOff: true);
        if (request.AudioLanguage is { Length: > 0 } && audio is null || request.SubtitleLanguage is { Length: > 0 } && subtitle is null)
        {
            return (null, "That language is not one the Library can use.");
        }

        string? styleJson = null;
        if (request.Style is { } style)
        {
            if (CleanStyle(style) is not { } cleaned)
            {
                return (null, "That subtitle look is not one the player offers.");
            }

            styleJson = JsonSerializer.Serialize(cleaned, MediaEngineJson.Web);
        }

        if (audio is null && subtitle is null && styleJson is null)
        {
            return (null, "Choose a language or a subtitle look to use for this show.");
        }

        if (await ResolveShowIdAsync(assetId, ct).ConfigureAwait(false) is not { } showId)
        {
            return (null, "This title has no show to keep a choice for.");
        }

        await repository.SaveShowChoiceAsync(profileId, new ShowPlaybackChoice(showId, audio, subtitle, styleJson), clock.GetUtcNow(), ct).ConfigureAwait(false);
        return (new ShowPlaybackChoiceDto { ShowId = showId, AudioLanguage = audio, SubtitleLanguage = subtitle, Style = ReadStyle(styleJson) }, null);
    }

    /// <summary>Puts this show back to the profile's own choices. False when the show had none (or the file has no show).</summary>
    public async Task<bool> ClearShowChoiceAsync(Guid profileId, Guid assetId, CancellationToken ct) =>
        await ResolveShowIdAsync(assetId, ct).ConfigureAwait(false) is { } showId
        && await repository.ClearShowChoiceAsync(profileId, showId, ct).ConfigureAwait(false);

    /// <summary>The subtitle text with this person's nudge for the file applied (D3); the text as it is when there is no nudge. The subtitle file itself is never changed.</summary>
    public async Task<string> ApplySubtitleOffsetAsync(Guid? profileId, Guid assetId, string subtitleText, CancellationToken ct)
    {
        if (profileId is not { } profile || profile == Guid.Empty)
        {
            return subtitleText;
        }

        var milliseconds = await repository.GetSubtitleOffsetMillisecondsAsync(profile, assetId, ct).ConfigureAwait(false);
        return milliseconds == 0 ? subtitleText : SubtitleCueReader.Shift(subtitleText, milliseconds / 1000d);
    }

    /// <summary>Saves the timing nudge of one file. The value is rounded to 0.1 second; outside the allowed range is refused.</summary>
    public async Task<(SubtitleOffsetDto? Saved, string? Problem)> SetSubtitleOffsetAsync(Guid profileId, Guid assetId, double seconds, CancellationToken ct)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || Math.Abs(seconds) > MaxOffsetSeconds)
        {
            return (null, $"The nudge must be between -{MaxOffsetSeconds:0} and {MaxOffsetSeconds:0} seconds.");
        }

        var milliseconds = (int)Math.Round(seconds * 10, MidpointRounding.AwayFromZero) * 100;
        await repository.SaveSubtitleOffsetMillisecondsAsync(profileId, assetId, milliseconds, clock.GetUtcNow(), ct).ConfigureAwait(false);
        return (new SubtitleOffsetDto { AssetId = assetId, OffsetSeconds = milliseconds / 1000d }, null);
    }

    /// <summary>Renames one track on one title for this person; a blank name puts the Engine's words back. Returns the reason when refused.</summary>
    public async Task<string?> SetTrackNameAsync(Guid profileId, Guid assetId, SetTrackNameRequest request, CancellationToken ct)
    {
        if (request.Kind is not (PlaybackTrackKinds.Audio or PlaybackTrackKinds.Subtitle))
        {
            return "Tracks are audio or subtitle tracks.";
        }

        var key = request.Key?.Trim() ?? string.Empty;
        if (key.Length is 0 or > MaxTrackKeyLength || !IsTrackKey(key, request.Kind))
        {
            return "That is not a track of this title.";
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length > MaxTrackNameLength)
        {
            return $"A track name can be at most {MaxTrackNameLength} characters.";
        }

        await repository.SaveTrackNameAsync(profileId, assetId, new TrackNameOverride(request.Kind, key, name), clock.GetUtcNow(), ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Lines one subtitle up against a second one (D3) and, when they clearly agree, saves the result as this file's nudge. When they do not,
    /// nothing is saved and the answer says so plainly.
    /// </summary>
    public async Task<SubtitleSyncResultDto> SyncSubtitleAsync(Guid profileId, Guid assetId, SubtitleSyncRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Track) || string.IsNullOrWhiteSpace(request.ReferenceTrack)
            || string.Equals(request.Track, request.ReferenceTrack, StringComparison.OrdinalIgnoreCase))
        {
            return new SubtitleSyncResultDto { Message = "Can't sync automatically, use the nudge. Choose a second subtitle to compare with." };
        }

        var target = await cues.ReadStartsAsync(assetId, request.Track, ct).ConfigureAwait(false);
        var reference = await cues.ReadStartsAsync(assetId, request.ReferenceTrack, ct).ConfigureAwait(false);
        if (target is null || reference is null)
        {
            return new SubtitleSyncResultDto { Message = "Can't sync automatically, use the nudge. One of the subtitles could not be read." };
        }

        var estimate = SubtitleSyncEstimator.Estimate(target, reference);
        if (!estimate.Synced)
        {
            return estimate;
        }

        await SetSubtitleOffsetAsync(profileId, assetId, estimate.OffsetSeconds, ct).ConfigureAwait(false);
        return estimate;
    }

    /// <summary>
    /// Gives every track of a manifest its key and plain words, and the person's own name when they gave one (D6). The picture, the delivery
    /// and everything else in the manifest are left as they are.
    /// </summary>
    public async Task<PlaybackManifestDto> DecorateAsync(PlaybackManifestDto manifest, Guid? profileId, CancellationToken ct)
    {
        IReadOnlyList<TrackNameOverride> names = profileId is { } profile && profile != Guid.Empty
            ? await repository.ListTrackNamesAsync(profile, manifest.AssetId, ct).ConfigureAwait(false)
            : [];
        string? Custom(string kind, string key) => names.FirstOrDefault(name => name.Kind == kind && name.Key == key)?.Name;

        var audio = manifest.AudioTracks.Select((track, ordinal) =>
        {
            var key = track.Key ?? (track.IsExternal ? $"x:{track.DisplayName}" : $"a:{track.Index}");
            return track with
            {
                Key = key,
                PlainName = AudioPlainName(track, ordinal),
                CustomName = Custom(PlaybackTrackKinds.Audio, key),
            };
        }).ToList();
        var subtitles = manifest.SubtitleTracks.Select((track, ordinal) =>
        {
            var key = track.Key ?? (track.StreamIndex is { } stream ? $"s:{stream}" : $"t:{track.Language}");
            return track with
            {
                Key = key,
                PlainName = TrackNaming.SubtitleName(track.Language, track.IsForced, track.IsHearingImpaired, track.IsPicture, ordinal),
                CustomName = Custom(PlaybackTrackKinds.Subtitle, key),
            };
        }).ToList();
        return manifest with { AudioTracks = audio, SubtitleTracks = subtitles };
    }

    private static string AudioPlainName(PlaybackTrackDto track, int ordinal) =>
        TrackNaming.AudioName(track.Language, track.Channels, track.Role, track.IsExternal, ordinal);

    private static bool IsTrackKey(string key, string kind) => kind == PlaybackTrackKinds.Audio
        ? key.StartsWith("a:", StringComparison.Ordinal) || key.StartsWith("x:", StringComparison.Ordinal)
        : key.StartsWith("s:", StringComparison.Ordinal) || key.StartsWith("t:", StringComparison.Ordinal);

    private static string? ProfileSubtitleLanguage(SubtitleLanguageSettingsDto subtitles) =>
        string.Equals(subtitles.ForcedSubtitlesMode, PlaybackPreferenceValues.Never, StringComparison.OrdinalIgnoreCase)
            ? "off"
            : NullIfBlank(subtitles.DefaultSubtitleLanguage);

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A language the person picked, as the plain English name when the Engine knows the code; null when it is blank or not a language.</summary>
    private static string? CleanLanguage(string? value, bool allowOff)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLanguageLength)
        {
            return null;
        }

        if (allowOff && trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            return "off";
        }

        return TrackNaming.KnownLanguageName(trimmed) ?? (trimmed.All(char.IsLetter) && trimmed.Length > 3 ? TrackNaming.LanguageName(trimmed) : null);
    }

    private static SubtitleStyleDto StyleOf(SubtitleLanguageSettingsDto settings) => new()
    {
        Size = settings.SubtitleSize,
        Color = settings.SubtitleColor,
        BackgroundColor = settings.SubtitleBackgroundColor,
        BackgroundOpacity = settings.SubtitleBackground ? settings.SubtitleBackgroundOpacity : 0,
        Position = settings.SubtitlePosition,
    };

    private static SubtitleStyleDto? CleanStyle(SubtitleStyleDto style)
    {
        var size = Sizes.FirstOrDefault(known => known.Equals(style.Size, StringComparison.OrdinalIgnoreCase));
        var color = PlaybackPreferenceValues.SubtitleColors.FirstOrDefault(known => known.Equals(style.Color, StringComparison.OrdinalIgnoreCase));
        var background = PlaybackPreferenceValues.SubtitleColors.FirstOrDefault(known => known.Equals(style.BackgroundColor, StringComparison.OrdinalIgnoreCase));
        var position = new[] { PlaybackPreferenceValues.Bottom, PlaybackPreferenceValues.Top }
            .FirstOrDefault(known => known.Equals(style.Position, StringComparison.OrdinalIgnoreCase));
        if (size is null || color is null || background is null || position is null || style.BackgroundOpacity is < 0 or > 100)
        {
            return null;
        }

        return new SubtitleStyleDto { Size = size, Color = color, BackgroundColor = background, BackgroundOpacity = style.BackgroundOpacity, Position = position };
    }

    private static SubtitleStyleDto? ReadStyle(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SubtitleStyleDto>(json, MediaEngineJson.Web) is { } style ? CleanStyle(style) : null;
        }
        catch (JsonException)
        {
            // A saved look that cannot be read is ignored: the profile's own look is used instead.
            return null;
        }
    }
}
