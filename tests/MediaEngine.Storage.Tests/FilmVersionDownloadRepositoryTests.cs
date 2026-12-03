using Dapper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Storage.Tests;

/// <summary>
/// A phone's download of a film is handed the film's own Mobile version instead of converting it a second time, and a version used by a
/// connected device is known as such (mobile-versions-of-films WP11).
/// </summary>
public sealed class FilmVersionDownloadRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_film_version_downloads_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly PlaybackStateRepository _state;
    private readonly MediaVersionRepository _versions;

    public FilmVersionDownloadRepositoryTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _state = new PlaybackStateRepository(_database);
        _versions = new MediaVersionRepository(_database);
    }

    [Fact]
    public async Task ADownloadOfAFilmWithAReadyMobileVersion_IsCompletedAtOnce_WithoutConvertingAnything()
    {
        var film = SeedFilm();
        var path = await ReadyMobileAsync(film);
        var job = await _state.QueueEncodeJobAsync(film, "mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());

        var done = await _state.CompleteJobsFromReadyFilmVersionsAsync(job.Id);

        Assert.Equal([job.Id], done);
        var completed = Assert.Single(await _state.ListEncodeJobsAsync());
        Assert.Equal(EncodeJobStatuses.Complete, completed.Status);
        Assert.Equal(11, completed.OutputBytes);
        Assert.Null(completed.ExpiresAt);
        Assert.Null(await _state.LeaseNextEncodeJobAsync("engine"));
        var variant = Assert.Single(await _state.ListOfflineVariantsAsync(film, "hash"));
        Assert.Equal(OfflineVariantStatuses.Ready, variant.Status);
        Assert.Equal("mp4", variant.Container);
        Assert.Equal("h264", variant.VideoCodec);
        Assert.Equal(480, variant.Height);
        Assert.NotNull(variant.DownloadUrl);
        Assert.Equal(path, (await _state.GetOfflineVariantFileAsync(film, variant.Id))!.OutputPath);
    }

    [Fact]
    public async Task ADownloadOfAFilmWhoseMobileVersionIsStillBeingMade_WaitsInsteadOfConverting_AndIsHandedTheCopyWhenItIsReady()
    {
        var film = SeedFilm();
        await _versions.UpsertAsync(Row(film, MediaVersionStates.Preparing, null));
        var job = await _state.QueueEncodeJobAsync(film, "mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());

        Assert.Null(await _state.LeaseNextEncodeJobAsync("engine"));
        Assert.Empty(await _state.CompleteJobsFromReadyFilmVersionsAsync(job.Id));
        Assert.Equal(EncodeJobStatuses.Queued, Assert.Single(await _state.ListEncodeJobsAsync()).Status);

        await ReadyMobileAsync(film);
        var handedOut = await _state.CompleteJobsFromReadyFilmVersionsAsync();

        Assert.Equal([job.Id], handedOut);
        Assert.Equal(EncodeJobStatuses.Complete, Assert.Single(await _state.ListEncodeJobsAsync()).Status);
    }

    [Fact]
    public async Task ADownloadOfAFilmWithNoMobileVersion_StillConvertsAsItAlwaysDid()
    {
        var film = SeedFilm();
        var job = await _state.QueueEncodeJobAsync(film, "mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());

        Assert.Empty(await _state.CompleteJobsFromReadyFilmVersionsAsync(job.Id));
        var leased = await _state.LeaseNextEncodeJobAsync("engine");

        Assert.Equal(job.Id, leased!.Id);
    }

    [Fact]
    public async Task AFailedMobileVersion_DoesNotKeepTheDownloadWaiting()
    {
        var film = SeedFilm();
        await _versions.UpsertAsync(Row(film, MediaVersionStates.Failed, null));
        var job = await _state.QueueEncodeJobAsync(film, "mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(job.Id, (await _state.LeaseNextEncodeJobAsync("engine"))!.Id);
    }

    [Fact]
    public async Task OtherCopies_AreNeverHandedTheMobileFile()
    {
        var film = SeedFilm();
        await ReadyMobileAsync(film);
        var audio = await _state.QueueEncodeJobAsync(film, "audio-mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());

        Assert.Empty(await _state.CompleteJobsFromReadyFilmVersionsAsync(audio.Id));
        Assert.Equal(audio.Id, (await _state.LeaseNextEncodeJobAsync("engine"))!.Id);
    }

    [Fact]
    public async Task AMobileFileThatIsGoneFromDisk_IsNotHandedOut()
    {
        var film = SeedFilm();
        var path = await ReadyMobileAsync(film);
        File.Delete(path);
        var job = await _state.QueueEncodeJobAsync(film, "mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());

        Assert.Empty(await _state.CompleteJobsFromReadyFilmVersionsAsync(job.Id));
    }

    [Fact]
    public async Task AskingForAWaitingVersion_MovesItToTheFrontOfTheQueue_AndAnyOtherStateIsLeftAlone()
    {
        var waiting = SeedFilm();
        var ready = SeedFilm();
        await _versions.UpsertAsync(Row(waiting, MediaVersionStates.Waiting, null));
        await ReadyMobileAsync(ready);

        Assert.True(await _versions.SetMakeNowAsync(waiting, MediaVersionLabels.Mobile, Now));
        Assert.False(await _versions.SetMakeNowAsync(waiting, MediaVersionLabels.Mobile, Now.AddMinutes(5)));
        Assert.False(await _versions.SetMakeNowAsync(ready, MediaVersionLabels.Mobile, Now));
        Assert.Equal(Now, (await _versions.GetAsync(waiting, MediaVersionLabels.Mobile))!.MakeNowAt);
        Assert.Null((await _versions.GetAsync(ready, MediaVersionLabels.Mobile))!.MakeNowAt);
    }

    [Fact]
    public async Task ADownloadMarksTheVersionAtThatFileAsUsed_AndOnlyThatOne()
    {
        var one = SeedFilm();
        var two = SeedFilm();
        var path = await ReadyMobileAsync(one);
        await ReadyMobileAsync(two);

        await _versions.MarkUsedByPathAsync(path.ToUpperInvariant(), Now);

        Assert.Equal(Now, (await _versions.GetAsync(one, MediaVersionLabels.Mobile))!.LastUsedAt);
        Assert.Null((await _versions.GetAsync(two, MediaVersionLabels.Mobile))!.LastUsedAt);
    }

    [Fact]
    public async Task AVersionThatAConnectedDeviceHolds_IsListedAsOnADevice_AndOneItDoesNotHoldIsNot()
    {
        var held = SeedFilm();
        var other = SeedFilm();
        await ReadyMobileAsync(held);
        await ReadyMobileAsync(other);
        var job = await _state.QueueEncodeJobAsync(held, "mobile", "hash", null, Guid.NewGuid(), Guid.NewGuid());
        await _state.CompleteJobsFromReadyFilmVersionsAsync(job.Id);
        Assert.Empty(await _versions.ListOnConnectedDeviceAsync());

        var variant = Assert.Single(await _state.ListOfflineVariantsAsync(held, "hash"));
        AddDeviceDownload(held, variant.Id);

        var onDevice = Assert.Single(await _versions.ListOnConnectedDeviceAsync());
        Assert.Equal((held, MediaVersionLabels.Mobile), onDevice);
    }

    private Guid SeedFilm()
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@work, 'Movies', 'standalone');", new { work });
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, status) VALUES (@asset, @edition, @hash, @path, 'Normal');",
            new { asset, edition, hash = asset.ToString("N"), path = Path.Combine(_root, $"{asset:N}.mkv") });
        return asset;
    }

    private async Task<string> ReadyMobileAsync(Guid asset)
    {
        var path = Path.Combine(_root, $"{asset:N} - Mobile.mp4");
        await File.WriteAllTextAsync(path, "mobile copy");
        await _versions.UpsertAsync(Row(asset, MediaVersionStates.Ready, path));
        return path;
    }

    private static MediaVersionRow Row(Guid asset, string state, string? path) => new(
        Guid.NewGuid(), asset, MediaVersionLabels.Mobile, state, path, path is null ? 0 : 11, 0, path is null ? null : "480p H.264", null, null, "en",
        Now, null, null, false, false, null, null, 0);

    private void AddDeviceDownload(Guid asset, Guid variant)
    {
        var device = Guid.NewGuid();
        var profile = MediaEngine.Domain.Aggregates.Profile.SeedProfileId;
        using var connection = _database.CreateConnection();
        // Foreign keys are enforced on every connection, so the device row needs a real application.
        connection.Execute("PRAGMA foreign_keys = OFF;");
        connection.Execute(
            """
            INSERT INTO client_devices (id, application_id, account_id, profile_id, device_name, device_class, client_id, client_name, client_version, scopes, created_at, last_seen_at)
            SELECT @device, id, @account, @profile, 'Phone', 'mobile', 'client', 'Client', '1', 'downloads.read', @now, @now FROM applications LIMIT 1;
            """,
            new { device, account = Guid.NewGuid(), profile, now = Now.ToString("O") });
        connection.Execute("PRAGMA foreign_keys = ON;");
        connection.Execute(
            """
            INSERT INTO device_downloads (device_id, profile_id, asset_id, variant_id, stored_bytes, stored_at, updated_at)
            VALUES (@device, @profile, @asset, @variant, 11, @now, @now);
            """,
            new { device, profile, asset, variant, now = Now.ToString("O") });
    }

    public void Dispose()
    {
        _database.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { /* SQLite pooling can retain the temporary database. */ }
    }
}
