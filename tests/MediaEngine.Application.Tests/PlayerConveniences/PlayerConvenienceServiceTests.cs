using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Tests;

/// <summary>The player conveniences of one person: languages per show, the timing nudge, track names and sync (spec player-conveniences D1 to D6).</summary>
public sealed class PlayerConvenienceServiceTests
{
    private static readonly Guid Profile = Guid.NewGuid();
    private static readonly Guid Show = Guid.NewGuid();
    private static readonly Guid Episode = Guid.NewGuid();

    private readonly SpyRepository _repository = new();
    private readonly SpyShows _shows = new() { Show = Show };
    private readonly SpyCues _cues = new();

    private PlayerConvenienceService Service() => new(_repository, _shows, _cues, new FixedClock());

    private static UserPlaybackSettingsDto Settings(string audio = "English", string subtitle = "English", string forced = PlaybackPreferenceValues.Always)
    {
        var settings = UserPlaybackSettingsDto.CreateDefaults(Profile);
        settings.Subtitles.AudioLanguage = audio;
        settings.Subtitles.DefaultSubtitleLanguage = subtitle;
        settings.Subtitles.ForcedSubtitlesMode = forced;
        return settings;
    }

    [Fact]
    public async Task ThisShowsChoice_BeatsTheProfilesPreference()
    {
        _repository.Choices[(Profile, Show)] = new ShowPlaybackChoice(Show, "Japanese", "English", null);

        var result = await Service().GetAsync(Profile, Episode, Settings(audio: "French", subtitle: "German"), default);

        Assert.Equal("Japanese", result.AudioLanguage);
        Assert.Equal("English", result.SubtitleLanguage);
        Assert.Equal(PlaybackChoiceSources.Show, result.LanguageSource);
        Assert.True(result.ShowChoiceSaved);
        Assert.Equal(Show, result.ShowId);
    }

    [Fact]
    public async Task WithoutAShowChoice_TheProfilesPreferenceIsUsed()
    {
        var result = await Service().GetAsync(Profile, Episode, Settings(audio: "French", subtitle: "German"), default);

        Assert.Equal("French", result.AudioLanguage);
        Assert.Equal("German", result.SubtitleLanguage);
        Assert.Equal(PlaybackChoiceSources.Profile, result.LanguageSource);
        Assert.False(result.ShowChoiceSaved);
    }

    [Fact]
    public async Task WithNeitherChoice_TheFilesOwnDefaultIsKept()
    {
        var result = await Service().GetAsync(Profile, Episode, Settings(audio: "", subtitle: ""), default);

        Assert.Null(result.AudioLanguage);
        Assert.Null(result.SubtitleLanguage);
        Assert.Equal(PlaybackChoiceSources.File, result.LanguageSource);
    }

    [Fact]
    public async Task AProfileWithSubtitlesTurnedOff_StartsEveryShowWithSubtitlesOff()
    {
        var result = await Service().GetAsync(Profile, Episode, Settings(forced: PlaybackPreferenceValues.Never), default);

        Assert.Equal("off", result.SubtitleLanguage);
    }

    [Fact]
    public async Task AChoiceMadeForOneShow_DoesNotApplyToAnotherShow()
    {
        _repository.Choices[(Profile, Show)] = new ShowPlaybackChoice(Show, "Japanese", "English", null);
        _shows.Show = Guid.NewGuid();

        var result = await Service().GetAsync(Profile, Episode, Settings(audio: "French"), default);

        Assert.Equal("French", result.AudioLanguage);
        Assert.Equal(PlaybackChoiceSources.Profile, result.LanguageSource);
    }

    [Fact]
    public async Task AnotherProfile_DoesNotSeeThisPersonsChoice()
    {
        _repository.Choices[(Profile, Show)] = new ShowPlaybackChoice(Show, "Japanese", "English", null);

        var result = await Service().GetAsync(Guid.NewGuid(), Episode, Settings(audio: "French"), default);

        Assert.Equal("French", result.AudioLanguage);
    }

