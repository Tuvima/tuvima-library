using System.Text.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Application.Playback;

public sealed class UserPlaybackSettingsService : IUserPlaybackSettingsService
{
    // WriteIndented = false is the JsonSerializerOptions default, so the previous
    // `new(JsonSerializerDefaults.Web) { WriteIndented = false }` local instance was
    // functionally identical to plain Web defaults.
    private static readonly JsonSerializerOptions JsonOptions = MediaEngineJson.Web;

    private static readonly HashSet<int> WatchingSkipBackValues = [5, 10, 15, 30];
    private static readonly HashSet<int> WatchingSkipForwardValues = [10, 15, 30, 60];
    private static readonly HashSet<string> AutoSkipValues = BuildSet(AutoSkipModes.Off, AutoSkipModes.Ask, AutoSkipModes.Auto);
    private static readonly HashSet<int> ListeningSkipBackValues = [10, 15, 30];
    private static readonly HashSet<int> ListeningSkipForwardValues = [15, 30, 60];
    private static readonly HashSet<int> ListeningResumeRewindValues = [0, 5, 10, 15, 30];
    private static readonly HashSet<int> SyncFrequencyValues = [5, 15, 30, 60];
    private static readonly int[] DefaultSleepTimerOptionsMinutes = [5, 10, 15, 30, 45, 60];
    private static readonly HashSet<string> VideoQualityValues = BuildSet(
        PlaybackPreferenceValues.Auto,
        PlaybackPreferenceValues.Original,
        PlaybackPreferenceValues.High,
        PlaybackPreferenceValues.Balanced,
        PlaybackPreferenceValues.DataSaver);
    private static readonly HashSet<string> SleepTimerValues = BuildSet(
        PlaybackPreferenceValues.Off,
        "5",
        "10",
        "15",
        "30",
        "45",
        "60",
        PlaybackPreferenceValues.EndOfChapter,
        PlaybackPreferenceValues.EndOfEpisode);
    private static readonly HashSet<string> SpoilerLevelValues = BuildSet(
        SpoilerLevels.Strict,
        SpoilerLevels.UpToProgress,
        SpoilerLevels.Everything);
    private static readonly HashSet<string> OutputValues = BuildSet(
        PlaybackPreferenceValues.Auto,
        PlaybackPreferenceValues.Headphones,
        PlaybackPreferenceValues.Speakers,
        PlaybackPreferenceValues.Bluetooth);
    private static readonly HashSet<string> ReadingModeValues = BuildSet(
        PlaybackPreferenceValues.Paginated,
        PlaybackPreferenceValues.Scroll);
    private static readonly HashSet<string> LineSpacingValues = BuildSet(
        PlaybackPreferenceValues.Compact,
        PlaybackPreferenceValues.Comfortable,
        PlaybackPreferenceValues.Spacious);
    private static readonly HashSet<string> MarginValues = BuildSet(
        PlaybackPreferenceValues.Narrow,
        PlaybackPreferenceValues.Medium,
        PlaybackPreferenceValues.Wide);
    private static readonly HashSet<string> ReadingThemeValues = BuildSet(
        ReadingPreferenceValues.ThemeLight,
        ReadingPreferenceValues.ThemeSepia,
        ReadingPreferenceValues.ThemeDark,
        ReadingPreferenceValues.ThemeSystem);
    private static readonly HashSet<string> ReadingFontValues = BuildSet(
        ReadingPreferenceValues.FontBook,
        ReadingPreferenceValues.FontSerif,
        ReadingPreferenceValues.FontSans);
    private static readonly HashSet<string> ReadingPageWidthValues = BuildSet(
        ReadingPreferenceValues.PageWidthNarrow,
        ReadingPreferenceValues.PageWidthStandard,
        ReadingPreferenceValues.PageWidthWide);
    private static readonly HashSet<string> ComicModeValues = BuildSet(
        PlaybackPreferenceValues.Page,
        PlaybackPreferenceValues.Webtoon,
        PlaybackPreferenceValues.DoublePage,
        PlaybackPreferenceValues.FitWidth);
    private static readonly HashSet<string> ForcedSubtitleValues = BuildSet(
        PlaybackPreferenceValues.Auto,
        PlaybackPreferenceValues.Always,
        PlaybackPreferenceValues.Never,
        PlaybackPreferenceValues.ForeignAudioOnly);
    private static readonly HashSet<string> SubtitleSizeValues = BuildSet(
        PlaybackPreferenceValues.Small,
        PlaybackPreferenceValues.Medium,
        PlaybackPreferenceValues.Large,
        PlaybackPreferenceValues.ExtraLarge);
    private static readonly HashSet<string> SubtitlePositionValues = BuildSet(
        PlaybackPreferenceValues.Bottom,
        PlaybackPreferenceValues.Top);
    private static readonly HashSet<string> SubtitleStyleValues = BuildSet(
        PlaybackPreferenceValues.Clean,
        PlaybackPreferenceValues.HighContrast,
        PlaybackPreferenceValues.Shadowed);

