using System.Text.Json;
using Dapper;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>The settings, status and film actions behind the Mobile versions connection points (spec mobile-versions-of-films), on a real temp data store and config folder.</summary>
public sealed class MobileVersionStatusServiceTests : IDisposable
{
    // A Wednesday at 10:00: outside the default 1 AM to 5 AM hours.
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_mobile_versions_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly SpyResolver _folders = new();
    private readonly SpyMeasurementRunner _runner;
    private readonly TestClock _clock = new(Now);
    private readonly MediaVersionRepository _versions;
    private readonly ConversionSpeedMeasurementRepository _measurements;
    private readonly MobileVersionSettingsService _store;

    public MobileVersionStatusServiceTests()
    {
        Directory.CreateDirectory(ConfigDirectory);
        WriteLibraries(
            Library("Films", "Movies", "films", managed: true),
            Library("Old films", "Movies", "old-films", managed: false),
            Library("Books", "Books", "books", managed: true));
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(ConfigDirectory);
        _versions = new MediaVersionRepository(_database);
        _measurements = new ConversionSpeedMeasurementRepository(_database);
        _runner = new SpyMeasurementRunner(_measurements);
        _store = new MobileVersionSettingsService(_configuration, NullLogger<MobileVersionSettingsService>.Instance);
    }

    private string ConfigDirectory => Path.Combine(_root, "config");

