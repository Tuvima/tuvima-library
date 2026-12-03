using System.Text.Json;
using Dapper;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using MediaEngine.Storage.Services;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// A film with its own Mobile and High versions plays them before any live conversion (mobile-versions-of-films WP11, D17, D18), and a phone's
/// download of the film is handed the Mobile file instead of converting it a second time.
/// </summary>
public sealed class FilmVersionManifestTests : IAsyncLifetime
{
    private static readonly PlaybackConnectionContextDto MobileData = new() { ConnectionPath = PlaybackConnectionPaths.RemoteDirect };

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_film_versions_{Guid.NewGuid():N}");
    private readonly Guid _profileId = Guid.NewGuid();
    private readonly CountingFfmpeg _ffmpeg = new();
    private readonly PlaybackActivityRegistry _activity = new(TimeProvider.System);
    private DatabaseConnection _database = null!;
    private PlaybackCapabilitiesService _playback = null!;
    private PlaybackStateRepository _state = null!;
    private MediaVersionRepository _versions = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        var configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        configuration.SaveCore(new CoreConfiguration { LibraryRoot = _root });
        configuration.SaveTranscoding(new TranscodingSettings { VariantCachePath = "variants" });
        await ProfileTestData.InsertAsync(_database, new Profile
        {
            Id = _profileId,
            DisplayName = "Phone Owner",
            AvatarColor = "#7C4DFF",
            Role = ProfileRole.RestrictedProfile,
            CreatedAt = DateTimeOffset.UtcNow,
        });