    private static readonly HashSet<string> SubtitleFontValues = BuildSet(
        PlaybackPreferenceValues.FontDefault,
        PlaybackPreferenceValues.FontSerif,
        PlaybackPreferenceValues.FontMono);
    private static readonly HashSet<string> SubtitleColorValues = BuildSet([.. PlaybackPreferenceValues.SubtitleColors]);
    private static readonly HashSet<string> BookmarkFilterValues = BuildSet(
        PlaybackPreferenceValues.All,
        PlaybackPreferenceValues.Mine,
        PlaybackPreferenceValues.Global,
        PlaybackPreferenceValues.Everyones);

    private readonly IDatabaseConnection _db;
    private readonly IProfileRepository _profiles;

    public UserPlaybackSettingsService(IDatabaseConnection db, IProfileRepository profiles)
    {
        _db = db;
        _profiles = profiles;
    }

    public async Task<UserPlaybackSettingsDto> GetAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var child = await IsChildAsync(profileId, ct);

        using var conn = _db.CreateConnection();
        return ReadStored(conn, null, profileId, child);
    }

    // The stored settings, or the defaults when none are saved. Shared by the plain read and the merging writes.
    private static UserPlaybackSettingsDto ReadStored(SqliteConnection conn, SqliteTransaction? tx, Guid profileId, bool child)
    {
        var row = UserPlaybackSettingsStoreRepository.QuerySettings(conn, tx, profileId);

        if (row is null)
        {
            var defaults = UserPlaybackSettingsDto.CreateDefaults(profileId);
            if (child)
            {
                defaults.General.SpoilerLevel = SpoilerLevels.Strict;
            }

            return defaults;
        }

        UserPlaybackSettingsDto settings;
        try
        {
            settings = JsonSerializer.Deserialize<UserPlaybackSettingsDto>(row.SettingsJson, JsonOptions)
                ?? UserPlaybackSettingsDto.CreateDefaults(profileId);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                "Saved playback settings contain retired or unknown context-sidebar fields and cannot be read until the obsolete preference entry is removed.", ex);
        }
        settings.ProfileId = profileId;
        settings.UpdatedAt = DateTimeOffset.TryParse(row.UpdatedAt, out var updatedAt)
            ? updatedAt
            : DateTimeOffset.UtcNow;
        return settings;
    }

    public Task<UserPlaybackSettingsDto> GetOrCreateDefaultsAsync(Guid profileId, CancellationToken ct = default) =>
        GetAsync(profileId, ct);

    public async Task<UserPlaybackSettingsDto> UpdateAsync(
        Guid profileId,
        UserPlaybackSettingsDto settings,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(settings);
        var child = await IsChildAsync(profileId, ct);

        if (settings.ProfileId != Guid.Empty && settings.ProfileId != profileId)
        {
            throw new ArgumentException("ProfileId must match the route profile id.", nameof(settings));
        }

        var normalized = Normalize(settings, profileId);
        // The spoiler level changes only through the person's own action (SetSpoilerLevelAsync); a bulk save, even by an
        // administrator of the household, keeps what is stored. The stored level is read and the row written in one write
        // transaction, so a level chosen a moment ago can never be put back by a save that read the old one.
        return await _db.ExecuteWriteAsync((conn, tx, _) =>
        {
            var stored = ReadStored(conn, tx, profileId, child);
            normalized.General.SpoilerLevel = stored.General.SpoilerLevel;
            normalized.General.ShowVaultInNavigation = stored.General.ShowVaultInNavigation;
            Validate(normalized);
            return Save(conn, tx, normalized, profileId);
        }, ct);
    }

    public async Task<SpoilerLevel> GetSpoilerLevelAsync(Guid profileId, CancellationToken ct = default) =>
        SpoilerLevels.Parse((await GetAsync(profileId, ct)).General.SpoilerLevel);

    public async Task<SpoilerLevel> SetSpoilerLevelAsync(Guid profileId, string level, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!SpoilerLevels.IsValid(level))
        {
            throw new ArgumentException(
                $"Spoiler level must be '{SpoilerLevels.Strict}', '{SpoilerLevels.UpToProgress}' or '{SpoilerLevels.Everything}'.", nameof(level));
        }

        var child = await IsChildAsync(profileId, ct);
        var chosen = SpoilerLevels.Parse(level);
        // Merged onto the latest stored settings inside one write transaction, so a concurrent bulk save is not overwritten.
        await _db.ExecuteWriteAsync((conn, tx, _) =>
        {
            var settings = Normalize(ReadStored(conn, tx, profileId, child), profileId);
            settings.General.SpoilerLevel = SpoilerLevels.ToWire(chosen);
            Validate(settings);
            Save(conn, tx, settings, profileId);
        }, ct);
        return chosen;
    }

    public async Task<bool> GetShowVaultInNavigationAsync(Guid profileId, CancellationToken ct = default) =>
        (await GetAsync(profileId, ct)).General.ShowVaultInNavigation;

    public async Task SetShowVaultInNavigationAsync(Guid profileId, bool show, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var child = await IsChildAsync(profileId, ct);
        // Merged onto the latest stored settings inside one write transaction, so a concurrent bulk save is not overwritten.
        await _db.ExecuteWriteAsync((conn, tx, _) =>
        {
            var settings = Normalize(ReadStored(conn, tx, profileId, child), profileId);
            settings.General.ShowVaultInNavigation = show;
            Validate(settings);
            Save(conn, tx, settings, profileId);
        }, ct);
    }

    private static UserPlaybackSettingsDto Save(SqliteConnection conn, SqliteTransaction tx, UserPlaybackSettingsDto normalized, Guid profileId)
    {
        normalized.UpdatedAt = DateTimeOffset.UtcNow;
        var json = JsonSerializer.Serialize(normalized, JsonOptions);

        UserPlaybackSettingsStoreRepository.UpsertSettings(conn, tx, profileId, json, normalized.UpdatedAt.ToString("O"));

        return normalized;
    }

    private async Task<bool> IsChildAsync(Guid profileId, CancellationToken ct)
    {
        if (profileId == Guid.Empty)
        {
            throw new ArgumentException("ProfileId is required.", nameof(profileId));
        }

        var profile = await _profiles.GetByIdAsync(profileId, ct);
        if (profile is null)
        {
            throw new KeyNotFoundException($"Profile '{profileId}' was not found.");
        }
        return profile.IsKidsProfile;
    }

    /// <summary>Cyan (the old fourth colour) is now Teal; a blank value falls back to the default so older saved profiles keep loading.</summary>
    private static string NormalizeSubtitleColor(string? value, string fallback = PlaybackPreferenceValues.ColorWhite)
    {
        var token = NormalizeToken(value);
        if (token.Length == 0)
        {
            return fallback;
        }

        return string.Equals(token, "Cyan", StringComparison.OrdinalIgnoreCase) ? PlaybackPreferenceValues.ColorTeal : token;
    }

    private static UserPlaybackSettingsDto Normalize(UserPlaybackSettingsDto settings, Guid profileId)
    {
        settings.ProfileId = profileId;
        settings.General ??= new PlaybackGeneralSettingsDto();
        settings.Watching ??= new WatchingSettingsDto();
        settings.Listening ??= new ListeningSettingsDto();
        settings.Reading ??= new ReadingSettingsDto();
        settings.Subtitles ??= new SubtitleLanguageSettingsDto();
        settings.ContextSidebars ??= new Dictionary<string, ContextSidebarLayoutDto>(StringComparer.OrdinalIgnoreCase);
        settings.ContextSidebars = settings.ContextSidebars
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Key) && entry.Key.Length <= 64 && entry.Value is not null)
            .Take(12)
            .ToDictionary(entry => entry.Key.Trim().ToLowerInvariant(), entry => NormalizeSidebar(entry.Value), StringComparer.OrdinalIgnoreCase);

        RequirePlaybackRate(settings.Watching.DefaultPlaybackSpeed, nameof(settings.Watching.DefaultPlaybackSpeed));
        RequirePlaybackRate(settings.Listening.AudiobookDefaultSpeed, nameof(settings.Listening.AudiobookDefaultSpeed));
        settings.Listening.AudiobookScanRates ??= [2d, 4d, 8d, 16d];
        settings.Listening.AudiobookScanRates = settings.Listening.AudiobookScanRates
            .Where(rate => rate is >= 1d and <= 32d)
            .Select(rate => Math.Round(rate, 2))
            .Distinct()
            .Order()
            .ToList();
        if (settings.Listening.AudiobookScanRates.Count == 0)
        {
            settings.Listening.AudiobookScanRates = [2d, 4d, 8d, 16d];
        }
        settings.Listening.SleepTimerOptionsMinutes ??= [.. DefaultSleepTimerOptionsMinutes];
        settings.Listening.SleepTimerOptionsMinutes = settings.Listening.SleepTimerOptionsMinutes
            .Where(minutes => minutes is >= 1 and <= 240)
            .Distinct()
            .Order()
            .ToList();
        if (settings.Listening.SleepTimerOptionsMinutes.Count == 0)
        {
            settings.Listening.SleepTimerOptionsMinutes = [.. DefaultSleepTimerOptionsMinutes];
        }
        settings.Listening.AudiobookHistoryLimit = Math.Clamp(settings.Listening.AudiobookHistoryLimit, 1, 50);
        settings.Listening.AudiobookResumeRegressionGuardSeconds = Math.Clamp(settings.Listening.AudiobookResumeRegressionGuardSeconds, 0, 3600);
        settings.Listening.AudiobookNearStartGuardSeconds = Math.Clamp(settings.Listening.AudiobookNearStartGuardSeconds, 0, 300);
        settings.Listening.AudiobookHistoryActiveSegmentGapSeconds = Math.Clamp(settings.Listening.AudiobookHistoryActiveSegmentGapSeconds, 5, 300);
        settings.Listening.AudiobookHistoryPositionJumpToleranceSeconds = Math.Clamp(settings.Listening.AudiobookHistoryPositionJumpToleranceSeconds, 1, 120);
        settings.Watching.PreferredVideoQuality = NormalizeToken(settings.Watching.PreferredVideoQuality);
        settings.Watching.MobileDataVideoQuality = NormalizeToken(settings.Watching.MobileDataVideoQuality);
        settings.Watching.AutoSkipIntro = NormalizeToken(settings.Watching.AutoSkipIntro).ToLowerInvariant();
        settings.Watching.AutoSkipCredits = NormalizeToken(settings.Watching.AutoSkipCredits).ToLowerInvariant();
        settings.Watching.AutoSkipRecap = NormalizeToken(settings.Watching.AutoSkipRecap).ToLowerInvariant();
        settings.Watching.AutoSkipCommercials = NormalizeToken(settings.Watching.AutoSkipCommercials).ToLowerInvariant();
        settings.Listening.DefaultSleepTimer = NormalizeToken(settings.Listening.DefaultSleepTimer);
        settings.Listening.OutputPreference = NormalizeToken(settings.Listening.OutputPreference);
        settings.Listening.SongTableColumns = CleanSongTableColumns(settings.Listening.SongTableColumns);
        settings.Reading.ReadingMode = NormalizeToken(settings.Reading.ReadingMode);
        settings.Reading.LineSpacing = NormalizeToken(settings.Reading.LineSpacing);
        settings.Reading.Margins = NormalizeToken(settings.Reading.Margins);
        settings.Reading.DefaultComicMode = NormalizeToken(settings.Reading.DefaultComicMode);
        settings.Reading.Theme = NormalizeToken(settings.Reading.Theme).ToLowerInvariant();
        settings.Reading.Font = NormalizeToken(settings.Reading.Font).ToLowerInvariant();
        settings.Reading.PageWidth = NormalizeToken(settings.Reading.PageWidth).ToLowerInvariant();
        settings.Reading.FontSizePx = Math.Clamp(settings.Reading.FontSizePx, ReadingPreferenceValues.MinFontSizePx, ReadingPreferenceValues.MaxFontSizePx);
        settings.Reading.PageFit = OneOf(settings.Reading.PageFit, ReadingPreferenceValues.PageFitPage, ReadingPreferenceValues.PageFitPage, ReadingPreferenceValues.PageFitWidth);
        settings.Reading.PageBackground = OneOf(settings.Reading.PageBackground, ReadingPreferenceValues.PageBackgroundBlack, ReadingPreferenceValues.PageBackgroundBlack, ReadingPreferenceValues.PageBackgroundDark, ReadingPreferenceValues.PageBackgroundLight);
        settings.Reading.PageLayouts = CleanChoices(settings.Reading.PageLayouts, ReadingPreferenceValues.LayoutAuto, ReadingPreferenceValues.LayoutOne, ReadingPreferenceValues.LayoutTwo, ReadingPreferenceValues.LayoutScroll);
        settings.Reading.ComicDirections = CleanChoices(settings.Reading.ComicDirections, ReadingPreferenceValues.DirectionLtr, ReadingPreferenceValues.DirectionRtl);
        settings.Reading.LineHeight = Math.Clamp(settings.Reading.LineHeight, ReadingPreferenceValues.MinLineHeight, ReadingPreferenceValues.MaxLineHeight);
        settings.Subtitles.ForcedSubtitlesMode = NormalizeToken(settings.Subtitles.ForcedSubtitlesMode);
        settings.Subtitles.SubtitleSize = NormalizeToken(settings.Subtitles.SubtitleSize);
        settings.Subtitles.SubtitlePosition = NormalizeToken(settings.Subtitles.SubtitlePosition);
        settings.Subtitles.SubtitleStyle = NormalizeToken(settings.Subtitles.SubtitleStyle);
        settings.Subtitles.SubtitleFont = NormalizeToken(settings.Subtitles.SubtitleFont);
        settings.Subtitles.SubtitleColor = NormalizeSubtitleColor(settings.Subtitles.SubtitleColor);
        settings.Subtitles.SubtitleBackgroundColor = NormalizeSubtitleColor(settings.Subtitles.SubtitleBackgroundColor, PlaybackPreferenceValues.ColorBlack);
        settings.Subtitles.SubtitleTextOpacity = Math.Clamp(settings.Subtitles.SubtitleTextOpacity, PlaybackPreferenceValues.MinTextOpacity, 100);
        settings.Subtitles.SubtitleBackgroundOpacity = Math.Clamp(settings.Subtitles.SubtitleBackgroundOpacity, 0, 100);
        settings.General.BookmarkFilter = NormalizeToken(settings.General.BookmarkFilter);
        settings.Subtitles.DefaultSubtitleLanguage = NormalizeLanguage(settings.Subtitles.DefaultSubtitleLanguage);
        settings.Subtitles.AudioLanguage = NormalizeLanguage(settings.Subtitles.AudioLanguage);
        settings.Subtitles.AlternateSubtitleLanguages = NormalizeAlternates(settings.Subtitles.AlternateSubtitleLanguages, settings.Subtitles.DefaultSubtitleLanguage);
        settings.Subtitles.LyricsLanguage = settings.Subtitles.LyricsLanguage?.Trim() ?? string.Empty;
        return settings;
    }

    private static ContextSidebarLayoutDto NormalizeSidebar(ContextSidebarLayoutDto layout)
    {
        layout.Width = Math.Clamp(layout.Width, 320, 480);
        layout.ActivePanelKey = string.IsNullOrWhiteSpace(layout.ActivePanelKey)
            ? null
            : layout.ActivePanelKey.Trim().ToLowerInvariant();
        return layout;
    }

    private static void Validate(UserPlaybackSettingsDto settings)
    {
        RequireRange(settings.General.MinimumProgressToTrackPercent, 1, 25, nameof(settings.General.MinimumProgressToTrackPercent));
        RequireRange(settings.General.MarkCompleteThresholdPercent, 50, 100, nameof(settings.General.MarkCompleteThresholdPercent));
        RequireRange(settings.Reading.FontSizePercent, 80, 160, nameof(settings.Reading.FontSizePercent));
        RequirePlaybackRate(settings.Watching.DefaultPlaybackSpeed, nameof(settings.Watching.DefaultPlaybackSpeed));
        RequirePlaybackRate(settings.Listening.AudiobookDefaultSpeed, nameof(settings.Listening.AudiobookDefaultSpeed));
        RequireRange(settings.Listening.AudiobookListenQualificationSeconds, 15, 300, nameof(settings.Listening.AudiobookListenQualificationSeconds));
        RequireRange(settings.Listening.AudiobookHistoryLimit, 1, 50, nameof(settings.Listening.AudiobookHistoryLimit));
        RequireRange(settings.Listening.AudiobookResumeRegressionGuardSeconds, 0, 3600, nameof(settings.Listening.AudiobookResumeRegressionGuardSeconds));
        RequireRange(settings.Listening.AudiobookNearStartGuardSeconds, 0, 300, nameof(settings.Listening.AudiobookNearStartGuardSeconds));
        RequireRange(settings.Listening.AudiobookHistoryActiveSegmentGapSeconds, 5, 300, nameof(settings.Listening.AudiobookHistoryActiveSegmentGapSeconds));
        RequireRange(settings.Listening.AudiobookHistoryPositionJumpToleranceSeconds, 1, 120, nameof(settings.Listening.AudiobookHistoryPositionJumpToleranceSeconds));
        foreach (var minutes in settings.Listening.SleepTimerOptionsMinutes)
        {
            RequireRange(minutes, 1, 240, $"{nameof(settings.Listening.SleepTimerOptionsMinutes)}[]");
        }

        RequireAllowed(settings.Watching.SkipBackSeconds, WatchingSkipBackValues, nameof(settings.Watching.SkipBackSeconds));
        RequireAllowed(settings.Watching.SkipForwardSeconds, WatchingSkipForwardValues, nameof(settings.Watching.SkipForwardSeconds));
        RequireAllowed(settings.Listening.SkipBackSeconds, ListeningSkipBackValues, nameof(settings.Listening.SkipBackSeconds));
        RequireAllowed(settings.Listening.SkipForwardSeconds, ListeningSkipForwardValues, nameof(settings.Listening.SkipForwardSeconds));
        RequireAllowed(settings.Listening.ResumeRewindSeconds, ListeningResumeRewindValues, nameof(settings.Listening.ResumeRewindSeconds));
        RequireAllowed(settings.General.SyncFrequencyMinutes, SyncFrequencyValues, nameof(settings.General.SyncFrequencyMinutes));
        RequireAllowed(settings.Watching.PreferredVideoQuality, VideoQualityValues, nameof(settings.Watching.PreferredVideoQuality));
        RequireAllowed(settings.Watching.MobileDataVideoQuality, VideoQualityValues, nameof(settings.Watching.MobileDataVideoQuality));
        RequireAllowed(settings.Watching.AutoSkipIntro, AutoSkipValues, nameof(settings.Watching.AutoSkipIntro));
        RequireAllowed(settings.Watching.AutoSkipCredits, AutoSkipValues, nameof(settings.Watching.AutoSkipCredits));
        RequireAllowed(settings.Watching.AutoSkipRecap, AutoSkipValues, nameof(settings.Watching.AutoSkipRecap));
        RequireAllowed(settings.Watching.AutoSkipCommercials, AutoSkipValues, nameof(settings.Watching.AutoSkipCommercials));
        RequireAllowed(settings.Listening.DefaultSleepTimer, SleepTimerValues, nameof(settings.Listening.DefaultSleepTimer));
        RequireAllowed(settings.General.SpoilerLevel, SpoilerLevelValues, nameof(settings.General.SpoilerLevel));
        RequireAllowed(settings.Listening.OutputPreference, OutputValues, nameof(settings.Listening.OutputPreference));
        RequireAllowed(settings.Reading.ReadingMode, ReadingModeValues, nameof(settings.Reading.ReadingMode));
        RequireAllowed(settings.Reading.LineSpacing, LineSpacingValues, nameof(settings.Reading.LineSpacing));
        RequireAllowed(settings.Reading.Margins, MarginValues, nameof(settings.Reading.Margins));
        RequireAllowed(settings.Reading.DefaultComicMode, ComicModeValues, nameof(settings.Reading.DefaultComicMode));
        RequireAllowed(settings.Reading.Theme, ReadingThemeValues, nameof(settings.Reading.Theme));
        RequireAllowed(settings.Reading.Font, ReadingFontValues, nameof(settings.Reading.Font));
        RequireAllowed(settings.Reading.PageWidth, ReadingPageWidthValues, nameof(settings.Reading.PageWidth));
        RequireAllowed(settings.Subtitles.ForcedSubtitlesMode, ForcedSubtitleValues, nameof(settings.Subtitles.ForcedSubtitlesMode));
        RequireAllowed(settings.Subtitles.SubtitleSize, SubtitleSizeValues, nameof(settings.Subtitles.SubtitleSize));
        RequireAllowed(settings.Subtitles.SubtitlePosition, SubtitlePositionValues, nameof(settings.Subtitles.SubtitlePosition));
        RequireAllowed(settings.Subtitles.SubtitleStyle, SubtitleStyleValues, nameof(settings.Subtitles.SubtitleStyle));
        RequireAllowed(settings.Subtitles.SubtitleFont, SubtitleFontValues, nameof(settings.Subtitles.SubtitleFont));
        RequireAllowed(settings.Subtitles.SubtitleColor, SubtitleColorValues, nameof(settings.Subtitles.SubtitleColor));
        RequireAllowed(settings.Subtitles.SubtitleBackgroundColor, SubtitleColorValues, nameof(settings.Subtitles.SubtitleBackgroundColor));
        RequireAllowed(settings.General.BookmarkFilter, BookmarkFilterValues, nameof(settings.General.BookmarkFilter));

        if (settings.Listening.MusicCrossfade)
        {
            RequireRange(settings.Listening.CrossfadeSeconds, 1, 15, nameof(settings.Listening.CrossfadeSeconds));
        }
    }

    private static void RequirePlaybackRate(decimal rate, string name)
    {
        if (!PlaybackRatePolicy.IsValid((double)rate))
        {
            throw new ArgumentOutOfRangeException(name, rate,
                $"Playback speed must be finite and between {PlaybackRatePolicy.Minimum} and {PlaybackRatePolicy.Maximum}.");
        }
    }

    private static void RequireRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be between {min} and {max}.");
        }
    }

    private static void RequireRange(decimal value, decimal min, decimal max, string name)
    {
        if (value < min || value > max)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} must be between {min:0.##} and {max:0.##}.");
        }
    }

    private static void RequireAllowed(int value, HashSet<int> allowed, string name)
    {
        if (!allowed.Contains(value))
        {
            throw new ArgumentException($"{name} must be one of: {string.Join(", ", allowed.Order())}.", name);
        }
    }

    private static void RequireAllowed(string value, HashSet<string> allowed, string name)
    {
        if (!allowed.Contains(value))
        {
            throw new ArgumentException($"{name} must be one of: {string.Join(", ", allowed)}.", name);
        }
    }

    private static HashSet<string> BuildSet(params string[] values) =>
        new(values, StringComparer.OrdinalIgnoreCase);

    private static string OneOf(string? value, string fallback, params string[] allowed)
    {
        var token = (value ?? string.Empty).Trim().ToLowerInvariant();
        return allowed.Contains(token, StringComparer.Ordinal) ? token : fallback;
    }

    // Keeps only known choices and at most MaxPageChoices of them, so a profile's settings cannot grow without bound.
    private static Dictionary<string, string> CleanChoices(Dictionary<string, string>? choices, params string[] allowed)
    {
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in choices ?? [])
        {
            var name = (key ?? string.Empty).Trim().ToLowerInvariant();
            var choice = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (name.Length is 0 or > 200 || !allowed.Contains(choice, StringComparer.Ordinal))
            {
                continue;
            }

            clean[name] = choice;
            if (clean.Count >= ReadingPreferenceValues.MaxPageChoices)
            {
                break;
            }
        }

        return clean;
    }

    // Keeps the remembered song table columns for the four known places and the phone Songs sort only, each a short text of the
    // table's own plain characters, so a profile's settings cannot grow without bound or carry markup.
    private static Dictionary<string, string> CleanSongTableColumns(Dictionary<string, string>? columns)
    {
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in columns ?? [])
        {
            var place = (key ?? string.Empty).Trim().ToLowerInvariant();
            var text = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (!PlaybackPreferenceValues.SongTableKeys.Contains(place, StringComparer.Ordinal)
                || text.Length is 0 or > PlaybackPreferenceValues.MaxSongTableColumnsLength
                || !text.All(IsSongTableTextCharacter))
            {
                continue;
            }

            clean[place] = text;
        }

        return clean;
    }

    private static bool IsSongTableTextCharacter(char c) =>
        c is >= 'a' and <= 'z' or >= '0' and <= '9' or ',' or ';' or ':' or '=' or '-' or '_';

    private static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    // Up to two extra choices: no blanks, no repeats, and none that repeat the first choice.
    private static List<string> NormalizeAlternates(IEnumerable<string>? values, string first) =>
        (values ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Where(value => !string.Equals(value, first, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList();

    private static string NormalizeLanguage(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "English" : value.Trim();
}