    public void Dispose()
    {
        _database.Dispose();
        _configuration.Dispose();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A temp folder that cannot be removed is cleaned up by the operating system later.
        }
    }

    // ── The settings file ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithNoSettingsFile_TheDefaultsFromTheSpecApply()
    {
        var settings = await _store.LoadAsync(CancellationToken.None);

        Assert.Equal(MobileVersionSettings.Default, settings);
    }

    [Theory]
    [InlineData("config/mobile-versions.json")]
    [InlineData("docker/config/mobile-versions.json")]
    public async Task TheShippedSettingsFile_SaysExactlyTheDefaultsOfTheSpec(string relativePath)
    {
        File.Copy(Path.Combine(FindRepositoryRoot(), relativePath), Path.Combine(ConfigDirectory, "mobile-versions.json"));

        var settings = await _store.LoadAsync(CancellationToken.None);

        Assert.Equal(MobileVersionSettings.Default.ActiveHours, settings.ActiveHours);
        Assert.Equal(MobileVersionSettings.Default.Cleanup, settings.Cleanup);
        Assert.False(settings.High.Enabled);
        Assert.Empty(settings.High.Filters);
        Assert.Null(settings.PausedUntil);
        Assert.True(settings.Enabled);
        Assert.False(settings.AlsoWhenIdle);
        Assert.Equal(0.5, settings.BackgroundSlotShare);
        Assert.Equal(30, settings.Cleanup.UnusedDays);
    }

    [Fact]
    public async Task SavedSettings_AreKeptInTheConfigFile_AndComeBackTheSame()
    {
        var saved = new MobileVersionSettings
        {
            Enabled = false,
            ActiveHours = ActiveHoursGrid.FromEveryDay(22, 24).With(DayOfWeek.Saturday, 3, true),
            AlsoWhenIdle = true,
            PausedUntil = MobileVersionSettings.PausedUntilResumed,
            BackgroundSlotShare = 0.25,
            High = new HighVersionRules
            {
                Enabled = true,
                Filters = [new HighRuleFilter(HighRuleFilterKind.Genre, "Action"), new HighRuleFilter(HighRuleFilterKind.AddedInLastDays, Days: 60)],
            },
            Cleanup = new MobileVersionCleanupSettings { UnusedDays = 45, WarnDaysBefore = 5 },
        };

        await _store.SaveAsync(saved, CancellationToken.None);
        var loaded = await _store.LoadAsync(CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(ConfigDirectory, "mobile-versions.json")));
        Assert.Equal(saved.Enabled, loaded.Enabled);
        Assert.Equal(saved.ActiveHours, loaded.ActiveHours);
        Assert.Equal(saved.AlsoWhenIdle, loaded.AlsoWhenIdle);
        Assert.True(loaded.IsPausedUntilResumed);
        Assert.Equal(0.25, loaded.BackgroundSlotShare);
        Assert.Equal(saved.High.Filters, loaded.High.Filters.ToList());
        Assert.Equal(saved.Cleanup, loaded.Cleanup);
    }

    [Fact]
    public async Task SavingSettingsThatAreNotValid_IsRefused_AndChangesNothing()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.SaveAsync(new MobileVersionSettings { BackgroundSlotShare = 0 }, CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(ConfigDirectory, "mobile-versions.json")));
    }

    [Fact]
    public async Task AFileWithAnImpossibleHour_IsReportedAndTheDefaultsApplyUntilItIsFixed()
    {
        File.WriteAllText(
            Path.Combine(ConfigDirectory, "mobile-versions.json"),
            "{ \"enabled\": false, \"active_hours\": [ { \"day\": \"monday\", \"hours\": [99] } ] }");

        var settings = await _store.LoadAsync(CancellationToken.None);

        Assert.Equal(MobileVersionSettings.Default, settings);
    }

    // ── Settings through the service ────────────────────────────────────────────────────────────

    [Fact]
    public async Task SavingTheSettingsPage_NeverChangesAPauseThatIsInForce()
    {
        var service = Service();
        await service.PauseAsync(new MobileVersionPauseRequest { UntilResumed = true }, CancellationToken.None);
        var page = await service.GetSettingsAsync(CancellationToken.None);
        page.PausedUntilResumed = false;
        page.PausedUntil = null;
        page.AlsoWhenIdle = true;

        var result = await service.SaveSettingsAsync(page, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.AlsoWhenIdle);
        Assert.True(result.Value.PausedUntilResumed);
        Assert.True((await _store.LoadAsync(CancellationToken.None)).IsPausedUntilResumed);
    }

    [Fact]
    public async Task SavingSettingsThatAreNotValid_SaysInPlainWordsWhatIsWrong()
    {
        var page = await Service().GetSettingsAsync(CancellationToken.None);
        page.BackgroundSlotShare = 3;
        page.High.Filters = [new MobileVersionHighFilterDto { Kind = "colour" }];

        var result = await Service().SaveSettingsAsync(page, CancellationToken.None);

        Assert.Equal(MobileVersionFailure.Invalid, result.Failure);
        Assert.Contains("'colour' is not a rule for High versions.", result.Message);
        Assert.Contains("share of this computer", result.Message);
    }

    // ── Pause, resume, measure ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PausingForHours_ShowsPausedUntilThen_AndResumingEndsIt()
    {
        var service = Service();

        var paused = await service.PauseAsync(new MobileVersionPauseRequest { Hours = 4 }, CancellationToken.None);

        Assert.Equal("paused", paused.Value!.State);
        Assert.Equal(Now.AddHours(4), paused.Value.PausedUntil);
        Assert.Equal("Paused until 2 PM", paused.Value.StateText);

        var resumed = await service.ResumeAsync(CancellationToken.None);

        Assert.NotEqual("paused", resumed.State);
        Assert.Null(resumed.PausedUntil);
    }

    [Fact]
    public async Task APauseThatHasAlreadyEnded_NoLongerShowsAsPaused()
    {
        var service = Service();
        await service.PauseAsync(new MobileVersionPauseRequest { Hours = 1 }, CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(2));

        var status = await service.GetStatusAsync(CancellationToken.None);

        Assert.NotEqual("paused", status.State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(500)]
    public async Task APauseWithoutAUsefulNumberOfHours_IsRefused(int hours)
    {
        var result = await Service().PauseAsync(new MobileVersionPauseRequest { Hours = hours }, CancellationToken.None);

        Assert.Equal(MobileVersionFailure.Invalid, result.Failure);
    }

    [Fact]
    public async Task MeasuringAgain_AsksTheRunner_AndReturnsTheStatusAsItStands()
    {
        var status = await Service().RequestMeasurementAsync(CancellationToken.None);

        Assert.Equal(1, _runner.Requests);
        Assert.Equal("not_measured", status.State);
    }

    // ── Status ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ABrandNewLibrary_IsNotMeasured_SoNothingStartsAndNoEstimateIsGuessed()
    {
        var film = SeedFilm("Movies");
        await Service().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal("not_measured", status.State);
        Assert.Empty(status.Measurements);
        Assert.Null(status.EstimateMinutes);
        Assert.Equal(1, status.WaitingCount);
    }

    [Fact]
    public async Task AfterAMeasurement_TheStatusSaysWhenTheNextRunStarts_AndEstimatesFromTheMeasuredSpeed()
    {
        var film = SeedFilm("Movies", durationSeconds: 7_200);
        await Service().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.Mobile, 4, Now.AddDays(-1)));

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal("waiting", status.State);
        Assert.Equal("Waiting for 1:00 AM", status.StateText);
        // Two hours of film at 4 times real time, background work allowed half of that: 120 / (4 x 0.5) = 60 minutes.
        Assert.Equal(60, status.EstimateMinutes);
        var measurement = Assert.Single(status.Measurements);
        Assert.Equal((MobileVersionWire.LabelMobile, 4.0, Now.AddDays(-1)), (measurement.Quality, measurement.TimesRealTime, measurement.MeasuredAt));
    }

    [Fact]
    public async Task TheStatus_ReportsMeasuredSpeedWithDateAndSlotsPerQuality_AndTheSlotsComeFromTheSpeedNotTheCores()
    {
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.Mobile, 8.4, Now.AddDays(-2)));
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.High, 2.6, Now.AddDays(-2)));

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.False(status.NeedsMeasuring);
        Assert.Equal([MobileVersionWire.LabelMobile, MobileVersionWire.LabelHigh], status.Measurements.Select(m => m.Quality));
        // The share setting is one half by default: 8.4 times real time carries 8 conversions, half of them is 4; 2.6 carries 2, half is 1.
        Assert.Equal([4, 1], status.Measurements.Select(m => m.Slots));
        Assert.Equal([Now.AddDays(-2), Now.AddDays(-2)], status.Measurements.Select(m => m.MeasuredAt));
    }

    [Fact]
    public async Task AMeasurementFromOtherHardware_NoLongerCounts_SoTheComputerNeedsMeasuringAgain()
    {
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("old-card", "h264_nvenc", MediaVersionLabels.Mobile, 30, Now.AddDays(-9)));
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("old-card", "h264_nvenc", MediaVersionLabels.High, 10, Now.AddDays(-9)));

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal("not_measured", status.State);
        Assert.True(status.NeedsMeasuring);
        Assert.Empty(status.Measurements);
    }

    [Fact]
    public async Task WhileTheComputerIsBeingMeasured_TheStatusSaysCheckingThisComputer()
    {
        _runner.IsMeasuring = true;

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal(("measuring", "Checking this computer", true), (status.State, status.StateText, status.Measuring));
    }

    [Fact]
    public async Task InsideTheActiveHours_TheStatusSaysItIsRunning()
    {
        var film = SeedFilm("Movies");
        await Service().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.Mobile, 4, Now));
        _clock.Advance(TimeSpan.FromHours(16));

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal(("running", "Running until 5:00 AM"), (status.State, status.StateText));
    }

    [Fact]
    public async Task WhenEverythingIsMade_TheStatusSaysUpToDate_AndTurningItOffSaysOff()
    {
        var film = SeedFilm("Movies");
        await _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.Mobile, 4, Now));
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 700_000_000 });

        var upToDate = await Service().GetStatusAsync(CancellationToken.None);
        await _store.SaveAsync(MobileVersionSettings.Default with { Enabled = false }, CancellationToken.None);
        var off = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal(("up_to_date", 1, 700_000_000L), (upToDate.State, upToDate.DoneCount, upToDate.StorageUsedBytes));
        Assert.Equal(500L * 1024 * 1024 * 1024, upToDate.StorageLimitBytes);
        Assert.Equal("off", off.State);
    }

    [Fact]
    public async Task TheLibraryList_SaysOnOrOffForEachFilmLibrary_AndWhyOffIsOff()
    {
        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.Equal(["Films", "Old films"], status.Libraries.Select(library => library.Name));
        Assert.Equal((true, null), (status.Libraries[0].Enabled, status.Libraries[0].Reason));
        Assert.Equal((false, "folder is read-only"), (status.Libraries[1].Enabled, status.Libraries[1].Reason));
    }

    [Fact]
    public async Task WithFileWriteBackOff_NoLibraryIsOn_AndTheReasonSaysSo()
    {
        File.WriteAllText(Path.Combine(ConfigDirectory, "writeback.json"), "{ \"enabled\": false }");

        var status = await Service().GetStatusAsync(CancellationToken.None);

        Assert.All(status.Libraries.Where(library => library.Name == "Films"), library =>
            Assert.Equal((false, "file write-back is off"), (library.Enabled, library.Reason)));
    }

    [Fact]
    public async Task AtTheWarningLevel_TheStatusListsTheUnusedHighVersionsPlannedForRemoval()
    {
        _configuration.SaveTranscoding(new TranscodingSettings { ShadowStorageLimitGb = 1 });
        var old = SeedFilm("Movies");
        var recent = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(old.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with { SizeBytes = 900_000_000, CreatedAt = Now.AddDays(-80) });
        await _versions.UpsertAsync(Row(recent.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with { SizeBytes = 100_000_000, CreatedAt = Now.AddDays(-2) });

        var status = await Service().GetStatusAsync(CancellationToken.None);

        var warning = status.CleanupWarning!;
        var planned = Assert.Single(warning.PlannedRemovals);
        Assert.Equal((old.WorkId, old.AssetId, 900_000_000L), (planned.WorkId, planned.AssetId, planned.SizeBytes));
        Assert.Equal((1, 900_000_000L, Now.AddDays(3)), (warning.Count, warning.BytesToFree, warning.StartsAt));
    }

    [Fact]
    public async Task WithPlentyOfSpace_ThereIsNoCleanupWarning()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with { SizeBytes = 900_000_000, CreatedAt = Now.AddDays(-80) });

        Assert.Null((await Service().GetStatusAsync(CancellationToken.None)).CleanupWarning);
    }

    // ── A film's versions ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MakeNow_RecordsAWaitingMobileVersionAtTheFrontOfTheQueue()
    {
        var earlier = SeedFilm("Movies");
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(earlier.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var result = await Service().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);

        var version = Assert.Single(result.Value!.Versions);
        Assert.Equal((film.AssetId, "mobile", "waiting", 0), (result.Value.AssetId, version.Label, version.State, version.ProgressPct));
        Assert.Null(result.Value.ReadOnlyReason);
        var queue = await _versions.ListQueueAsync(10);
        Assert.Equal(film.AssetId, queue[0].AssetId);
        Assert.Equal(Now, queue[0].MakeNowAt);
    }

    [Fact]
    public async Task MakeNow_LeavesAReadyVersionAlone_AndRestartsAFailedOne()
    {
        var ready = SeedFilm("Movies");
        var failed = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(ready.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 700, ProgressPct = 100 });
        await _versions.UpsertAsync(Row(failed.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Failed) with { LastError = "No space", RetryCount = 2 });

        var stillReady = await Service().MakeNowAsync(ready.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);
        var again = await Service().MakeNowAsync(failed.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);

        Assert.Equal(("ready", 700L), (stillReady.Value!.Versions[0].State, stillReady.Value.Versions[0].SizeBytes));
        var restarted = again.Value!.Versions[0];
        Assert.Equal(("waiting", null), (restarted.State, restarted.LastError));
    }

    [Fact]
    public async Task MakeNow_ForAFilmInAReadOnlyFolder_SaysWhyAndRecordsNothing()
    {
        var film = SeedFilm("Movies", managed: false);

        var result = await Service().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);

        Assert.Equal(MobileVersionFailure.Conflict, result.Failure);
        Assert.Contains("folder is read-only", result.Message);
        Assert.Empty(await _versions.ListByAssetAsync(film.AssetId));
        Assert.Equal("folder is read-only", (await Service().GetFilmVersionsAsync(film.WorkId, CancellationToken.None)).Value!.ReadOnlyReason);
    }

    [Fact]
    public async Task ThingsThatAreNotFilms_AreNotFound_AndAnUnknownLabelIsRefused()
    {
        var book = SeedFilm("Books");
        var film = SeedFilm("Movies");

        Assert.Equal(MobileVersionFailure.NotFound, (await Service().GetFilmVersionsAsync(book.WorkId, CancellationToken.None)).Failure);
        Assert.Equal(MobileVersionFailure.NotFound, (await Service().MakeNowAsync(Guid.NewGuid(), new MakeMobileVersionNowRequest(), CancellationToken.None)).Failure);
        Assert.Equal(MobileVersionFailure.Invalid, (await Service().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest { Label = "medium" }, CancellationToken.None)).Failure);
    }

    [Fact]
    public async Task AddingAVersion_IsRefusedWhenTheFilmAlreadyHasIt_AndAllowedAgainAfterItWasRemoved()
    {
        var film = SeedFilm("Movies");

        var first = await Service().AddVersionAsync(film.WorkId, new AddFilmVersionRequest { Label = "high" }, CancellationToken.None);
        var second = await Service().AddVersionAsync(film.WorkId, new AddFilmVersionRequest { Label = "high" }, CancellationToken.None);
        await Service().RemoveAsync(film.WorkId, new RemoveFilmVersionRequest { Label = "high" }, CancellationToken.None);
        var afterRemoval = await Service().AddVersionAsync(film.WorkId, new AddFilmVersionRequest { Label = "high" }, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.Equal(MobileVersionFailure.Conflict, second.Failure);
        var high = Assert.Single(afterRemoval.Value!.Versions);
        Assert.Equal(("waiting", false), (high.State, high.RemovedOnPurpose));
    }

    [Fact]
    public async Task RemovingAVersion_IsRememberedAsOnPurpose_AndAMissingVersionIsNotFound()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));

        var removed = await Service().RemoveAsync(film.WorkId, new RemoveFilmVersionRequest { Label = "high" }, CancellationToken.None);
        var missing = await Service().RemoveAsync(film.WorkId, new RemoveFilmVersionRequest { Label = "mobile" }, CancellationToken.None);

        var version = Assert.Single(removed.Value!.Versions);
        Assert.Equal(("removed", true), (version.State, version.RemovedOnPurpose));
        Assert.Equal(MobileVersionFailure.NotFound, missing.Failure);
    }

    [Fact]
    public async Task KeepingAVersionForGood_IsShownOnTheFilm_AndCanBeUndone()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));

        var kept = await Service().KeepAsync(film.WorkId, new KeepFilmVersionRequest { Label = "high" }, CancellationToken.None);
        var undone = await Service().KeepAsync(film.WorkId, new KeepFilmVersionRequest { Label = "high", Keep = false }, CancellationToken.None);
        var missing = await Service().KeepAsync(film.WorkId, new KeepFilmVersionRequest { Label = "mobile" }, CancellationToken.None);

        Assert.True(kept.Value!.Versions[0].KeepForGood);
        Assert.False(undone.Value!.Versions[0].KeepForGood);
        Assert.Equal(MobileVersionFailure.NotFound, missing.Failure);
    }

    [Fact]
    public async Task AFilmsVersions_ListMobileFirst_WithWhatEachHolds()
    {
        var film = SeedFilm("Movies");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready) with { SizeBytes = 2_500, PictureSummary = "1080p" });
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { SizeBytes = 700, AudioSummary = "Stereo, English", SubtitleSummary = "English (text)" });

        var result = await Service().GetFilmVersionsAsync(film.WorkId, CancellationToken.None);

        Assert.Equal(["mobile", "high"], result.Value!.Versions.Select(version => version.Label));
        Assert.Equal(("Stereo, English", "English (text)"), (result.Value.Versions[0].Audio, result.Value.Versions[0].Subtitles));
        Assert.Equal("1080p", result.Value.Versions[1].Picture);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private MobileVersionStatusService Service() =>
        new(_store, _versions, _runner, _runner, _configuration, _folders, _clock, new NobodyBusy(), new StubKnownDevices(),
            new HighVersionRuleMatcher(_database, new EmptyProfiles(), _clock), new SpyJobControl(), new MobileVersionCleanupReader(_versions, _configuration));

    private static MediaVersionRow Row(Guid assetId, string label, string state) => new(
        Guid.NewGuid(), assetId, label, state, null, 0, 0, null, null, null, null, Now, null, null, false, false, null, null, 0);

    private (Guid WorkId, Guid AssetId) SeedFilm(string mediaType, bool managed = true, double? durationSeconds = null)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        var path = Path.Combine(_root, managed ? "films" : "old-films", $"{asset:N}.mkv");
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@work, @mediaType, 'standalone');", new { work, mediaType });
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root) VALUES (@asset, @edition, @hash, @path);",
            new { asset, edition, hash = asset.ToString("N"), path });
        if (durationSeconds is { } seconds)
        {
            connection.Execute(
                "INSERT INTO playback_inspection_cache(asset_id, source_hash, inspected_at, duration_secs) VALUES (@asset, 'h', @at, @seconds);",
                new { asset, at = Now.ToString("O"), seconds });
        }
        return (work, asset);
    }

    private void WriteLibraries(params LibraryFolderConfig[] libraries) =>
        File.WriteAllText(Path.Combine(ConfigDirectory, "libraries.json"), JsonSerializer.Serialize(new LibrariesConfiguration
        {
            Libraries = [.. libraries],
            StorageLocations = [new ServerStorageLocationConfig { Id = "media", Label = "Media", Path = _root, AllowWrite = true }],
        }));

    private LibraryFolderConfig Library(string name, string mediaType, string folder, bool managed) => new()
    {
        Id = Guid.NewGuid().ToString("D"),
        Name = name,
        Category = mediaType,
        Kind = LibraryKinds.Catalogued,
        Area = "watch",
        MediaTypes = [mediaType],
        Sources =
        [
            new LibrarySourceConfig
            {
                Id = Guid.NewGuid().ToString("D"),
                Path = Path.Combine(_root, folder),
                ManagementMode = managed ? LibrarySourceManagementModes.ManagedByTuvima : LibrarySourceManagementModes.ExistingLibrary,
                AccessMode = managed ? LibrarySourceAccessModes.Writable : LibrarySourceAccessModes.ReadOnly,
            },
        ],
    };

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaEngine.slnx")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }

    /// <summary>Nobody is watching and nothing is being scanned.</summary>
    private sealed class NobodyBusy : IMobileVersionActivity
    {
        public bool IsSomeonePlaying => false;

        public bool IsIngesting => false;

        public int RunningCount => 0;

        public bool RunNowActive => false;

        public void SetRunNow(bool active)
        {
        }
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Stands in for the speed measurement: this computer's fingerprint is "box", measuring is switched by the test, and it records what was asked.</summary>
    private sealed class SpyMeasurementRunner(ConversionSpeedMeasurementRepository measurements) : IMobileVersionMeasurementRunner, IMeasurementReadiness
    {
        public int Requests { get; private set; }

        public bool IsMeasuring { get; set; }

        public string CurrentFingerprint { get; set; } = "box";

        public Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(false);
        }

        public Task<MeasurementOutcome> MeasureAsync(CancellationToken cancellationToken) => Task.FromResult(MeasurementOutcome.Failed("spy"));

        public Task<bool> RemeasureIfHardwareChangedAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public async Task<MeasurementReadinessSnapshot> GetAsync(CancellationToken cancellationToken) =>
            MeasurementReadinessSnapshot.From(await measurements.ListAsync(cancellationToken), CurrentFingerprint, IsMeasuring);
    }

    /// <summary>Resolves a file under the "films" folder to a managed writable folder, and anything else to a read-only one.</summary>
    private sealed class SpyResolver : ILibraryFolderResolver
    {
        public LibraryFolderEntry? ResolveById(string libraryId) => null;

        public LibraryFolderEntry? ResolveForPath(string absolutePath) => ResolveSourceForPath(absolutePath)?.Library;

        public string? ResolveSourcePath(string absolutePath) => ResolveSourceForPath(absolutePath)?.Source.Path;

        public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath)
        {
            var managed = absolutePath.Contains($"{Path.DirectorySeparatorChar}films{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
            var otherFolder = absolutePath.Contains($"{Path.DirectorySeparatorChar}old-films{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
            if (!managed && !otherFolder)
            {
                return null;
            }
            return new ResolvedLibrarySource(
                new LibraryFolderEntry { Id = "films", Name = "Films" },
                new LibrarySourceEntry
                {
                    Id = "source",
                    Path = Path.GetDirectoryName(absolutePath) ?? string.Empty,
                    ManagementMode = managed ? LibrarySourceManagementModes.ManagedByTuvima : LibrarySourceManagementModes.ExistingLibrary,
                    AccessMode = managed ? LibrarySourceAccessModes.Writable : LibrarySourceAccessModes.ReadOnly,
                });
        }
    }
}