        var accounts = new AccountRepository(_database);
        var applications = new ApplicationRepository(_database);
        var identities = new IdentityRepository(_database);
        var clients = new ClientAuthorizationRepository(_database);
        var protection = new EphemeralDataProtectionProvider();
        var assets = new MediaAssetRepository(_database);
        var tracks = new TextTrackRepository(_database);
        var hls = new AdaptiveHlsService(
            new AdaptiveHlsPackageRepository(_database), assets, tracks, _ffmpeg, configuration,
            new TestHostApplicationLifetime(), NullLogger<AdaptiveHlsService>.Instance);
        _state = new PlaybackStateRepository(_database);
        _versions = new MediaVersionRepository(_database);
        _playback = new PlaybackCapabilitiesService(
            assets, _ffmpeg, _database, _state, new PlaybackSegmentRepository(_database), tracks,
            new AudiobookChapterTitleOverrideRepository(_database), new MediaTypeExtensionCatalog(), configuration, hls,
            new HlsAccessGrantService(protection, configuration, accounts, applications, identities, clients, new PermissionRegistry()),
            new HttpContextAccessor(), NullLogger<PlaybackCapabilitiesService>.Instance,
            TestFilmVersions.Create(_database, activity: _activity));
    }

    public Task DisposeAsync()
    {
        _database.Dispose();
        using (var pool = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_root, "library.db")}"))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }

        try { Directory.Delete(_root, recursive: true); } catch (IOException) { /* SQLite pooling can retain the temporary database. */ }
        return Task.CompletedTask;
    }

    /// <summary>A phone that plays H.264 and AAC in an mp4, up to the height given.</summary>
    private static ClientCapabilitiesDto Phone(int maxHeight = 1080, IReadOnlyList<string>? videoCodecs = null) => new()
    {
        SchemaVersion = 2,
        Containers = ["mp4"],
        VideoCodecs = videoCodecs ?? ["h264"],
        AudioCodecs = ["aac"],
        MaxHeight = maxHeight,
    };

    [Fact]
    public async Task APhoneOnMobileData_IsGivenTheMobileFileAsItIs_WithNoLiveConversionAndNoFfmpegStart()
    {
        var film = await SeedFilmAsync();
        var mobile = await ReadyAsync(film, MediaVersionLabels.Mobile);

        var manifest = await _playback.BuildManifestAsync(film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone());

        Assert.Equal(PlaybackDeliveryModes.DirectStream, manifest!.RecommendedDelivery);
        Assert.True(manifest.DirectPlaySupported);
        Assert.Equal($"/stream/{film}/version/mobile", manifest.DirectStreamUrl);
        Assert.Null(manifest.HlsUrl);
        Assert.Null(manifest.HlsStatus);
        Assert.Contains("Mobile version", manifest.ConversionReason);
        Assert.Equal(0, _ffmpeg.Runs);
        Assert.True(File.Exists(mobile));
    }

    [Fact]
    public async Task WhenBothVersionsAreReady_AThrottledPhoneIsGivenOneStreamAcrossThem_StartingOnMobile_AndNothingIsConverted()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.Mobile);
        await ReadyAsync(film, MediaVersionLabels.High);

        var manifest = await _playback.BuildManifestAsync(film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone());

        Assert.Equal(PlaybackDeliveryModes.Hls, manifest!.RecommendedDelivery);
        Assert.Contains("Mobile version", manifest.ConversionReason);
        Assert.Equal($"/stream/{film}", manifest.DirectStreamUrl);
        Assert.Equal(0, _ffmpeg.Runs);
    }

    [Fact]
    public async Task TheVersionStreamed_IsNamedInPlayingNow()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.Mobile);

        await _playback.BuildManifestAsync(film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone());

        Assert.Equal("Mobile", _activity.VersionNameOf(film, _profileId));
        var used = await _versions.GetAsync(film, MediaVersionLabels.Mobile);
        Assert.NotNull(used!.LastUsedAt);
    }

    [Fact]
    public async Task ADescribingReadOfTheFilm_NamesNothingAndMarksNothingUsed()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.Mobile);

        var manifest = await _playback.BuildManifestAsync(
            film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone(), describeOnly: true);

        Assert.Equal($"/stream/{film}/version/mobile", manifest!.DirectStreamUrl);
        Assert.Null(_activity.VersionNameOf(film, _profileId));
        Assert.Null((await _versions.GetAsync(film, MediaVersionLabels.Mobile))!.LastUsedAt);
    }

    [Fact]
    public async Task OriginalQuality_PlaysTheOriginal_EvenWhenVersionsAreReady()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.Mobile);
        await ReadyAsync(film, MediaVersionLabels.High);

        var manifest = await _playback.BuildManifestAsync(
            film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone(),
            choices: new PlaybackChoices(VideoQuality: PlaybackPreferenceValues.High, MobileDataQuality: PlaybackPreferenceValues.High));

        Assert.DoesNotContain("version of this film", manifest!.ConversionReason ?? string.Empty);
        Assert.Equal($"/stream/{film}", manifest.DirectStreamUrl);
        Assert.Equal("Original", _activity.VersionNameOf(film, _profileId));
    }

    [Fact]
    public async Task AFilmWithNoVersions_BehavesExactlyAsBefore()
    {
        var film = await SeedFilmAsync();

        var manifest = await _playback.BuildManifestAsync(film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone());

        Assert.Equal($"/stream/{film}", manifest!.DirectStreamUrl);
        Assert.DoesNotContain("version of this film", manifest.ConversionReason ?? string.Empty);
        Assert.Equal(PlaybackDeliveryModes.Hls, manifest.RecommendedDelivery);
        Assert.Null(_activity.VersionNameOf(film, _profileId));
    }

    [Fact]
    public async Task AnOldDeviceThatNeverReportedItsCodecs_GetsTheExistingLadder()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.Mobile);

        var manifest = await _playback.BuildManifestAsync(
            film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone(videoCodecs: []));

        Assert.Equal($"/stream/{film}", manifest!.DirectStreamUrl);
        Assert.DoesNotContain("version of this film", manifest.ConversionReason ?? string.Empty);
    }

    [Fact]
    public async Task AReadyHigh_IsNeverSentAboveTheDevicesMaximumResolution()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.High, height: 1080);

        var manifest = await _playback.BuildManifestAsync(
            film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone(maxHeight: 720));

        Assert.Equal($"/stream/{film}", manifest!.DirectStreamUrl);
        Assert.DoesNotContain("version of this film", manifest.ConversionReason ?? string.Empty);
    }

    [Fact]
    public async Task WhenOnlyTheSmallerVersionFitsTheDevice_ThatOneIsUsed_AndTheTallerOneIsLeftOut()
    {
        var film = await SeedFilmAsync();
        await ReadyAsync(film, MediaVersionLabels.Mobile);
        await ReadyAsync(film, MediaVersionLabels.High, height: 1080);

        var manifest = await _playback.BuildManifestAsync(
            film, "android", _profileId, connection: MobileData, negotiatedCapabilities: Phone(maxHeight: 720));

        Assert.Equal($"/stream/{film}/version/mobile", manifest!.DirectStreamUrl);
        Assert.Equal(PlaybackDeliveryModes.DirectStream, manifest.RecommendedDelivery);
    }

    [Fact]
    public async Task ADownloadOfAFilmWithAReadyMobileVersion_IsHandedTheMobileFileAtOnce_WithoutANewConversion()
    {
        var film = await SeedFilmAsync();
        var mobile = await ReadyAsync(film, MediaVersionLabels.Mobile);

        var job = await _playback.QueueEncodeAsync(film, new QueueEncodeRequestDto(), _profileId, null);

        Assert.Equal(EncodeJobStatuses.Complete, job!.Status);
        Assert.Equal(4, job.OutputBytes);
        using (var connection = _database.CreateConnection())
        {
            Assert.Equal(mobile, connection.QuerySingle<string>("SELECT output_path FROM offline_variants WHERE asset_id = @film;", new { film }));
        }
        Assert.Null(await _state.LeaseNextEncodeJobAsync("engine"));
        Assert.Equal(0, _ffmpeg.Runs);
    }

    [Fact]
    public async Task ADownloadOfAFilmWhoseMobileVersionIsStillWaiting_StaysQueued_AndAsksForTheVersionNow()
    {
        var film = await SeedFilmAsync();
        await _versions.UpsertAsync(Row(film, MediaVersionLabels.Mobile, MediaVersionStates.Waiting, null, 480));

        var job = await _playback.QueueEncodeAsync(film, new QueueEncodeRequestDto(), _profileId, null);

        Assert.Equal(EncodeJobStatuses.Queued, job!.Status);
        Assert.Null(await _state.LeaseNextEncodeJobAsync("engine"));
        Assert.NotNull((await _versions.GetAsync(film, MediaVersionLabels.Mobile))!.MakeNowAt);
    }

    [Fact]
    public async Task ADownloadOfAFilmWithNoMobileVersion_StillQueuesItsOwnConversion()
    {
        var film = await SeedFilmAsync();

        var job = await _playback.QueueEncodeAsync(film, new QueueEncodeRequestDto(), _profileId, null);

        Assert.Equal(EncodeJobStatuses.Queued, job!.Status);
        Assert.Equal(job.Id, (await _state.LeaseNextEncodeJobAsync("engine"))!.Id);
    }

    [Fact]
    public async Task ADownloadedMobileCopy_IsMarkedUsed()
    {
        var film = await SeedFilmAsync();
        var mobile = await ReadyAsync(film, MediaVersionLabels.Mobile);

        await _playback.NoteOfflineDownloadAsync(mobile);

        Assert.NotNull((await _versions.GetAsync(film, MediaVersionLabels.Mobile))!.LastUsedAt);
    }

    // ── Seeding ─────────────────────────────────────────────────────────────

    private static MediaVersionRow Row(Guid asset, string label, string state, string? path, int height) => new(
        Guid.NewGuid(), asset, label, state, path, path is null ? 0 : 4, 0, path is null ? null : $"{height}p H.264", "en, stereo", "None", "en",
        DateTimeOffset.UtcNow, null, null, false, false, null, null, 0);

    private async Task<string> ReadyAsync(Guid asset, string label, int? height = null)
    {
        var path = Path.Combine(_root, $"{asset:N} - {label}.mp4");
        await File.WriteAllBytesAsync(path, [0, 1, 2, 3]);
        await _versions.UpsertAsync(Row(asset, label, MediaVersionStates.Ready, path, height ?? (label == MediaVersionLabels.High ? 1080 : 480)));
        return path;
    }

    /// <summary>A 4K HEVC film in an mkv: a phone that plays H.264 could not play it as it is, so without versions it would be converted live.</summary>
    private async Task<Guid> SeedFilmAsync()
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var hash = assetId.ToString("N");
        var path = Path.Combine(_root, $"{assetId:N}.mkv");
        await File.WriteAllBytesAsync(path, [0, 1, 2, 3]);
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("INSERT INTO works (id, media_type) VALUES (@workId, 'Movies');", new { workId });
            connection.Execute("INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);", new { editionId, workId });
            connection.Execute("""
                INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status)
                VALUES (@assetId, @editionId, @hash, @path, 'Normal');
                """, new { assetId, editionId, hash, path });
        }

        var probe = new MediaProbeResult
        {
            Duration = TimeSpan.FromSeconds(7200),
            VideoCodec = "hevc",
            AudioCodec = "eac3",
            Channels = 6,
            Width = 3840,
            Height = 2160,
            FileSizeBytes = 40_000_000_000,
        };
        await _state.StoreInspectionAsync(assetId, hash, 4, 7200, "mkv", JsonSerializer.Serialize(probe));
        return assetId;
    }

    /// <summary>Counts every ffmpeg start, so a test can prove no conversion began.</summary>
    private sealed class CountingFfmpeg : IFFmpegService
    {
        private int _runs;
        public int Runs => Volatile.Read(ref _runs);
        public string? FfmpegPath => null;
        public string? FfprobePath => null;
        public bool IsAvailable => false;
        public HardwareCapabilities HardwareCapabilities { get; } = new();
        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _runs);
            return Task.FromResult<MediaProbeResult?>(null);
        }

        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _runs);
            throw new NotSupportedException();
        }
    }

    private sealed class TestHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