    [Fact]
    public async Task AShowStyle_ReplacesTheProfilesLookForThatShowOnly()
    {
        var saved = await Service().SaveShowChoiceAsync(Profile, Episode, new SaveShowPlaybackChoiceRequest
        {
            Style = new SubtitleStyleDto { Size = "Large", Color = "Yellow", BackgroundColor = "Black", BackgroundOpacity = 50, Position = "Top" },
        }, default);
        Assert.Null(saved.Problem);

        var result = await Service().GetAsync(Profile, Episode, Settings(), default);

        Assert.True(result.StyleIsShowOnly);
        Assert.Equal("Large", result.Style.Size);
        Assert.Equal("Yellow", result.Style.Color);

        _shows.Show = Guid.NewGuid();
        var other = await Service().GetAsync(Profile, Episode, Settings(), default);
        Assert.False(other.StyleIsShowOnly);
        Assert.Equal(PlaybackPreferenceValues.Medium, other.Style.Size);
    }

    [Fact]
    public async Task UseForThisShow_SavesTheLanguagesAgainstTheShowNotTheEpisode()
    {
        var (saved, problem) = await Service().SaveShowChoiceAsync(Profile, Episode,
            new SaveShowPlaybackChoiceRequest { AudioLanguage = "ja", SubtitleLanguage = "eng" }, default);

        Assert.Null(problem);
        Assert.Equal(Show, saved!.ShowId);
        Assert.Equal("Japanese", saved.AudioLanguage);
        Assert.Equal("English", saved.SubtitleLanguage);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), _repository.LastSaveTime);
        Assert.Contains((Profile, Show), _repository.Choices.Keys);
    }

    [Fact]
    public async Task SubtitlesCanBeChosenOffForAShow()
    {
        var (saved, _) = await Service().SaveShowChoiceAsync(Profile, Episode, new SaveShowPlaybackChoiceRequest { SubtitleLanguage = "Off" }, default);

        Assert.Equal("off", saved!.SubtitleLanguage);
    }

    [Theory]
    [InlineData("x1!")]
    [InlineData("Klingon-ish-but-way-too-long-for-a-language-name-at-all")]
    public async Task ALanguageThatIsNotALanguage_IsRefused(string language)
    {
        var (saved, problem) = await Service().SaveShowChoiceAsync(Profile, Episode, new SaveShowPlaybackChoiceRequest { AudioLanguage = language }, default);

        Assert.Null(saved);
        Assert.NotNull(problem);
        Assert.Empty(_repository.Choices);
    }

    [Fact]
    public async Task AnEmptyChoice_IsRefused()
    {
        var (saved, problem) = await Service().SaveShowChoiceAsync(Profile, Episode, new SaveShowPlaybackChoiceRequest(), default);

        Assert.Null(saved);
        Assert.Contains("Choose a language", problem);
    }

    [Fact]
    public async Task AFileWithNoShow_CannotKeepAChoice()
    {
        _shows.Show = null;

        var (saved, problem) = await Service().SaveShowChoiceAsync(Profile, Episode, new SaveShowPlaybackChoiceRequest { AudioLanguage = "English" }, default);

        Assert.Null(saved);
        Assert.Contains("no show", problem);
    }

    [Fact]
    public async Task AStyleWithAnUnknownColour_IsRefused()
    {
        var (saved, problem) = await Service().SaveShowChoiceAsync(Profile, Episode,
            new SaveShowPlaybackChoiceRequest { Style = new SubtitleStyleDto { Color = "Plaid" } }, default);

        Assert.Null(saved);
        Assert.NotNull(problem);
    }

    [Fact]
    public async Task ClearingTheShowChoice_PutsTheProfilesChoicesBack()
    {
        _repository.Choices[(Profile, Show)] = new ShowPlaybackChoice(Show, "Japanese", null, null);

        Assert.True(await Service().ClearShowChoiceAsync(Profile, Episode, default));
        Assert.False(await Service().ClearShowChoiceAsync(Profile, Episode, default));

        var result = await Service().GetAsync(Profile, Episode, Settings(audio: "French"), default);
        Assert.Equal("French", result.AudioLanguage);
    }

    [Fact]
    public async Task TheNudge_IsRoundedToATenthAndKeptPerFile()
    {
        var (saved, problem) = await Service().SetSubtitleOffsetAsync(Profile, Episode, 1.26, default);

        Assert.Null(problem);
        Assert.Equal(1.3, saved!.OffsetSeconds, 3);
        Assert.Equal(1300, _repository.Offsets[(Profile, Episode)]);

        var result = await Service().GetAsync(Profile, Episode, Settings(), default);
        Assert.Equal(1.3, result.SubtitleOffsetSeconds, 3);
    }

    [Theory]
    [InlineData(121)]
    [InlineData(-120.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task ANudgeOutsideTheRange_IsRefused(double seconds)
    {
        var (saved, problem) = await Service().SetSubtitleOffsetAsync(Profile, Episode, seconds, default);

        Assert.Null(saved);
        Assert.NotNull(problem);
        Assert.Empty(_repository.Offsets);
    }

    [Fact]
    public async Task TheServedSubtitle_ComesBackShiftedWhileTheStoredFileStaysAsItWas()
    {
        const string original = "WEBVTT\n\n00:00:10.000 --> 00:00:12.000\nHi\n";
        await Service().SetSubtitleOffsetAsync(Profile, Episode, -2, default);

        var served = await Service().ApplySubtitleOffsetAsync(Profile, Episode, original, default);

        Assert.Contains("00:00:08.000 --> 00:00:10.000", served);
        Assert.Contains("00:00:10.000 --> 00:00:12.000", original);
    }

    [Theory]
    [InlineData(1.2, "11", "13")]
    [InlineData(-1.2, "08", "10")]
    public async Task RepeatedTextRequests_ApplyTheFileOffsetOnceForThisProfileOnly(double seconds, string start, string end)
    {
        const string srt = "1\r\n00:00:10,000 --> 00:00:12,000\r\nDownloaded\r\n";
        const string extracted = "WEBVTT\n\n00:00:10.000 --> 00:00:12.000\nEmbedded\n";
        await Service().SetSubtitleOffsetAsync(Profile, Episode, seconds, default);

        var fraction = seconds > 0 ? "200" : "800";
        var served = await Service().ApplySubtitleOffsetAsync(Profile, Episode, srt, default);
        Assert.Contains($"00:00:{start},{fraction} --> 00:00:{end},{fraction}", served);
        Assert.Equal(served, await Service().ApplySubtitleOffsetAsync(Profile, Episode, srt, default));
        Assert.Contains($"00:00:{start}.{fraction} --> 00:00:{end}.{fraction}",
            await Service().ApplySubtitleOffsetAsync(Profile, Episode, extracted, default));
        Assert.Equal(srt, await Service().ApplySubtitleOffsetAsync(Guid.NewGuid(), Episode, srt, default));
        Assert.Equal(srt, await Service().ApplySubtitleOffsetAsync(Profile, Guid.NewGuid(), srt, default));
    }

    [Fact]
    public async Task WithoutANudgeOrAProfile_TheSubtitleIsServedUnchanged()
    {
        const string original = "WEBVTT\n\n00:00:10.000 --> 00:00:12.000\nHi\n";

        Assert.Same(original, await Service().ApplySubtitleOffsetAsync(Profile, Episode, original, default));
        Assert.Same(original, await Service().ApplySubtitleOffsetAsync(null, Episode, original, default));
    }

    [Fact]
    public async Task ATrackRename_IsKeptForThePersonAndComesBackOnTheManifest()
    {
        var problem = await Service().SetTrackNameAsync(Profile, Episode, new SetTrackNameRequest { Kind = "audio", Key = "a:1", Name = "  Director talk  " }, default);
        Assert.Null(problem);

        var decorated = await Service().DecorateAsync(Manifest(), Profile, default);
        var other = await Service().DecorateAsync(Manifest(), Guid.NewGuid(), default);

        Assert.Equal("Director talk", decorated.AudioTracks.Single(track => track.Key == "a:1").CustomName);
        Assert.Null(decorated.AudioTracks.Single(track => track.Key == "a:0").CustomName);
        Assert.Null(other.AudioTracks.Single(track => track.Key == "a:1").CustomName);
    }

    [Fact]
    public async Task ABlankName_PutsTheEnginesWordsBack()
    {
        await Service().SetTrackNameAsync(Profile, Episode, new SetTrackNameRequest { Kind = "audio", Key = "a:1", Name = "Mine" }, default);
        await Service().SetTrackNameAsync(Profile, Episode, new SetTrackNameRequest { Kind = "audio", Key = "a:1", Name = "  " }, default);

        var decorated = await Service().DecorateAsync(Manifest(), Profile, default);

        Assert.Null(decorated.AudioTracks.Single(track => track.Key == "a:1").CustomName);
    }

    [Theory]
    [InlineData("video", "a:1", "Name")]
    [InlineData("audio", "", "Name")]
    [InlineData("audio", "s:2", "Name")]
    [InlineData("subtitle", "a:1", "Name")]
    public async Task ARenameOfSomethingThatIsNotATrack_IsRefused(string kind, string key, string name)
    {
        var problem = await Service().SetTrackNameAsync(Profile, Episode, new SetTrackNameRequest { Kind = kind, Key = key, Name = name }, default);

        Assert.NotNull(problem);
        Assert.Empty(_repository.TrackNames);
    }

    [Fact]
    public async Task ATrackNameThatIsTooLong_IsRefused()
    {
        var problem = await Service().SetTrackNameAsync(Profile, Episode, new SetTrackNameRequest { Kind = "audio", Key = "a:1", Name = new string('x', 81) }, default);

        Assert.Contains("80", problem);
    }

    [Fact]
    public async Task EveryTrackOnTheManifest_GetsAKeyAndPlainWords()
    {
        var decorated = await Service().DecorateAsync(Manifest(), null, default);

        Assert.Equal("English, 5.1, Commentary", decorated.AudioTracks[1].PlainName);
        Assert.Equal("x:Movie.ja.ac3", decorated.AudioTracks[2].Key);
        Assert.Equal("Japanese, Stereo, Separate file", decorated.AudioTracks[2].PlainName);
        Assert.Equal("s:4", decorated.SubtitleTracks[0].Key);
        Assert.Equal("English, Forced", decorated.SubtitleTracks[0].PlainName);
    }

    [Fact]
    public async Task Sync_WhenTheSubtitlesAgree_SavesTheNudgeForTheFile()
    {
        var reference = Enumerable.Range(1, 40).Select(i => i * 7.3).ToList();
        _cues.Starts["t:en"] = [.. reference.Select(start => start + 2.0)];
        _cues.Starts["s:3"] = reference;

        var result = await Service().SyncSubtitleAsync(Profile, Episode, new SubtitleSyncRequest { Track = "t:en", ReferenceTrack = "s:3" }, default);

        Assert.True(result.Synced);
        Assert.Equal(-2.0, result.OffsetSeconds, 3);
        Assert.Equal(-2000, _repository.Offsets[(Profile, Episode)]);
    }

    [Fact]
    public async Task Sync_WhenTheSubtitlesDoNotAgree_SaysSoAndSavesNothing()
    {
        _cues.Starts["t:en"] = [.. Enumerable.Range(1, 40).Select(i => i * 7.3)];
        _cues.Starts["s:3"] = [.. Enumerable.Range(1, 40).Select(i => i * 11.9 + 3)];

        var result = await Service().SyncSubtitleAsync(Profile, Episode, new SubtitleSyncRequest { Track = "t:en", ReferenceTrack = "s:3" }, default);

        Assert.False(result.Synced);
        Assert.Contains("use the nudge", result.Message);
        Assert.Empty(_repository.Offsets);
    }

    [Fact]
    public async Task Sync_WithNoSecondSubtitle_SaysItCannotSync()
    {
        var result = await Service().SyncSubtitleAsync(Profile, Episode, new SubtitleSyncRequest { Track = "t:en", ReferenceTrack = "" }, default);

        Assert.False(result.Synced);
        Assert.Contains("Can't sync automatically", result.Message);
    }

    [Fact]
    public async Task Sync_WhenASubtitleCannotBeRead_SaysItCannotSync()
    {
        _cues.Starts["t:en"] = [1, 2, 3];

        var result = await Service().SyncSubtitleAsync(Profile, Episode, new SubtitleSyncRequest { Track = "t:en", ReferenceTrack = "s:3" }, default);

        Assert.False(result.Synced);
        Assert.Contains("could not be read", result.Message);
    }

    private static PlaybackManifestDto Manifest() => new()
    {
        AssetId = Episode,
        AudioTracks =
        [
            new PlaybackTrackDto { Index = 0, Language = "en", Channels = 2 },
            new PlaybackTrackDto { Index = 1, Language = "eng", Channels = 6, Role = "commentary" },
            new PlaybackTrackDto { Index = 2, Language = "Japanese", Channels = 2, IsExternal = true, DisplayName = "Movie.ja.ac3" },
        ],
        SubtitleTracks = [new PlaybackSubtitleTrackDto { Index = 0, Language = "en", IsForced = true, StreamIndex = 4 }],
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class SpyShows : IPlaybackShowResolver
    {
        public Guid? Show { get; set; }

        public Task<Guid?> ResolveShowIdAsync(Guid assetId, CancellationToken ct) => Task.FromResult(Show);
    }

    private sealed class SpyCues : ISubtitleCueSource
    {
        public Dictionary<string, IReadOnlyList<double>> Starts { get; } = [];

        public Task<IReadOnlyList<double>?> ReadStartsAsync(Guid assetId, string track, CancellationToken ct) =>
            Task.FromResult(Starts.TryGetValue(track, out var starts) ? starts : null);
    }

    private sealed class SpyRepository : IPlayerConvenienceRepository
    {
        public Dictionary<(Guid, Guid), ShowPlaybackChoice> Choices { get; } = [];
        public Dictionary<(Guid, Guid), int> Offsets { get; } = [];
        public Dictionary<(Guid, Guid, string, string), string> TrackNames { get; } = [];
        public DateTimeOffset? LastSaveTime { get; private set; }

        public Task<ShowPlaybackChoice?> GetShowChoiceAsync(Guid profileId, Guid showId, CancellationToken ct = default) =>
            Task.FromResult(Choices.GetValueOrDefault((profileId, showId)));

        public Task SaveShowChoiceAsync(Guid profileId, ShowPlaybackChoice choice, DateTimeOffset now, CancellationToken ct = default)
        {
            Choices[(profileId, choice.ShowId)] = choice;
            LastSaveTime = now;
            return Task.CompletedTask;
        }

        public Task<bool> ClearShowChoiceAsync(Guid profileId, Guid showId, CancellationToken ct = default) =>
            Task.FromResult(Choices.Remove((profileId, showId)));

        public Task<int> GetSubtitleOffsetMillisecondsAsync(Guid profileId, Guid assetId, CancellationToken ct = default) =>
            Task.FromResult(Offsets.GetValueOrDefault((profileId, assetId)));

        public Task SaveSubtitleOffsetMillisecondsAsync(Guid profileId, Guid assetId, int milliseconds, DateTimeOffset now, CancellationToken ct = default)
        {
            if (milliseconds == 0)
            {
                Offsets.Remove((profileId, assetId));
            }
            else
            {
                Offsets[(profileId, assetId)] = milliseconds;
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TrackNameOverride>> ListTrackNamesAsync(Guid profileId, Guid assetId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TrackNameOverride>>([.. TrackNames
                .Where(pair => pair.Key.Item1 == profileId && pair.Key.Item2 == assetId)
                .Select(pair => new TrackNameOverride(pair.Key.Item3, pair.Key.Item4, pair.Value))]);

        public Task SaveTrackNameAsync(Guid profileId, Guid assetId, TrackNameOverride name, DateTimeOffset now, CancellationToken ct = default)
        {
            var key = (profileId, assetId, name.Kind, name.Key);
            if (string.IsNullOrWhiteSpace(name.Name))
            {
                TrackNames.Remove(key);
            }
            else
            {
                TrackNames[key] = name.Name;
            }

            return Task.CompletedTask;
        }
    }
}
