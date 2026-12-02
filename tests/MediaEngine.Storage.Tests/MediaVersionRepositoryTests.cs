using Dapper;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Storage.Tests;

/// <summary>The data store side of automatic mobile versions of films (spec mobile-versions-of-films): the smaller copies beside a film and the speed measurements.</summary>
public sealed class MediaVersionRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_media_versions_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly MediaVersionRepository _versions;

    public MediaVersionRepositoryTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _versions = new MediaVersionRepository(_database);
    }

    [Fact]
    public async Task AVersion_IsSavedAndRead_AndSavingAgainForTheSameLabelReplacesItKeepingItsId()
    {
        var film = SeedFilm("Movies");
        var first = Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting);
        await _versions.UpsertAsync(first);

        await _versions.UpsertAsync(first with
        {
            Id = Guid.NewGuid(),
            State = MediaVersionStates.Ready,
            Path = "/films/Dune (2021) - Mobile.mp4",
            SizeBytes = 700_000_000,
            ProgressPct = 100,
            PictureSummary = "540p, normal colour",
            AudioSummary = "Stereo, English",
            SubtitleSummary = "English (text)",
            AudioLanguage = "en",
            CreatedAt = Now.AddDays(5),
        });

        var stored = Assert.Single(await _versions.ListByAssetAsync(film.AssetId));
        Assert.Equal(first.Id, stored.Id);
        Assert.Equal(first.CreatedAt, stored.CreatedAt);
        Assert.Equal(MediaVersionStates.Ready, stored.State);
        Assert.Equal(700_000_000, stored.SizeBytes);
        Assert.Equal("Stereo, English", stored.AudioSummary);
        Assert.Equal("en", stored.AudioLanguage);
    }

    [Fact]
    public async Task AFilesVersions_AreListedMobileFirst_AndAlsoFoundThroughTheirWork()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready));

        Assert.Equal([MediaVersionLabels.Mobile, MediaVersionLabels.High], (await _versions.ListByAssetAsync(film.AssetId)).Select(row => row.Label));
        Assert.Equal(2, (await _versions.ListByWorkAsync(film.WorkId)).Count);
        Assert.Empty(await _versions.ListByWorkAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task AVersionWithAnUnknownLabelOrState_IsRefused()
    {
        var film = SeedFilm("Movies");

        await Assert.ThrowsAnyAsync<Exception>(() => _versions.UpsertAsync(Row(film.AssetId, "medium", MediaVersionStates.Waiting)));
        await Assert.ThrowsAnyAsync<Exception>(() => _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, "baking")));
    }

    [Fact]
    public async Task AVersionForAFileThatNoLongerExists_IsNotKept_AndGoesWithItsFile()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => _versions.UpsertAsync(Row(Guid.NewGuid(), MediaVersionLabels.Mobile, MediaVersionStates.Waiting)));

        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready));
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("DELETE FROM media_assets WHERE id = @id;", new { id = film.AssetId });
        }

        Assert.Empty(await _versions.ListByAssetAsync(film.AssetId));
    }

    [Fact]
    public async Task ListingByStateAndLabel_ReturnsOnlyWhatMatches_OldestFirst()
    {
        var one = SeedFilm("Movies");
        var two = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(one.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { CreatedAt = Now });
        await _versions.UpsertAsync(Row(two.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting) with { CreatedAt = Now.AddMinutes(1) });
        await _versions.UpsertAsync(Row(two.AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting) with { CreatedAt = Now.AddMinutes(2) });

        Assert.Equal(3, (await _versions.ListAsync(null, null, 100)).Count);
        Assert.Equal([two.AssetId, two.AssetId], (await _versions.ListAsync(MediaVersionStates.Waiting, null, 100)).Select(row => row.AssetId));
        Assert.Equal([MediaVersionLabels.High], (await _versions.ListAsync(MediaVersionStates.Waiting, MediaVersionLabels.High, 100)).Select(row => row.Label));
        Assert.Single(await _versions.ListAsync(null, null, 1));
    }

    [Fact]
    public async Task TheQueue_PutsWhatAPersonAskedForNowFirst_ThenMobileBeforeHigh_NewestFirst()
    {
        var films = Enumerable.Range(0, 4).Select(_ => SeedFilm("Movies")).ToList();
        await _versions.UpsertAsync(Row(films[0].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting) with { CreatedAt = Now });
        await _versions.UpsertAsync(Row(films[1].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting) with { CreatedAt = Now.AddHours(1) });
        await _versions.UpsertAsync(Row(films[2].AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting) with { CreatedAt = Now.AddHours(2) });
        await _versions.UpsertAsync(Row(films[3].AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting) with { CreatedAt = Now.AddHours(3), MakeNowAt = Now.AddHours(4) });
        await _versions.UpsertAsync(Row(films[0].AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));

        var queue = await _versions.ListQueueAsync(10);

        Assert.Equal([films[3].AssetId, films[1].AssetId, films[0].AssetId, films[2].AssetId], queue.Select(row => row.AssetId));
    }

    [Fact]
    public async Task TheReadyExtras_ComeWithTheirFilm()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready));

        var extra = Assert.Single(await _versions.ListReadyExtrasAsync());

        Assert.Equal((film.WorkId, MediaVersionLabels.High), (extra.WorkId, extra.Version.Label));
    }

    [Fact]
    public async Task MarkingAVersionUsed_KeepingItForGood_AndRemovingItOnPurpose_AreRemembered()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));

        await _versions.MarkUsedAsync(film.AssetId, MediaVersionLabels.High, Now.AddDays(3));
        Assert.True(await _versions.SetKeepForGoodAsync(film.AssetId, MediaVersionLabels.High, true));
        var kept = await _versions.GetAsync(film.AssetId, MediaVersionLabels.High);
        Assert.Equal(Now.AddDays(3), kept!.LastUsedAt);
        Assert.True(kept.KeepForGood);

        Assert.True(await _versions.SetRemovedAsync(film.AssetId, MediaVersionLabels.High, onPurpose: true));
        var removed = await _versions.GetAsync(film.AssetId, MediaVersionLabels.High);
        Assert.Equal(MediaVersionStates.Removed, removed!.State);
        Assert.True(removed.RemovedOnPurpose);

        Assert.False(await _versions.SetRemovedAsync(film.AssetId, MediaVersionLabels.Mobile, onPurpose: true));
        Assert.False(await _versions.SetKeepForGoodAsync(film.AssetId, MediaVersionLabels.Mobile, true));
    }

    [Fact]
    public async Task TheStateOfAVersion_MovesWithItsProgressAndPlainReason()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        await _versions.SetStateAsync(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Preparing, 35, null);
        Assert.Equal((MediaVersionStates.Preparing, 35), Pair(await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile)));

        await _versions.SetStateAsync(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Failed, 250, "Not enough space");
        var failed = await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile);
        Assert.Equal((MediaVersionStates.Failed, 100), Pair(failed));
        Assert.Equal("Not enough space", failed!.LastError);
    }

    [Fact]
    public async Task TheCounts_SayHowManyAreDoneWaitingAndFailed_AndHowMuchSpaceEachLabelTakes()
    {
        var films = Enumerable.Range(0, 5).Select(_ => SeedFilm("Movies")).ToList();
        await _versions.UpsertAsync(Row(films[0].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 700 });
        await _versions.UpsertAsync(Row(films[1].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 300 });
        await _versions.UpsertAsync(Row(films[2].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        await _versions.UpsertAsync(Row(films[3].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Preparing));
        await _versions.UpsertAsync(Row(films[4].AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Failed));
        await _versions.UpsertAsync(Row(films[0].AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with { SizeBytes = 2_500 });
        await _versions.UpsertAsync(Row(films[1].AssetId, MediaVersionLabels.High, MediaVersionStates.Removed) with { SizeBytes = 9_999 });

        var summary = await _versions.GetSummaryAsync();

        var mobile = Assert.Single(summary, row => row.Label == MediaVersionLabels.Mobile);
        Assert.Equal((2, 2, 1, 1_000L), (mobile.Done, mobile.Waiting, mobile.Failed, mobile.ReadyBytes));
        var high = Assert.Single(summary, row => row.Label == MediaVersionLabels.High);
        Assert.Equal((1, 0, 0, 2_500L), (high.Done, high.Waiting, high.Failed, high.ReadyBytes));
    }

    [Fact]
    public async Task ThePendingRunningTime_AddsUpTheFilmsStillToDo_AndNotesHowManyHaveNoKnownLength()
    {
        var known = SeedFilm("Movies");
        var unknown = SeedFilm("Movies");
        var done = SeedFilm("Movies");
        using (var connection = _database.CreateConnection())
        {
            foreach (var (asset, seconds) in new[] { (known.AssetId, 7_200.0), (done.AssetId, 3_600.0) })
            {
                connection.Execute(
                    "INSERT INTO playback_inspection_cache(asset_id, source_hash, inspected_at, duration_secs) VALUES (@asset, 'h', @at, @seconds);",
                    new { asset, at = Now.ToString("O"), seconds });
            }
        }
        await _versions.UpsertAsync(Row(known.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        await _versions.UpsertAsync(Row(unknown.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Preparing));
        await _versions.UpsertAsync(Row(done.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready));

        var pending = Assert.Single(await _versions.GetPendingDurationsAsync());

        Assert.Equal((MediaVersionLabels.Mobile, 2, 1, 7_200.0), (pending.Label, pending.Films, pending.FilmsWithKnownLength, pending.TotalSeconds));
    }

    [Fact]
    public async Task TheFilmFile_IsFoundOnlyForAFilm()
    {
        var film = SeedFilm("Movies");
        var book = SeedFilm("Books");
        var empty = Guid.NewGuid();
        using (var connection = _database.CreateConnection())
        {
            connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@empty, 'Movies', 'standalone');", new { empty });
        }

        var found = await _versions.FindFilmFileAsync(film.WorkId);
        Assert.Equal(film.AssetId, found!.AssetId);
        Assert.EndsWith(".mkv", found.FilePath);
        Assert.Null(await _versions.FindFilmFileAsync(book.WorkId));
        Assert.Null(await _versions.FindFilmFileAsync(empty));
        Assert.Null(await _versions.FindFilmFileAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task ASpeedMeasurement_IsKeptPerComputerEncoderAndQuality_AndMeasuringAgainReplacesIt()
    {
        var measurements = new ConversionSpeedMeasurementRepository(_database);

        await measurements.SaveAsync(new ConversionSpeedMeasurementRow("box-1", "h264_nvenc", MediaVersionLabels.Mobile, 6.5, Now));
        await measurements.SaveAsync(new ConversionSpeedMeasurementRow("box-1", "h264_nvenc", MediaVersionLabels.High, 3.0, Now.AddMinutes(1)));
        await measurements.SaveAsync(new ConversionSpeedMeasurementRow("box-1", "h264_nvenc", MediaVersionLabels.Mobile, 8.0, Now.AddMinutes(2)));

        var stored = await measurements.ListAsync();

        Assert.Equal(2, stored.Count);
        var mobile = Assert.Single(stored, row => row.Quality == MediaVersionLabels.Mobile);
        Assert.Equal((8.0, Now.AddMinutes(2)), (mobile.TimesRealTime, mobile.MeasuredAt));
        Assert.Equal(MediaVersionLabels.Mobile, stored[0].Quality);
    }

    private static (string State, int Progress) Pair(MediaVersionRow? row) => (row!.State, row.ProgressPct);

    private static MediaVersionRow Row(Guid assetId, string label, string state) => new(
        Guid.NewGuid(), assetId, label, state, null, 0, 0, null, null, null, null, Now, null, null, false, false, null, null, 0);

    private (Guid WorkId, Guid AssetId) SeedFilm(string mediaType)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@work, @mediaType, 'standalone');", new { work, mediaType });
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);",
            new { asset, edition, hash = asset.ToString("N"), path = $"/films/{asset:N}.mkv" });
        return (work, asset);
    }

    public void Dispose()
    {
        _database.Dispose();
        try { File.Delete(_databasePath); }
        catch (IOException) { }
    }
}
