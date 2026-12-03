using System.Text.Json;
using Dapper;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using MediaEngine.Storage.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>What a phone is told when it starts a cast session, from a real temp data store and stored inspection facts.</summary>
public sealed class CastSessionServiceTests : IAsyncLifetime
{
    private static readonly string[] PlaybackRead = [ApplicationPermissionIds.PlaybackRead.Value];

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_cast_sessions_{Guid.NewGuid():N}");
    private DatabaseConnection _database = null!;
    private CastSessionService _sessions = null!;
    private PlaybackCapabilitiesService _playback = null!;
    private CastAccessGrantService _grants = null!;
    private PlaybackStateRepository _state = null!;
    private PairedDevice _paired = null!;
    private IdentityRepository _identities = null!;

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

        var accounts = new AccountRepository(_database);
        var applications = new ApplicationRepository(_database);
        var identities = new IdentityRepository(_database);
        _identities = identities;
        var clients = new ClientAuthorizationRepository(_database);
        var protection = new EphemeralDataProtectionProvider();
        _paired = await PairedDevice.CreateAsync(_database, accounts, applications, DateTimeOffset.UtcNow);
        _grants = new CastAccessGrantService(protection, accounts, applications, clients, new PermissionRegistry(), identities: identities);

        var assets = new MediaAssetRepository(_database);
        var tracks = new TextTrackRepository(_database);
        var ffmpeg = new UnusedFfmpegService();
        var hls = new AdaptiveHlsService(
            new AdaptiveHlsPackageRepository(_database), assets, tracks, ffmpeg, configuration,
            new TestHostApplicationLifetime(), NullLogger<AdaptiveHlsService>.Instance);
        _state = new PlaybackStateRepository(_database);
        _playback = new PlaybackCapabilitiesService(
            assets, ffmpeg, _database, _state, new PlaybackSegmentRepository(_database), tracks,
            new AudiobookChapterTitleOverrideRepository(_database), new MediaTypeExtensionCatalog(), configuration, hls,
            new HlsAccessGrantService(protection, configuration, accounts, applications, identities, clients, new PermissionRegistry()),
            new HttpContextAccessor(), NullLogger<PlaybackCapabilitiesService>.Instance, TestFilmVersions.Create(_database));
        _sessions = new CastSessionService(_playback, hls, _grants, tracks, ffmpeg);
    }

    public Task DisposeAsync()
    {
        _database.Dispose();
        using (var pool = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_root, "library.db")}"))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task AnMp4WithH264AndAacIsOfferedAsADirectStreamWithAPosterAndAnExpiry()
    {
        var assetId = await SeedVideoAsync("film.mp4", "h264", "aac", 1080, durationSeconds: 5400);

        var session = await CreateAsync(assetId);

        Assert.NotNull(session);
        Assert.Equal(CastSessionStatuses.Ready, session.Status);
        Assert.Equal(PlaybackDeliveryModes.DirectStream, session.Delivery);
        Assert.Equal("video/mp4", session.ContentType);
        Assert.Matches($"^/cast/v1/[A-Za-z0-9_-]+/media$", session.MediaPath);
        Assert.Matches("^/cast/v1/[A-Za-z0-9_-]+/poster$", session.PosterPath);
        Assert.Equal(5400, session.DurationSeconds);
        Assert.NotNull(session.ExpiresAt);

        var grant = session.MediaPath!.Split('/')[3];
        var validation = await _grants.ValidateAsync(grant);
        Assert.Equal(assetId, validation?.AssetId);
        Assert.Null(validation?.PackageId);
    }

    [Fact]
    public async Task AnMkvIsNotSentAsItIsAndWithoutAConverterNothingPlayableIsOffered()
    {
        var assetId = await SeedVideoAsync("film.mkv", "h264", "aac", 1080, durationSeconds: 5400);

        var session = await CreateAsync(assetId);

        Assert.NotNull(session);
        Assert.Equal(CastSessionStatuses.Unavailable, session.Status);
        Assert.Equal(PlaybackDeliveryModes.Hls, session.Delivery);
        Assert.Null(session.MediaPath);
        Assert.Null(session.ExpiresAt);
        Assert.False(string.IsNullOrWhiteSpace(session.Message));
    }

    [Theory]
    [InlineData("hevc", "aac", 1080)]
    [InlineData("h264", "ac3", 1080)]
    [InlineData("h264", "aac", 2160)]
    public async Task CodecsOrSizesAReceiverCannotPlayAreNotSentAsTheyAre(string video, string audio, int height)
    {
        var assetId = await SeedVideoAsync("film.mp4", video, audio, height, durationSeconds: 3600);

        var session = await CreateAsync(assetId);

        Assert.Equal(PlaybackDeliveryModes.Hls, session!.Delivery);
        Assert.Null(session.MediaPath);
    }

    [Fact]
    public async Task ATitleWithoutStoredInspectionIsReportedAsNotReadyAndIssuesNoGrant()
    {
        var assetId = await SeedVideoAsync("fresh.mp4", null, null, 0, durationSeconds: 0);

        var session = await CreateAsync(assetId);

        Assert.Equal(CastSessionStatuses.Unavailable, session!.Status);
        Assert.Null(session.MediaPath);
        Assert.Null(session.ExpiresAt);
    }

    [Fact]
    public async Task AnUnknownTitleIsNull()
    {
        Assert.Null(await CreateAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task TheAnswerUsesTheAgreedWireNames()
    {
        var assetId = await SeedVideoAsync("film.mp4", "h264", "aac", 720, durationSeconds: 600);

        var json = JsonSerializer.Serialize(await CreateAsync(assetId));

        using var document = JsonDocument.Parse(json);
        Assert.Equal(
            ["assetId", "contentType", "delivery", "durationSeconds", "expiresAt", "mediaPath", "message", "posterPath", "resumeSeconds", "status", "textTracks"],
            document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task TheManifestSaysWhetherTheFileIsInTheVault_SoTheDashboardCanKeepItsTitleOutOfTheTabAndMediaControls()
    {
        var ordinary = await SeedVideoAsync("home.mp4", "h264", "aac", 1080, durationSeconds: 60);
        var vault = await SeedVideoAsync("private.mp4", "h264", "aac", 1080, durationSeconds: 60);
        await MoveIntoTheVaultAsync(vault);

        Assert.False((await _playback.BuildManifestAsync(ordinary, "web"))!.IsVault);
        Assert.True((await _playback.BuildManifestAsync(vault, "web"))!.IsVault);
    }

    [Fact]
    public async Task AskingForTheAdaptiveStream_SwitchesADirectPlayFileToHls_SoEveryAudioTrackCanBeChosen()
    {
        var assetId = await SeedVideoAsync("two-audio.mp4", "h264", "aac", 1080, durationSeconds: 3600);

        var ordinary = await _playback.BuildManifestAsync(assetId, "web");
        var adaptive = await _playback.BuildManifestAsync(assetId, "web", forceAdaptive: true);

        Assert.NotEqual(PlaybackDeliveryModes.Hls, ordinary!.RecommendedDelivery);
        Assert.Equal(PlaybackDeliveryModes.Hls, adaptive!.RecommendedDelivery);
    }

    [Fact]
    public async Task AHomeConnectionMeasuredSlowerThanTheFilm_GetsASmallerPicture_AndAnUnmeasuredOneDoesNot()
    {
        // About 10 Mbps: 4.5 GB over one hour.
        var assetId = await SeedVideoAsync("big.mp4", "h264", "aac", 1080, durationSeconds: 3600, fileSizeBytes: 4_500_000_000);
        var slow = new PlaybackConnectionContextDto { ConnectionPath = PlaybackConnectionPaths.Local, EstimatedBandwidthMbps = 3 };
        var unmeasured = new PlaybackConnectionContextDto { ConnectionPath = PlaybackConnectionPaths.Local };

        var capped = await _playback.BuildManifestAsync(assetId, "web", connection: slow, describeOnly: true);
        var direct = await _playback.BuildManifestAsync(assetId, "web", connection: unmeasured, describeOnly: true);

        Assert.Equal(PlaybackDeliveryModes.Hls, capped!.RecommendedDelivery);
        Assert.Contains("slower than the video", capped.ConversionReason, StringComparison.Ordinal);
        Assert.NotEqual(PlaybackDeliveryModes.Hls, direct!.RecommendedDelivery);
    }

    [Fact]
    public async Task ASubtitlesOnlyRead_NeverLooksAtOrStartsAConversion()
    {
        var assetId = await SeedVideoAsync("subtitles-only.mp4", "h264", "aac", 1080, durationSeconds: 3600);

        var manifest = await _playback.BuildManifestAsync(assetId, "web", forceAdaptive: true, describeOnly: true);

        Assert.Null(manifest!.HlsStatus);
        Assert.Null(manifest.HlsUrl);
    }

    [Fact]
    public async Task EachProfileResumesFromItsOwnPositionOnASharedTitle()
    {
        var assetId = await SeedVideoAsync("shared.mp4", "h264", "aac", 1080, durationSeconds: 7200);
        var watchedFor40Minutes = Guid.NewGuid();
        var watchedFor5Minutes = Guid.NewGuid();
        var neverWatched = Guid.NewGuid();
        SeedProgress(watchedFor40Minutes, assetId, positionSeconds: 2400, progressPct: 33.3, lastAccessed: "2026-10-01 10:00:00");
        // The other profile touched the title more recently: asset-only lookup would pick this row for everybody.
        SeedProgress(watchedFor5Minutes, assetId, positionSeconds: 300, progressPct: 4.2, lastAccessed: "2026-10-02 10:00:00");

        var first = await _playback.BuildManifestAsync(assetId, "web", watchedFor40Minutes);
        var second = await _playback.BuildManifestAsync(assetId, "web", watchedFor5Minutes);
        var third = await _playback.BuildManifestAsync(assetId, "web", neverWatched);

        Assert.Equal(2400, first!.Resume!.PositionSeconds);
        Assert.Equal(300, second!.Resume!.PositionSeconds);
        Assert.Null(third!.Resume);
    }

    [Fact]
    public async Task ManifestWithNoActiveProfileHasNoResumeEvenWhenOthersHaveProgress()
    {
        var assetId = await SeedVideoAsync("anon.mp4", "h264", "aac", 1080, durationSeconds: 7200);
        SeedProgress(Guid.NewGuid(), assetId, positionSeconds: 2400, progressPct: 33.3, lastAccessed: "2026-10-01 10:00:00");

        var withoutProfile = await _playback.BuildManifestAsync(assetId, "web", profileId: null);
        var emptyProfile = await _playback.BuildManifestAsync(assetId, "web", Guid.Empty);

        Assert.Null(withoutProfile!.Resume);
        Assert.Null(emptyProfile!.Resume);
    }

    [Fact]
    public async Task ACastSessionResumesFromThePairedDevicesProfileNotAnotherOne()
    {
        var assetId = await SeedVideoAsync("cast-shared.mp4", "h264", "aac", 1080, durationSeconds: 7200);
        var otherProfile = Guid.NewGuid();
        SeedProgress(_paired.Authority.ActiveProfileId!.Value, assetId, positionSeconds: 2400, progressPct: 33.3, lastAccessed: "2026-10-01 10:00:00");
        // The other profile touched the title more recently: asset-only lookup would pick this row for everybody.
        SeedProgress(otherProfile, assetId, positionSeconds: 300, progressPct: 4.2, lastAccessed: "2026-10-02 10:00:00");

        var session = await CreateAsync(assetId);

        Assert.Equal(2400, session!.ResumeSeconds);
    }

    [Fact]
    public async Task ACastSessionHasNoResumeWhenOnlyAnotherProfileWatchedTheTitle()
    {
        var assetId = await SeedVideoAsync("cast-unseen.mp4", "h264", "aac", 1080, durationSeconds: 7200);
        SeedProgress(Guid.NewGuid(), assetId, positionSeconds: 300, progressPct: 4.2, lastAccessed: "2026-10-02 10:00:00");

        var session = await CreateAsync(assetId);

        Assert.Equal(CastSessionStatuses.Ready, session!.Status);
        Assert.Null(session.ResumeSeconds);
    }

    [Fact]
    public async Task ACastPlanResumesPerProfileAndNotAtAllWithoutOne()
    {
        var assetId = await SeedVideoAsync("cast-plan.mp4", "h264", "aac", 1080, durationSeconds: 7200);
        var watchedFor40Minutes = Guid.NewGuid();
        var watchedFor5Minutes = Guid.NewGuid();
        SeedProgress(watchedFor40Minutes, assetId, positionSeconds: 2400, progressPct: 33.3, lastAccessed: "2026-10-01 10:00:00");
        SeedProgress(watchedFor5Minutes, assetId, positionSeconds: 300, progressPct: 4.2, lastAccessed: "2026-10-02 10:00:00");

        var first = await _playback.PlanCastAsync(assetId, watchedFor40Minutes);
        var second = await _playback.PlanCastAsync(assetId, watchedFor5Minutes);
        var unseen = await _playback.PlanCastAsync(assetId, Guid.NewGuid());
        var none = await _playback.PlanCastAsync(assetId, profileId: null);

        Assert.Equal(2400, first!.ResumeSeconds);
        Assert.Equal(300, second!.ResumeSeconds);
        Assert.Null(unseen!.ResumeSeconds);
        Assert.Null(none!.ResumeSeconds);
    }

    // ── A signed-in Dashboard session (the browser's own device picker) ─────────────────────────────

    [Fact]
    public async Task ASignedInDashboardSessionGetsASessionGrantForAVideo()
    {
        var assetId = await SeedVideoAsync("browser.mp4", "h264", "aac", 1080, durationSeconds: 5400);
        var signedIn = await SignInAsync();

        var session = await _sessions.CreateAsync(assetId, signedIn, null, []);

        Assert.Equal(CastSessionStatuses.Ready, session!.Status);
        Assert.Equal("video/mp4", session.ContentType);
        var validation = await _grants.ValidateAsync(session.MediaPath!.Split('/')[3]);
        Assert.Equal(assetId, validation?.AssetId);
        Assert.Equal(PrincipalKind.Human, validation?.Authority.PrincipalKind);
        Assert.Equal(signedIn.SessionId, validation?.Authority.SessionId);
    }

    [Fact]
    public async Task AnApplicationASetupCallerOrAnAnonymousCallerCannotStartACastSession()
    {
        var assetId = await SeedVideoAsync("refused.mp4", "h264", "aac", 1080, durationSeconds: 600);
        var application = new RequestAuthority(
            PrincipalKind.ServiceApplication, true, ApplicationId: _paired.Application.Id, ApplicationEnabled: true,
            ApplicationAuthorizationVersion: _paired.Application.AuthorizationVersion);

        foreach (var authority in new[]
        {
            application,
            new RequestAuthority(PrincipalKind.Setup, true),
            new RequestAuthority(PrincipalKind.HostRecovery, true),
            new RequestAuthority(PrincipalKind.Anonymous, false),
        })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _sessions.CreateAsync(assetId, authority, null, PlaybackRead));
        }
    }

    [Fact]
    public async Task AVaultVideoNeverCasts_OnEitherPath()
    {
        var assetId = await SeedVideoAsync("private-cast.mp4", "h264", "aac", 1080, durationSeconds: 600);
        await MoveIntoTheVaultAsync(assetId);
        var signedIn = await SignInAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _sessions.CreateAsync(assetId, _paired.Authority, _paired.Token.Id, PlaybackRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _sessions.CreateAsync(assetId, signedIn, null, []));
    }

    [Fact]
    public async Task AVaultSongNeverCasts_OnEitherPath()
    {
        var assetId = await SeedAudioAsync("private-song.mp3", "Music");
        await MoveIntoTheVaultAsync(assetId);
        var signedIn = await SignInAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _sessions.CreateAsync(assetId, _paired.Authority, _paired.Token.Id, PlaybackRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _sessions.CreateAsync(assetId, signedIn, null, []));
    }

    [Theory]
    [InlineData("song.mp3", "Music", "audio/mpeg")]
    [InlineData("song.flac", "Music", "audio/flac")]
    [InlineData("book.m4b", "Audiobooks", "audio/mp4")]
    [InlineData("book.m4a", "Audiobooks", "audio/mp4")]
    public async Task MusicAndAudiobooksCastAsTheFileItselfWithTheirOwnContentTypeAndNoSubtitles(string fileName, string mediaType, string contentType)
    {
        var assetId = await SeedAudioAsync(fileName, mediaType);
        var signedIn = await SignInAsync();

        var fromPhone = await _sessions.CreateAsync(assetId, _paired.Authority, _paired.Token.Id, PlaybackRead);
        var fromDashboard = await _sessions.CreateAsync(assetId, signedIn, null, []);

        foreach (var session in new[] { fromPhone, fromDashboard })
        {
            Assert.NotNull(session);
            Assert.Equal(CastSessionStatuses.Ready, session.Status);
            Assert.Equal(PlaybackDeliveryModes.DirectStream, session.Delivery);
            Assert.Equal(contentType, session.ContentType);
            Assert.Matches("^/cast/v1/[A-Za-z0-9_-]+/media$", session.MediaPath);
            Assert.Matches("^/cast/v1/[A-Za-z0-9_-]+/poster$", session.PosterPath);
            Assert.Empty(session.TextTracks);
            Assert.NotNull(session.ExpiresAt);
            Assert.Equal(assetId, (await _grants.ValidateAsync(session.MediaPath!.Split('/')[3]))?.AssetId);
        }
    }

    [Fact]
    public async Task ABookOrAPictureStillDoesNotCast()
    {
        var assetId = await SeedAudioAsync("novel.epub", "Books");

        var session = await _sessions.CreateAsync(assetId, _paired.Authority, _paired.Token.Id, PlaybackRead);

        Assert.Equal(CastSessionStatuses.Unavailable, session!.Status);
        Assert.Null(session.MediaPath);
    }

    [Fact]
    public async Task AVideoStillNeedsItsStoredInspectionBeforeACastGrantIsMade_ButAnAudioFileDoesNot()
    {
        var video = await SeedVideoAsync("uninspected.mp4", null, null, 0, durationSeconds: 0);
        var audio = await SeedAudioAsync("uninspected.mp3", "Music");

        Assert.Equal(CastSessionStatuses.Unavailable, (await _sessions.CreateAsync(video, _paired.Authority, _paired.Token.Id, PlaybackRead))!.Status);
        Assert.Equal(CastSessionStatuses.Ready, (await _sessions.CreateAsync(audio, _paired.Authority, _paired.Token.Id, PlaybackRead))!.Status);
    }

    private async Task<RequestAuthority> SignInAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var stamp = Guid.NewGuid().ToString("N");
        await _identities.UpsertAccountCredentialAsync(new AccountCredential
        {
            Id = Guid.NewGuid(),
            AccountId = _paired.Account.Id,
            Kind = AccountCredentialKind.Password,
            SecretHash = "not-a-real-hash",
            SecurityStamp = stamp,
            CreatedAt = now,
            UpdatedAt = now,
        });
        var session = new AuthSession
        {
            Id = Guid.NewGuid(),
            AccountId = _paired.Account.Id,
            ActiveProfileId = Profile.SeedProfileId,
            TokenHash = Guid.NewGuid().ToString("N"),
            DeviceId = "browser",
            DeviceName = "Browser",
            Client = "web",
            AuthenticationMethod = "Password",
            SecurityStamp = stamp,
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = now.AddDays(1),
        };
        await _identities.InsertSessionAsync(session);
        return new RequestAuthority(
            PrincipalKind.Human, true, _paired.Account.Id, Profile.SeedProfileId, SessionId: session.Id,
            AccountEnabled: true, ActiveProfileInUserHousehold: true,
            AccountAuthorizationVersion: _paired.Account.AuthorizationVersion,
            ProfileAuthorizationVersion: _paired.Authority.ProfileAuthorizationVersion);
    }

    private async Task MoveIntoTheVaultAsync(Guid vault)
    {
        var vaultLibrary = Guid.NewGuid().ToString("D");
        var now = DateTimeOffset.UtcNow;
        await new VaultLibraryRepository(_database).AddAsync(
            new MediaEngine.Domain.Contracts.VaultLibrary(vaultLibrary, MediaEngine.Domain.Contracts.VaultLookupSources.None, null, now, null, now, now));
        using var connection = _database.CreateConnection();
        // The data store refuses to move an existing file into a Vault, so the same file is entered again as a Vault file.
        connection.Execute(
            """
            CREATE TEMP TABLE vault_copy AS SELECT id, edition_id, content_hash, file_path_root FROM media_assets WHERE id = @vault;
            DELETE FROM media_assets WHERE id = @vault;
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status, library_id)
            SELECT id, edition_id, content_hash, file_path_root, 'Normal', @vaultLibrary FROM vault_copy;
            DROP TABLE vault_copy;
            """,
            new { vault, vaultLibrary });
    }

    private async Task<Guid> SeedAudioAsync(string fileName, string mediaType)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var path = Path.Combine(_root, fileName);
        await File.WriteAllBytesAsync(path, [0, 1, 2, 3]);
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works (id, media_type) VALUES (@workId, @mediaType);", new { workId, mediaType });
        connection.Execute("INSERT INTO editions (id, work_id) VALUES (@editionId, @workId);", new { editionId, workId });
        connection.Execute("""
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, status)
            VALUES (@assetId, @editionId, @hash, @path, 'Normal');
            """, new { assetId, editionId, hash = assetId.ToString("N"), path });
        return assetId;
    }

    private Task<CastSessionDto?> CreateAsync(Guid assetId) =>
        _sessions.CreateAsync(assetId, _paired.Authority, _paired.Token.Id, PlaybackRead);

    private void SeedProgress(Guid profileId, Guid assetId, double positionSeconds, double progressPct, string lastAccessed)
    {
        using var connection = _database.CreateConnection();
        connection.Execute("""
            INSERT INTO user_states (user_id, asset_id, progress_pct, last_accessed, extended_properties)
            VALUES (@profileId, @assetId, @progressPct, @lastAccessed, @extended);
            """,
            new
            {
                profileId,
                assetId,
                progressPct,
                lastAccessed,
                extended = JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["position_seconds"] = positionSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }),
            });
    }

    private async Task<Guid> SeedVideoAsync(string fileName, string? video, string? audio, int height, double durationSeconds, long fileSizeBytes = 0)
    {
        var workId = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var hash = assetId.ToString("N");
        var path = Path.Combine(_root, fileName);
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

        if (video is not null)
        {
            var probe = new MediaProbeResult
            {
                Duration = TimeSpan.FromSeconds(durationSeconds),
                VideoCodec = video,
                AudioCodec = audio,
                Width = height * 16 / 9,
                Height = height,
                FileSizeBytes = fileSizeBytes,
            };
            await _state.StoreInspectionAsync(
                assetId, hash, 4, durationSeconds, Path.GetExtension(fileName).TrimStart('.'), JsonSerializer.Serialize(probe));
        }

        return assetId;
    }

    private sealed class UnusedFfmpegService : IFFmpegService
    {
        public string? FfmpegPath => null;
        public string? FfprobePath => null;
        public bool IsAvailable => false;
        public HardwareCapabilities HardwareCapabilities { get; } = new();
        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) =>
            Task.FromResult<MediaProbeResult?>(null);
        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
