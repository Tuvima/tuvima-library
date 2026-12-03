using Dapper;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>Which version a film's start is made from, and how (mobile-versions-of-films WP11, spec 6d, D17, D18). Real temp SQLite, hand-written spies.</summary>
public sealed class FilmVersionPlaybackTests : IDisposable
{
    private const double FilmSeconds = 7200;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "film-version-playback-" + Guid.NewGuid().ToString("N"));
    private readonly DatabaseConnection _db;
    private readonly MediaVersionRepository _versions;
    private readonly PlaybackActivityRegistry _activity = new(TimeProvider.System);
    private readonly Guid _asset = Guid.NewGuid();
    private readonly string _originalPath;
    private readonly KeyframeSpy _keyframes = new();
    private string _language = "English";

    public FilmVersionPlaybackTests()
    {
        Directory.CreateDirectory(_root);
        _db = new DatabaseConnection(Path.Combine(_root, "test.db"));
        _db.InitializeSchema();
        _db.RunStartupChecks();
        _versions = new MediaVersionRepository(_db);
        _originalPath = Path.Combine(_root, "Dune (2021).mkv");
        File.WriteAllText(_originalPath, "original");
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        using var connection = _db.CreateConnection();
        connection.Execute("""
            INSERT INTO works(id, media_type) VALUES(@work, 'Movies');
            INSERT INTO editions(id, work_id) VALUES(@edition, @work);
            INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status) VALUES(@asset, @edition, 'hash', @path, 'Normal');
            """, new { work, edition, asset = _asset, path = _originalPath });
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { /* SQLite pooling can retain the temporary database. */ }
    }

    private FilmVersionPlayback Playback() =>
        new(_versions, new SettingsSpy(() => _language), _keyframes, _activity, TimeProvider.System, NullLogger<FilmVersionPlayback>.Instance);

    private async Task ReadyAsync(string label, int height, string language = "en", bool onDisk = true)
    {
        var path = Path.Combine(_root, $"Dune (2021) - {(label == MediaVersionLabels.High ? "High" : "Mobile")}.mp4");
        if (onDisk)
        {
            await File.WriteAllTextAsync(path, "copy");
        }

        var kilobits = label == MediaVersionLabels.High ? 5400L : 700L;
        await _versions.UpsertAsync(new MediaVersionRow(
            Guid.NewGuid(), _asset, label, MediaVersionStates.Ready, path, kilobits * 1000 / 8 * (long)FilmSeconds, 100,
            $"{height}p H.264", "en, stereo", "None", language, DateTimeOffset.UtcNow, null, null, false, false, null, null, 0));
    }

    private static MediaProbeResult Original4kHevc(string pixelFormat = "yuv420p10le") => new()
    {
        Duration = TimeSpan.FromSeconds(FilmSeconds),
        FileSizeBytes = 30_000_000_000,
        VideoCodec = "hevc",
        PixelFormat = pixelFormat,
        Height = 2160,
        Width = 3840,
        AudioCodec = "eac3",
        Channels = 6,
        AudioStreams = [new MediaProbeAudioStream(0, "eac3", "eng", true, 6)],
    };

    private static PlaybackProfileDto Phone(int? maxHeight = 1080, params string[] videoCodecs) => new()
    {
        Key = "phone",
        DisplayName = "Phone",
        SupportedContainers = ["mp4"],
        SupportedVideoCodecs = videoCodecs.Length == 0 ? ["h264"] : videoCodecs,
        SupportedAudioCodecs = ["aac"],
        MaxHeight = maxHeight,
    };

    private static readonly PlaybackConnectionContextDto WeakWifi = new() { ConnectionPath = PlaybackConnectionPaths.Local, EstimatedBandwidthMbps = 5 };
    private static readonly PlaybackConnectionContextDto FastWifi = new() { ConnectionPath = PlaybackConnectionPaths.Local, EstimatedBandwidthMbps = 100 };

    private FilmVersionRequest Request(
        PlaybackProfileDto? profile = null,
        PlaybackChoices? choices = null,
        PlaybackConnectionContextDto? connection = null,
        ClientCapabilitiesDto? device = null,
        MediaProbeResult? probe = null,
        bool originalPlays = false,
        bool preferStream = false,
        bool record = false,
        Guid? profileId = null,
        int? maxHeight = null) => new(
        _asset, profileId, profile ?? Phone(), probe ?? Original4kHevc(), _originalPath, choices ?? PlaybackChoices.Automatic,
        connection ?? FastWifi, device ?? new ClientCapabilitiesDto { SchemaVersion = 2, MaxAudioChannels = 2 },
        originalPlays, maxHeight, null, preferStream, record);

    [Fact]
    public async Task ReadingAVersionsFileManyTimes_MarksItUsedAtMostOnceEveryFewMinutes()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var clock = new WorldClock(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
        var playback = new FilmVersionPlayback(
            _versions, new SettingsSpy(() => _language), _keyframes, _activity, clock, NullLogger<FilmVersionPlayback>.Instance);

        Assert.NotNull(await playback.OpenVersionFileAsync(_asset, "mobile", CancellationToken.None));
        var first = (await _versions.GetAsync(_asset, MediaVersionLabels.Mobile))!.LastUsedAt;
        clock.Set(clock.GetUtcNow().AddMinutes(1));
        Assert.NotNull(await playback.OpenVersionFileAsync(_asset, "mobile", CancellationToken.None));
        var afterOneMinute = (await _versions.GetAsync(_asset, MediaVersionLabels.Mobile))!.LastUsedAt;
        clock.Set(clock.GetUtcNow().AddMinutes(5));
        Assert.NotNull(await playback.OpenVersionFileAsync(_asset, "mobile", CancellationToken.None));
        var afterSixMinutes = (await _versions.GetAsync(_asset, MediaVersionLabels.Mobile))!.LastUsedAt;

        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), first);
        Assert.Equal(first, afterOneMinute);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 6, 0, TimeSpan.Zero), afterSixMinutes);
    }

    [Fact]
    public async Task APhoneThatCannotPlayTheOriginal_StreamsTheMobileVersion_WithNoLiveConversion()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);

        var plan = await Playback().PlanAsync(Request());

        Assert.NotNull(plan);
        Assert.Equal(VersionKind.Mobile, plan.Chosen);
        Assert.Equal(FilmVersionDelivery.DirectFile, plan.Delivery);
        Assert.Equal("mobile", plan.ChosenLabel);
        Assert.Equal(["Mobile"], plan.Streams.Pictures.Select(picture => picture.Name));
    }

    [Fact]
    public async Task AThrottledConnection_StartsOnTheSmallerVersion_AndARecoveredOneOnTheLarger_WithOneSoundTrackEitherWay()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080);
        var playback = Playback();

        var throttled = await playback.PlanAsync(Request(connection: WeakWifi));
        var recovered = await playback.PlanAsync(Request(connection: FastWifi));

        Assert.NotNull(throttled);
        Assert.NotNull(recovered);
        Assert.Equal(["Mobile", "High"], throttled.Streams.Pictures.Select(picture => picture.Name));
        Assert.Equal(["High", "Mobile"], recovered.Streams.Pictures.Select(picture => picture.Name));
        Assert.Equal(FilmVersionDelivery.Stream, throttled.Delivery);
        // One sound track, from the same file and in the same form, whatever picture the stream starts on (spec D18).
        Assert.Equal(throttled.Streams.Sound.Path, recovered.Streams.Sound.Path);
        Assert.Equal(throttled.Streams.Sound.Name, recovered.Streams.Sound.Name);
        Assert.Equal(throttled.Streams.Sound.Conversion, recovered.Streams.Sound.Conversion);
        Assert.Equal("Stereo", throttled.Streams.Sound.Name);
    }

    [Fact]
    public async Task OriginalQuality_PlaysTheOriginal_EvenWhenAVersionWouldFit()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var original = new PlaybackChoices(VideoQuality: PlaybackPreferenceValues.High);

        var plan = await Playback().PlanAsync(Request(choices: original, originalPlays: true, profile: Phone(2160, "h264", "hevc")));

        Assert.Null(plan);
    }

    [Fact]
    public async Task AFilmWithNoVersions_GetsNoPlan_SoTheExistingLadderRuns()
    {
        Assert.Null(await Playback().PlanAsync(Request()));
    }

    [Fact]
    public async Task AVersionThatIsNotReadyOrNotOnDisk_IsNotUsed()
    {
        await _versions.UpsertAsync(new MediaVersionRow(
            Guid.NewGuid(), _asset, MediaVersionLabels.High, MediaVersionStates.Preparing, null, 0, 40, null, null, null, null,
            DateTimeOffset.UtcNow, null, null, false, false, null, null, 0));
        await ReadyAsync(MediaVersionLabels.Mobile, 480, onDisk: false);

        Assert.Null(await Playback().PlanAsync(Request()));
    }

    [Fact]
    public async Task AnOldDeviceThatReportedNoCodecs_GetsTheExistingLadder()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var noCodecs = new PlaybackProfileDto { Key = "old", DisplayName = "Old player", SupportedContainers = ["mp4"], SupportedVideoCodecs = [], SupportedAudioCodecs = [] };

        Assert.Null(await Playback().PlanAsync(Request(profile: noCodecs)));
    }

    [Fact]
    public async Task AReadyHigh_IsNeverSentAboveTheDevicesReportedMaximumResolution()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080);

        var plan = await Playback().PlanAsync(Request(profile: Phone(maxHeight: 720)));

        Assert.NotNull(plan);
        Assert.Equal(["Mobile"], plan.Streams.Pictures.Select(picture => picture.Name));
        Assert.All(plan.Streams.Pictures, picture => Assert.True(picture.HeightPx <= 720));
    }

    [Fact]
    public async Task ARemoteQualityCap_KeepsAHighVersionTallerThanTheCapOutOfTheStream()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080);

        var plan = await Playback().PlanAsync(Request(maxHeight: 720));

        Assert.NotNull(plan);
        Assert.Equal(["Mobile"], plan.Streams.Pictures.Select(picture => picture.Name));
    }

    [Fact]
    public async Task DataSaver_StepsOneVersionLowerThanAGoodConnectionWould()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080);

        var plan = await Playback().PlanAsync(Request(choices: new PlaybackChoices(VideoQuality: PlaybackPreferenceValues.DataSaver)));

        Assert.NotNull(plan);
        Assert.Equal(VersionKind.Mobile, plan.Chosen);
    }

    [Fact]
    public async Task AnOriginalThatPlaysAsItIs_OnAGoodConnection_StaysWithTheExistingLadder()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var probe = Original4kHevc() with { VideoCodec = "h264", PixelFormat = "yuv420p", Height = 1080, FileSizeBytes = 8_000_000_000 };

        var plan = await Playback().PlanAsync(Request(probe: probe, originalPlays: true));

        Assert.Null(plan);
    }

    [Fact]
    public async Task WhenTheOriginalsKeyframesAreUnknown_TheOriginalIsNotAStepOfTheStream_AndHighAndMobileStillSwitch()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080);
        var probe = Original4kHevc() with { VideoCodec = "h264", PixelFormat = "yuv420p", Height = 1080, FileSizeBytes = 8_000_000_000 };

        var plan = await Playback().PlanAsync(Request(probe: probe, originalPlays: true, connection: WeakWifi));

        Assert.NotNull(plan);
        Assert.Equal(["Mobile", "High"], plan.Streams.Pictures.Select(picture => picture.Name));
    }

    [Fact]
    public async Task WhenTheOriginalsKeyframesLineUp_TheOriginalJoinsTheStreamAsTheBestStep()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080);
        _keyframes.Aligned = true;
        var probe = Original4kHevc() with { VideoCodec = "h264", PixelFormat = "yuv420p", Height = 1080, FileSizeBytes = 8_000_000_000 };

        var plan = await Playback().PlanAsync(Request(probe: probe, originalPlays: true, connection: WeakWifi));

        Assert.NotNull(plan);
        Assert.Equal(["Mobile", "Original", "High"], plan.Streams.Pictures.Select(picture => picture.Name));
        Assert.Equal(_originalPath, plan.Streams.Pictures.Single(picture => picture.Name == "Original").Path);
    }

    [Fact]
    public async Task ATenBitOriginal_IsNeverAStep_EvenWhenItsKeyframesLineUp()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        _keyframes.Aligned = true;
        var probe = Original4kHevc() with { VideoCodec = "h264", PixelFormat = "yuv420p10le", Height = 1080 };

        var plan = await Playback().PlanAsync(Request(probe: probe, originalPlays: true, connection: WeakWifi, profile: Phone(1080, "h264")));

        Assert.NotNull(plan);
        Assert.DoesNotContain(plan.Streams.Pictures, picture => picture.Name == "Original");
    }

    [Fact]
    public async Task ASurroundDevice_GetsTheOriginalsSound_AndStereoOnlyGetsTheVersionsStereoTrack()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var surround = new ClientCapabilitiesDto { SchemaVersion = 2, MaxAudioChannels = 6 };
        var profile = Phone() with { SupportedAudioCodecs = ["aac", "ac3", "eac3"] };

        var withSurround = await Playback().PlanAsync(Request(profile: profile, device: surround));
        var stereoOnly = await Playback().PlanAsync(Request(profile: profile, device: surround, choices: new PlaybackChoices(StereoOnly: true)));

        Assert.NotNull(withSurround);
        Assert.NotNull(stereoOnly);
        Assert.Equal(_originalPath, withSurround.Streams.Sound.Path);
        Assert.True(withSurround.Streams.Sound.SourceChannels > 2);
        Assert.Contains("eac3", withSurround.Streams.Sound.CopyCodecs);
        // Surround needs the stream, so even a single version is packaged rather than read as it is.
        Assert.Equal(FilmVersionDelivery.Stream, withSurround.Delivery);
        Assert.NotEqual(_originalPath, stereoOnly.Streams.Sound.Path);
        Assert.Equal(FilmVersionDelivery.DirectFile, stereoOnly.Delivery);
    }

    [Fact]
    public async Task APlayerThatAsksForPreparedStreams_GetsTheStreamEvenForASingleVersion()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);

        var plan = await Playback().PlanAsync(Request(preferStream: true));

        Assert.NotNull(plan);
        Assert.Equal(FilmVersionDelivery.Stream, plan.Delivery);
    }

    [Fact]
    public async Task ALanguageNoVersionHolds_DoesNotBlockTheVersions_AndOneThatHoldsItStillServes()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480, language: "fr");
        _language = "French";
        var inFrench = await Playback().PlanAsync(Request(profileId: Guid.NewGuid()));
        _language = "English";
        var neverDubbed = await Playback().PlanAsync(Request(profileId: Guid.NewGuid()));

        Assert.NotNull(inFrench);
        Assert.NotNull(neverDubbed);
    }

    [Fact]
    public async Task WhenOnlyOneVersionHoldsThePersonsLanguage_ThatVersionServesAndTheOtherIsLeftOut()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480, language: "fr");
        await ReadyAsync(MediaVersionLabels.High, 1080, language: "en");
        _language = "French";

        var plan = await Playback().PlanAsync(Request(profileId: Guid.NewGuid()));

        Assert.NotNull(plan);
        Assert.Equal(["Mobile"], plan.Streams.Pictures.Select(picture => picture.Name));
    }

    [Fact]
    public async Task APlayersOwnStart_NamesTheVersionInPlayingNow_AndMarksItUsed_ButADescribingReadDoesNot()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var profile = Guid.NewGuid();

        await Playback().PlanAsync(Request(profileId: profile, record: false));
        Assert.Null(_activity.VersionNameOf(_asset, profile));
        Assert.Null((await _versions.GetAsync(_asset, MediaVersionLabels.Mobile))!.LastUsedAt);

        await Playback().PlanAsync(Request(profileId: profile, record: true));
        Assert.Equal("Mobile", _activity.VersionNameOf(_asset, profile));
        Assert.NotNull((await _versions.GetAsync(_asset, MediaVersionLabels.Mobile))!.LastUsedAt);
    }

    [Fact]
    public async Task WhenTheOriginalIsTheAnswer_PlayingNowNamesTheOriginal()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        var profile = Guid.NewGuid();

        await Playback().PlanAsync(Request(
            profileId: profile, record: true, choices: new PlaybackChoices(VideoQuality: PlaybackPreferenceValues.High)));

        Assert.Equal("Original", _activity.VersionNameOf(_asset, profile));
    }

    [Theory]
    [InlineData(PlaybackConnectionPaths.Local, null, 20000, ConnectionQuality.Good)]
    [InlineData(PlaybackConnectionPaths.RemoteDirect, null, 20000, ConnectionQuality.Cellular)]
    [InlineData(PlaybackConnectionPaths.Local, 5.0, 20000, ConnectionQuality.Weak)]
    [InlineData(PlaybackConnectionPaths.RemoteDirect, 5.0, 20000, ConnectionQuality.Cellular)]
    [InlineData(PlaybackConnectionPaths.RemoteDirect, 100.0, 20000, ConnectionQuality.Good)]
    public void TheConnectionTheChooserSees_FollowsWhatThePlayerMeasured(string path, double? megabits, int originalKbps, ConnectionQuality expected)
    {
        var connection = new PlaybackConnectionContextDto { ConnectionPath = path, EstimatedBandwidthMbps = megabits };

        Assert.Equal(expected, FilmVersionRules.ConnectionFor(connection, originalKbps));
    }

    [Fact]
    public async Task AHighVersionFileThatIsMissingOnDisk_LeavesTheMobileVersionToServe()
    {
        await ReadyAsync(MediaVersionLabels.Mobile, 480);
        await ReadyAsync(MediaVersionLabels.High, 1080, onDisk: false);

        var plan = await Playback().PlanAsync(Request());

        Assert.NotNull(plan);
        Assert.Equal(["Mobile"], plan.Streams.Pictures.Select(picture => picture.Name));
    }

    private sealed class KeyframeSpy : IOriginalKeyframeAlignment
    {
        public bool Aligned { get; set; }

        public Task<bool> IsAlignedAsync(Guid assetId, string path, MediaProbeResult probe, CancellationToken ct) => Task.FromResult(Aligned);
    }

    private sealed class SettingsSpy(Func<string> audioLanguage) : IUserPlaybackSettingsService
    {
        public Task<UserPlaybackSettingsDto> GetAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(new UserPlaybackSettingsDto
        {
            ProfileId = profileId,
            Subtitles = new SubtitleLanguageSettingsDto { AudioLanguage = audioLanguage() },
        });

        public Task<UserPlaybackSettingsDto> GetOrCreateDefaultsAsync(Guid profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<UserPlaybackSettingsDto> UpdateAsync(Guid profileId, UserPlaybackSettingsDto settings, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SpoilerLevel> GetSpoilerLevelAsync(Guid profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SpoilerLevel> SetSpoilerLevelAsync(Guid profileId, string level, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> GetShowVaultInNavigationAsync(Guid profileId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetShowVaultInNavigationAsync(Guid profileId, bool show, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
