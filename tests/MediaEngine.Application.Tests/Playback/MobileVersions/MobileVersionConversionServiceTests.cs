using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using MediaEngine.Application.Playback;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Videos;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// Automatic mobile versions of films (spec mobile-versions-of-films WP3, WP4, WP8): a new film queues itself, conversion follows the schedule, Pause and
/// the measurement, works in pieces that stop and resume, and a copy found beside a film is attached. Real temp data store and config folder; the video
/// tool is a hand-written spy that writes the files the real one would.
/// </summary>
public sealed class MobileVersionConversionServiceTests : IDisposable
{
    // A Wednesday at 02:00: inside the default 1 AM to 5 AM hours. Daytime is outside them.
    private static readonly DateTimeOffset InWindow = new(2026, 12, 2, 2, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Daytime = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_mobile_conversion_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly MediaVersionRepository _versions;
    private readonly ConversionSpeedMeasurementRepository _measurements;
    private readonly MobileVersionSettingsService _store;
    private readonly MediaAssetRepository _assets;
    private readonly SpyResolver _folders = new();
    private readonly StubReadiness _readiness;
    private readonly TestClock _clock = new(InWindow);
    private readonly PlaybackActivityRegistry _registry;
    private readonly MobileVersionActivity _activity;
    private readonly EncodeSlotGate _slots = new(() => 2);
    private readonly ScriptedFfmpeg _ffmpeg = new();
    private readonly SpyProcesses _processes = new();
    private int _films;

    public MobileVersionConversionServiceTests()
    {
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(Path.Combine(_root, "films"));
        Directory.CreateDirectory(Path.Combine(_root, "old-films"));
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(ConfigDirectory);
        _configuration.SaveCore(new CoreConfiguration { LibraryRoot = _root });
        _versions = new MediaVersionRepository(_database);
        _measurements = new ConversionSpeedMeasurementRepository(_database);
        _store = new MobileVersionSettingsService(_configuration, NullLogger<MobileVersionSettingsService>.Instance);
        _assets = new MediaAssetRepository(_database);
        _readiness = new StubReadiness(_measurements);
        _registry = new PlaybackActivityRegistry(_clock);
        _activity = new MobileVersionActivity(_clock, _registry, new IdleIngestion());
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

    // ── A new film queues itself ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewFilmInAManagedFolder_QueuesItselfWithAWaitingMobileVersion_DatedByWhenItWasAdded()
    {
        var film = SeedFilm(presentedAt: Daytime.AddDays(-3));

        var added = await Queueing().QueueNewFilmsAsync(CancellationToken.None);

        Assert.Equal(1, added);
        var row = (await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile))!;
        Assert.Equal((MediaVersionStates.Waiting, null), (row.State, row.MakeNowAt));
        Assert.Equal(Daytime.AddDays(-3), row.CreatedAt);
        Assert.Equal(0, await Queueing().QueueNewFilmsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task TheQueue_HoldsTheNewestFilmFirst_AndAllMobileBeforeAnyHigh()
    {
        var older = SeedFilm(presentedAt: Daytime.AddDays(-30));
        var newer = SeedFilm(presentedAt: Daytime.AddDays(-1));
        await _versions.UpsertAsync(Row(older.AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting) with { CreatedAt = Daytime });

        await Queueing().QueueNewFilmsAsync(CancellationToken.None);

        var queue = await _versions.ListQueueAsync(10);
        Assert.Equal(
            [(newer.AssetId, "mobile"), (older.AssetId, "mobile"), (older.AssetId, "high")],
            queue.Select(row => (row.AssetId, row.Label)));
    }

    [Fact]
    public async Task WithMobileVersionsSwitchedOff_NoNewFilmIsQueued()
    {
        SeedFilm();
        await _store.SaveAsync(new MobileVersionSettings { Enabled = false }, CancellationToken.None);

        Assert.Equal(0, await Queueing().QueueNewFilmsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AFilmThatIsNotShownYet_IsNotQueued()
    {
        SeedFilm(present: false);

        Assert.Equal(0, await Queueing().QueueNewFilmsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task AFilmInAReadOnlyFolder_QueuesNothing_AndNothingIsWrittenBesideIt()
    {
        var film = SeedFilm(managed: false);
        Measured();
        var before = Directory.GetFileSystemEntries(Path.Combine(_root, "old-films"));

        Assert.Equal(0, await Queueing().QueueNewFilmsAsync(CancellationToken.None));
        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Empty(await _versions.ListByAssetAsync(film.AssetId));
        Assert.Equal(0, _ffmpeg.RunCount);
        Assert.Equal(before, Directory.GetFileSystemEntries(Path.Combine(_root, "old-films")));
    }

    [Fact]
    public async Task AFilmWhoseFolderTurnedReadOnlyAfterItWasQueued_IsNotConverted_AndSaysWhy()
    {
        var film = SeedFilm(managed: false);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var row = (await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile))!;
        Assert.Equal((MediaVersionStates.Failed, "Not available: folder is read-only."), (row.State, row.LastError));
        Assert.Equal(0, _ffmpeg.RunCount);
    }

    // ── The schedule, Pause and the measurement ─────────────────────────────────────────────────

    [Fact]
    public async Task InsideTheActiveHours_AWaitingFilmIsConverted_BesideTheFilm_WithTheVersionName()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var expected = Path.Combine(_root, "films", "Dune (2021) - Mobile.mp4");
        Assert.True(File.Exists(expected));
        var row = (await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile))!;
        Assert.Equal((MediaVersionStates.Ready, 100, expected), (row.State, row.ProgressPct, row.Path));
        Assert.Equal(5, _ffmpeg.PieceStarts.Count);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "films"), "*.partial"));
        Assert.False(Directory.Exists(Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"))));
    }

    [Fact]
    public async Task OutsideTheActiveHours_NothingStarts_UnlessAlsoWhenIdleIsOnAndNobodyIsPlaying()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _clock.Set(Daytime);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal((0, MediaVersionStates.Waiting), (_ffmpeg.RunCount, (await _versions.GetAsync(film.AssetId, "mobile"))!.State));

        await _store.SaveAsync(new MobileVersionSettings { AlsoWhenIdle = true }, CancellationToken.None);
        var watching = _registry.BeginEncode(Guid.NewGuid(), PlayingNowKinds.PlaybackEncode, Guid.NewGuid(), () => Task.CompletedTask);
        watching.WaitingForSlot = false;
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(0, _ffmpeg.RunCount);

        _registry.EndEncode(watching.Id);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task AnUnmeasuredEngine_ConvertsNothing_AsksForAMeasurement_AndAsksOnlyOnceInAWhile()
    {
        var film = SeedFilm(seconds: 100);
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal(0, _ffmpeg.RunCount);
        Assert.Equal(1, _readiness.Requests);
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);

        Measured();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task MakeNow_JumpsTheQueue_AndRunsOutsideTheActiveHours()
    {
        var newer = SeedFilm(name: "Newer (2024)", seconds: 100, presentedAt: Daytime.AddDays(-1));
        var older = SeedFilm(name: "Older (1999)", seconds: 100, presentedAt: Daytime.AddDays(-400));
        Measured();
        await Queueing().QueueNewFilmsAsync(CancellationToken.None);
        await _versions.UpsertAsync((await _versions.GetAsync(older.AssetId, "mobile"))! with { MakeNowAt = Daytime });
        _clock.Set(Daytime);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.EndsWith("Older (1999).mkv", _ffmpeg.SourcesInOrder.First());
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(older.AssetId, "mobile"))!.State);
        // The newer film is not made outside the hours: only a person's own request is.
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(newer.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task MakeNow_DoesNotJumpPause_AndRunsAgainOnceResumed()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting) with { MakeNowAt = InWindow });
        await _store.SaveAsync(new MobileVersionSettings { PausedUntil = MobileVersionSettings.PausedUntilResumed }, CancellationToken.None);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(0, _ffmpeg.RunCount);

        await _store.SaveAsync(new MobileVersionSettings(), CancellationToken.None);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    // ── Pieces: stop at the next piece, continue from the next piece ────────────────────────────

    [Fact]
    public async Task Pause_StopsAtTheNextPiece_AndResumeContinuesFromThere_WithoutStartingOver()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _ffmpeg.OnPiece = start =>
        {
            if (start == 20)
            {
                _store.SaveAsync(new MobileVersionSettings { PausedUntil = MobileVersionSettings.PausedUntilResumed }, CancellationToken.None).GetAwaiter().GetResult();
            }
        };

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var stopped = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal((MediaVersionStates.Waiting, 40), (stopped.State, stopped.ProgressPct));
        Assert.Equal([0d, 20d], _ffmpeg.PieceStarts);

        _ffmpeg.OnPiece = null;
        await _store.SaveAsync(new MobileVersionSettings(), CancellationToken.None);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal([0d, 20d, 40d, 60d, 80d], _ffmpeg.PieceStarts);
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task AClosingWindow_StopsAtTheNextPiece_AndTheNextNightContinuesFromThere()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _ffmpeg.OnPiece = start =>
        {
            if (start == 0)
            {
                _clock.Set(InWindow.AddHours(4));
            }
        };

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal([0d], _ffmpeg.PieceStarts);
        var stopped = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal((MediaVersionStates.Waiting, 20), (stopped.State, stopped.ProgressPct));

        _ffmpeg.OnPiece = null;
        _clock.Set(InWindow.AddDays(1));
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal([0d, 20d, 40d, 60d, 80d], _ffmpeg.PieceStarts);
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task AViewerWhoseOwnConversionWaitsForASlot_TakesItWithinOnePiece_AndTheFilmFinishesWithNoRestart()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        var viewer = Guid.NewGuid();
        _ffmpeg.OnPiece = start =>
        {
            if (start == 0)
            {
                _registry.BeginEncode(viewer, PlayingNowKinds.PlaybackEncode, Guid.NewGuid(), () => Task.CompletedTask);
            }
        };

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal([0d], _ffmpeg.PieceStarts);
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);

        // While the viewer waits nothing is started again; once the viewer has the slot and finishes, the film goes on from its next piece.
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal([0d], _ffmpeg.PieceStarts);

        _registry.EndEncode(viewer);
        _ffmpeg.OnPiece = null;
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal([0d, 20d, 40d, 60d, 80d], _ffmpeg.PieceStarts);
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task AFilmThatTheEngineWasPartWayThroughWhenItRestarted_ContinuesFromItsNextPiece_AndHalfWrittenPiecesAreRemoved()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        using var stopping = new CancellationTokenSource();
        _ffmpeg.OnPiece = start =>
        {
            if (start == 40)
            {
                stopping.Cancel();
                throw new OperationCanceledException(stopping.Token);
            }
        };

        var first = Service();
        await first.TickAsync(stopping.Token);
        await first.WhenIdleAsync();

        var interrupted = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal(MediaVersionStates.Preparing, interrupted.State);
        var piecesFolder = Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"), "mobile");
        Assert.NotEmpty(Directory.GetFiles(piecesFolder, "*.tmp"));

        // A new process: the half-written piece goes, the finished pieces stay, and only the rest is converted.
        _ffmpeg.OnPiece = null;
        _ffmpeg.PieceStarts.Clear();
        var second = Service();
        await second.RecoverAsync(CancellationToken.None);
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
        Assert.Empty(Directory.GetFiles(piecesFolder, "*.tmp"));
        Assert.Equal(2, Directory.GetFiles(piecesFolder, "part-*.mp4").Length);

        await second.TickAsync(CancellationToken.None);
        await second.WhenIdleAsync();

        Assert.Equal([40d, 60d, 80d], _ffmpeg.PieceStarts);
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task PiecesOfAnotherFileOrLanguage_AreThrownAway_SoAResumedCopyAlwaysFitsTogether()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        var piecesFolder = Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"), "mobile");
        Directory.CreateDirectory(piecesFolder);
        File.WriteAllText(Path.Combine(piecesFolder, "plan.txt"), "a different film");
        File.WriteAllText(Path.Combine(piecesFolder, "part-0000.mp4"), "from before");

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal([0d, 20d, 40d, 60d, 80d], _ffmpeg.PieceStarts);
    }

    // ── Failure ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AFilmThatFailsTwice_IsLeftFailedWithAPlainReason_AndTheRetryButtonStartsItOver()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _ffmpeg.FailPieces = true;
        var service = Service();

        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        var firstTry = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal((MediaVersionStates.Waiting, 1, "The video tool could not convert this film."), (firstTry.State, firstTry.RetryCount, firstTry.LastError));

        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        var secondTry = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal((MediaVersionStates.Failed, 2), (secondTry.State, secondTry.RetryCount));

        var calls = _ffmpeg.RunCount;
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(calls, _ffmpeg.RunCount);

        _ffmpeg.FailPieces = false;
        var retried = await StatusService().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest(), CancellationToken.None);
        Assert.Equal(MediaVersionStates.Waiting, retried.Value!.Versions[0].State);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    // ── Copies found beside a film ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARebuiltDataStore_AttachesAnExistingCopy_WithoutConverting()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        var copy = WriteCopy(film, "Dune (2021) - Mobile.mp4", seconds: 100);

        var attached = await Attacher().AttachAsync(new VideoVersionFile(copy, film.Path, "Mobile"), CancellationToken.None);

        Assert.True(attached);
        var row = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal((MediaVersionStates.Ready, 100, copy), (row.State, row.ProgressPct, row.Path));
        Assert.Equal(new FileInfo(copy).Length, row.SizeBytes);
        Assert.Equal(0, _ffmpeg.RunCount);
    }

    [Fact]
    public async Task AFilmQueuedWithACopyAlreadyBesideIt_IsAttachedByTheQueue_NotConvertedAgain()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        var copy = WriteCopy(film, "Dune (2021) - Mobile.mp4", seconds: 100);
        Measured();
        await Queueing().QueueNewFilmsAsync(CancellationToken.None);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var row = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.Equal((MediaVersionStates.Ready, copy), (row.State, row.Path));
        Assert.Equal(0, _ffmpeg.RunCount);
    }

    [Fact]
    public async Task ACopyThatIsNotAsLongAsItsFilm_IsNotTrusted_AndIsRemadeInPlace()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        var copy = WriteCopy(film, "Dune (2021) - Mobile.mp4", seconds: 61);
        Measured();

        var attached = await Attacher().AttachAsync(new VideoVersionFile(copy, film.Path, "Mobile"), CancellationToken.None);

        Assert.False(attached);
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
        Assert.Equal("joined", File.ReadAllText(copy));
        Assert.Equal(5, _ffmpeg.PieceStarts.Count);
    }

    [Fact]
    public async Task ACopyInAReadOnlyFolder_IsNeverAttached()
    {
        var film = SeedFilm(name: "Old (1990)", managed: false, seconds: 100);
        var copy = WriteCopy(film, "Old (1990) - Mobile.mp4", seconds: 100);

        Assert.False(await Attacher().AttachAsync(new VideoVersionFile(copy, film.Path, "Mobile"), CancellationToken.None));

        Assert.Empty(await _versions.ListByAssetAsync(film.AssetId));
    }

    [Fact]
    public async Task ACopyThatWasReadyAndHasBeenDeleted_IsMadeAgain_ButOneRemovedOnPurposeIsLeftAlone()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        var copy = Path.Combine(_root, "films", "Dune (2021) - Mobile.mp4");
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready) with { Path = copy, SizeBytes = 700 });

        await Attacher().AttachAsync(new VideoVersionFile(copy, film.Path, "Mobile"), CancellationToken.None);
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);

        await _versions.SetRemovedAsync(film.AssetId, "mobile", onPurpose: true);
        File.WriteAllText(copy, "present again");
        _ffmpeg.Durations[copy] = TimeSpan.FromSeconds(100);
        Assert.False(await Attacher().AttachAsync(new VideoVersionFile(copy, film.Path, "Mobile"), CancellationToken.None));
        Assert.Equal(MediaVersionStates.Removed, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task TheScannersHandOver_ReturnsAtOnce_AndTheCopyIsAttachedInTheBackground()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        var copy = WriteCopy(film, "Dune (2021) - Mobile.mp4", seconds: 100);
        var attacher = Attacher();
        IVideoVersionFileObserver observer = attacher;
        using var running = new CancellationTokenSource();
        var worker = attacher.StartAsync(running.Token);

        observer.VideoVersionFileSeen(new VideoVersionFile(copy, film.Path, "Mobile"));
        observer.VideoVersionFileSeen(new VideoVersionFile(copy, film.Path, "Mobile"));
        await worker;

        var deadline = DateTime.UtcNow.AddSeconds(10);
        MediaVersionRow? row = null;
        while (DateTime.UtcNow < deadline && row?.State != MediaVersionStates.Ready)
        {
            await Task.Delay(50);
            row = await _versions.GetAsync(film.AssetId, "mobile");
        }

        await attacher.StopAsync(CancellationToken.None);
        Assert.Equal(MediaVersionStates.Ready, row?.State);
    }

    // ── Words in the status ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhenOutsideTheHoursAndSomeoneIsWatching_TheStatusSaysSo()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        await _store.SaveAsync(new MobileVersionSettings { AlsoWhenIdle = true }, CancellationToken.None);
        _clock.Set(Daytime);
        var watching = _registry.BeginEncode(Guid.NewGuid(), PlayingNowKinds.PlaybackEncode, Guid.NewGuid(), () => Task.CompletedTask);
        watching.WaitingForSlot = false;

        var status = await StatusService().GetStatusAsync(CancellationToken.None);

        Assert.Equal(("paused", "Paused: someone is watching"), (status.State, status.StateText));
    }

    // ── The High version, Run now and Cancel (WP9) ──────────────────────────────────────────────

    [Fact]
    public async Task AWaitingHighVersion_IsConvertedAtHighQuality_AndWrittenBesideTheFilmAsTitleYearHigh()
    {
        var film = SeedFilm(name: "Heat (1995)", seconds: 100);
        MeasuredHigh();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting));

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var expected = Path.Combine(_root, "films", "Heat (1995) - High.mp4");
        Assert.True(File.Exists(expected));
        var row = (await _versions.GetAsync(film.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Ready, expected), (row.State, row.Path));
        Assert.Contains("1080", row.PictureSummary, StringComparison.Ordinal);
        Assert.Null(await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile));
    }

    [Fact]
    public async Task RunNow_ConvertsWaitingFilmsOutsideTheActiveHours_AndEndsByItselfWhenTheQueueIsEmpty()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _clock.Set(Daytime);
        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(0, _ffmpeg.RunCount);

        _activity.SetRunNow(true);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
        Assert.True(_activity.RunNowActive);

        await service.TickAsync(CancellationToken.None);
        Assert.False(_activity.RunNowActive);
    }

    [Fact]
    public async Task RunNow_DoesNotOverrideSwitchingMobileVersionsOff_AndIsClearedByIt()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        await _store.SaveAsync(new MobileVersionSettings { Enabled = false }, CancellationToken.None);
        _clock.Set(Daytime);
        _activity.SetRunNow(true);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal(0, _ffmpeg.RunCount);
        Assert.False(_activity.RunNowActive);
        Assert.Equal(MediaVersionStates.Waiting, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task AFilmAPersonAskedForNow_StillConvertsWhileMobileVersionsIsOff()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting) with { MakeNowAt = Daytime });
        await _store.SaveAsync(new MobileVersionSettings { Enabled = false }, CancellationToken.None);
        _clock.Set(Daytime);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
    }

    [Fact]
    public async Task ACopyThatIsNotNamedLikeTheCopyLibraryMakes_IsNeverAttached()
    {
        var film = SeedFilm(name: "Dune (2021)", seconds: 100);
        var mkv = WriteCopy(film, "Dune (2021) - Mobile.mkv", seconds: 100);
        var other = WriteCopy(film, "Dune (2021) - Mobile - Extra.mp4", seconds: 100);
        var elsewhere = Path.Combine(_root, "films", "sub");
        Directory.CreateDirectory(elsewhere);
        var nested = Path.Combine(elsewhere, "Dune (2021) - Mobile.mp4");
        File.WriteAllText(nested, "a person's own file");
        _ffmpeg.Durations[nested] = TimeSpan.FromSeconds(100);

        Assert.False(await Attacher().AttachAsync(new VideoVersionFile(mkv, film.Path, "Mobile"), CancellationToken.None));
        Assert.False(await Attacher().AttachAsync(new VideoVersionFile(other, film.Path, "Mobile"), CancellationToken.None));
        Assert.False(await Attacher().AttachAsync(new VideoVersionFile(nested, film.Path, "Mobile"), CancellationToken.None));

        Assert.Empty(await _versions.ListByAssetAsync(film.AssetId));
    }

    [Fact]
    public async Task RunNow_DoesNotOverridePause()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        await _store.SaveAsync(new MobileVersionSettings { PausedUntil = MobileVersionSettings.PausedUntilResumed }, CancellationToken.None);
        _activity.SetRunNow(true);

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal(0, _ffmpeg.RunCount);
        Assert.False(_activity.RunNowActive);
    }

    [Fact]
    public async Task CancellingACopyThatIsBeingMade_StopsItAtOnce_RemovesItsPieces_AndItIsNotMadeAgainByTheQueue()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        var service = Service();
        _ffmpeg.OnPiece = start =>
        {
            if (start == 20)
            {
                Assert.True(service.CancelRunning(film.AssetId, MediaVersionLabels.Mobile));
            }
        };

        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();
        _ffmpeg.OnPiece = null;
        var runs = _ffmpeg.RunCount;
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var row = (await _versions.GetAsync(film.AssetId, MediaVersionLabels.Mobile))!;
        Assert.Equal((MediaVersionStates.Removed, true), (row.State, row.RemovedOnPurpose));
        Assert.True(_ffmpeg.PieceStarts.Count < 5);
        Assert.Equal(runs, _ffmpeg.RunCount);
        Assert.False(File.Exists(Path.Combine(_root, "films", Path.GetFileNameWithoutExtension(film.Path) + " - Mobile.mp4")));
        Assert.False(Directory.Exists(Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"))));
    }

    [Fact]
    public void CancellingACopyThatIsNotRunning_ChangesNothing() =>
        Assert.False(Service().CancelRunning(Guid.NewGuid(), MediaVersionLabels.High));

    // ── A real video tool ───────────────────────────────────────────────────────────────────────

    [RealFfmpegFact]
    public async Task ATwoMinuteFilmConvertedInTwentySecondPieces_IsOnePlayableFileOfTheRightSize()
    {
        var real = RealFfmpeg.Find()!;
        var source = Path.Combine(_root, "films", "Test Film (2020).mkv");
        var (madeExit, _, madeError) = await real.RunAsync(
            "-v error -y -f lavfi -i testsrc2=s=1280x720:d=120:r=24 -f lavfi -i sine=frequency=440:duration=120 " +
            $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac \"{source}\"");
        Assert.True(madeExit == 0 && File.Exists(source), "Could not make the sample film: " + madeError);
        var film = SeedFilmFile(source, presentedAt: Daytime);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));

        var service = new MobileVersionConversionService(
            _versions, _store, _readiness, _readiness, _assets, real, _configuration, Policy(), new FixedLanguages(), _activity, _clock,
            NullLogger<MobileVersionConversionService>.Instance, new NoProfiles(), _registry, _slots, _processes)
        {
            PieceLength = TimeSpan.FromSeconds(20),
        };
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var copy = Path.Combine(_root, "films", "Test Film (2020) - Mobile.mp4");
        var row = (await _versions.GetAsync(film.AssetId, "mobile"))!;
        Assert.True(row.State == MediaVersionStates.Ready, "The copy was not made: " + row.State + " " + row.LastError);
        Assert.True(File.Exists(copy));
        Assert.Equal(new FileInfo(copy).Length, row.SizeBytes);
        // 120 seconds at the capped bitrates (700 kbps picture, 96 kbps sound) is about 12 MB at most.
        Assert.InRange(row.SizeBytes, 100_000, 13_000_000);

        var facts = await real.ProbeAsync(copy);
        Assert.NotNull(facts);
        Assert.InRange(facts.Duration.TotalSeconds, 117, 123);
        var (playExit, _, playError) = await real.RunAsync($"-v error -i \"{copy}\" -f null -");
        Assert.True(playExit == 0 && string.IsNullOrWhiteSpace(playError), "The copy does not play cleanly: " + playError);
        var (_, _, streams) = await real.RunAsync($"-hide_banner -i \"{copy}\""); // ffmpeg without an output exits non-zero but still lists the streams
        Assert.Single(Regex.Matches(streams, "Video:"));
        Assert.Single(Regex.Matches(streams, "Audio:"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "films"), "*.partial"));
    }

    [RealFfmpegFact]
    public async Task AThirtySecondFilmConvertedAtHighQuality_IsOnePlayableFile_OfTheHighSizeRange()
    {
        var real = RealFfmpeg.Find()!;
        var source = Path.Combine(_root, "films", "High Film (2020).mkv");
        var (madeExit, _, madeError) = await real.RunAsync(
            "-v error -y -f lavfi -i testsrc2=s=1920x1080:d=30:r=24 -f lavfi -i sine=frequency=440:duration=30 " +
            $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac \"{source}\"");
        Assert.True(madeExit == 0 && File.Exists(source), "Could not make the sample film: " + madeError);
        var film = SeedFilmFile(source, presentedAt: Daytime);
        MeasuredHigh();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting));

        var service = new MobileVersionConversionService(
            _versions, _store, _readiness, _readiness, _assets, real, _configuration, Policy(), new FixedLanguages(), _activity, _clock,
            NullLogger<MobileVersionConversionService>.Instance, new NoProfiles(), _registry, _slots, _processes)
        {
            PieceLength = TimeSpan.FromSeconds(20),
        };
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        var copy = Path.Combine(_root, "films", "High Film (2020) - High.mp4");
        var row = (await _versions.GetAsync(film.AssetId, MediaVersionLabels.High))!;
        Assert.True(row.State == MediaVersionStates.Ready, "The copy was not made: " + row.State + " " + row.LastError);
        Assert.True(File.Exists(copy));
        Assert.Equal(new FileInfo(copy).Length, row.SizeBytes);
        // 30 seconds of 1080p at the High bitrates is a few megabytes; far from empty and far from the size of the source.
        Assert.InRange(row.SizeBytes, 100_000, 90_000_000);

        var facts = await real.ProbeAsync(copy);
        Assert.NotNull(facts);
        Assert.InRange(facts.Duration.TotalSeconds, 28, 32);
        var (_, _, streams) = await real.RunAsync($"-hide_banner -i \"{copy}\""); // ffmpeg without an output exits non-zero but still lists the streams
        Assert.Matches(@"Video:.*\b\d{3,4}x1080\b", streams);
        var (playExit, _, playError) = await real.RunAsync($"-v error -i \"{copy}\" -f null -");
        Assert.True(playExit == 0 && string.IsNullOrWhiteSpace(playError), "The copy does not play cleanly: " + playError);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "films"), "*.partial"));
    }

    // ── An Engine killed mid-conversion leaves the video tool running ───────────────────────────

    private static readonly DateTimeOffset LeftoverStart = new(2026, 12, 3, 1, 30, 0, TimeSpan.Zero);

    private async Task<(Guid AssetId, string Folder)> InterruptedFilmWithNotedProcessAsync(int processId, DateTimeOffset startedAt, string program)
    {
        var film = SeedFilm(seconds: 100);
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Preparing));
        var folder = Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"), "mobile");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "part-0001.mp4.tmp"), "half a piece");
        File.WriteAllLines(Path.Combine(folder, "encoder-process.txt"), [processId.ToString(CultureInfo.InvariantCulture), startedAt.UtcTicks.ToString(CultureInfo.InvariantCulture), program]);
        return (film.AssetId, folder);
    }

    [Fact]
    public async Task AfterAnEngineKill_TheVideoToolItLeftRunningForAFilm_IsEndedBeforeTheConversionIsStartedAgain()
    {
        var (_, folder) = await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart.AddMilliseconds(400), "/tools/ffmpeg");

        await Service().RecoverAsync(CancellationToken.None);

        Assert.Equal([4242], _processes.Stopped);
        Assert.False(File.Exists(Path.Combine(folder, "encoder-process.txt")));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }

    [Fact]
    public async Task AProcessUnderTheNotedIdThatStartedAtAnotherTime_IsALaterProgramAndIsLeftRunning()
    {
        await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart.AddHours(3), "/tools/ffmpeg");

        await Service().RecoverAsync(CancellationToken.None);

        Assert.Empty(_processes.Stopped);
    }

    [Fact]
    public async Task AProcessUnderTheNotedIdThatRunsAnotherProgram_IsLeftRunning()
    {
        await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart, "/usr/bin/some-editor");

        await Service().RecoverAsync(CancellationToken.None);

        Assert.Empty(_processes.Stopped);
    }

    [Fact]
    public async Task AProcessWhoseProgramCannotBeRead_IsLeftRunning()
    {
        await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart, null);

        await Service().RecoverAsync(CancellationToken.None);

        Assert.Empty(_processes.Stopped);
    }

    [Fact]
    public async Task ANotedProcessThatIsNoLongerRunning_IsNotLookedForByNameAndItsNoteIsRemoved()
    {
        var (_, folder) = await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");

        await Service().RecoverAsync(CancellationToken.None);

        Assert.Empty(_processes.Stopped);
        Assert.False(File.Exists(Path.Combine(folder, "encoder-process.txt")));
    }

    [Fact]
    public async Task ALeftoverThatCannotBeEnded_KeepsItsNote_AndItsCopyIsNotStartedWhileItRuns()
    {
        var (assetId, folder) = await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        Measured();
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart, "/tools/ffmpeg");
        _processes.RefuseToStop = true;
        var service = Service();

        await service.RecoverAsync(CancellationToken.None);
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.True(File.Exists(Path.Combine(folder, "encoder-process.txt")));
        Assert.Equal(0, _ffmpeg.RunCount);
        Assert.NotEqual(MediaVersionStates.Ready, (await _versions.GetAsync(assetId, "mobile"))!.State);
        Assert.NotEmpty(Directory.GetFiles(folder, "*.tmp")); // the folder is not touched while the other tool may still write to it
    }

    [Fact]
    public async Task ACopyHeldBecauseOfALeftover_IsMadeAsSoonAsTheLeftoverIsGone()
    {
        var (assetId, folder) = await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        Measured();
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart, "/tools/ffmpeg");
        _processes.RefuseToStop = true;
        var service = Service();
        await service.RecoverAsync(CancellationToken.None);
        await service.TickAsync(CancellationToken.None);
        Assert.Equal(0, _ffmpeg.RunCount);

        _processes.Running.Remove(4242); // the leftover ended on its own
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(assetId, "mobile"))!.State);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task OneFolderWhoseLeftoverCannotBeChecked_DoesNotStopTheOthersFromBeingRecovered()
    {
        var (_, brokenFolder) = await InterruptedFilmWithNotedProcessAsync(4242, LeftoverStart, "/tools/ffmpeg");
        var (_, goodFolder) = await InterruptedFilmWithNotedProcessAsync(5252, LeftoverStart, "/tools/ffmpeg");
        _processes.Running[4242] = new RunningProcessFacts(LeftoverStart, "/tools/ffmpeg");
        _processes.Running[5252] = new RunningProcessFacts(LeftoverStart, "/tools/ffmpeg");
        _processes.ThrowFor = 4242;

        await Service().RecoverAsync(CancellationToken.None);

        Assert.Equal([5252], _processes.Stopped);
        Assert.True(File.Exists(Path.Combine(brokenFolder, "encoder-process.txt")));
        Assert.False(File.Exists(Path.Combine(goodFolder, "encoder-process.txt")));
    }

    [Fact]
    public async Task WhenAPieceFails_NoNoteOfTheVideoToolProcessIsLeftBehind()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _ffmpeg.ReportedStart = new BackgroundProcessStart(777, LeftoverStart, "/tools/ffmpeg");
        _ffmpeg.FailPieces = true;

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.NotEqual(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
        Assert.Empty(Directory.GetFiles(_root, "encoder-process.txt", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WhenTheEngineStopsMidPiece_TheNoteOfTheVideoToolProcessIsRemoved_AndTheFinishedPiecesStay()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _ffmpeg.ReportedStart = new BackgroundProcessStart(777, LeftoverStart, "/tools/ffmpeg");
        using var stopping = new CancellationTokenSource();
        _ffmpeg.OnPiece = start =>
        {
            if (start == 40)
            {
                stopping.Cancel();
                throw new OperationCanceledException(stopping.Token);
            }
        };

        var service = Service();
        await service.TickAsync(stopping.Token);
        await service.WhenIdleAsync();

        var folder = Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"), "mobile");
        Assert.True(Directory.Exists(folder));
        Assert.False(File.Exists(Path.Combine(folder, "encoder-process.txt")));
    }

    [Fact]
    public async Task WhileAPieceIsBeingMade_TheVideoToolProcessIsNotedInThePiecesFolder_AndTheNoteGoesWhenTheCopyIsDone()
    {
        var film = SeedFilm(seconds: 100);
        Measured();
        await _versions.UpsertAsync(Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        var folder = Path.Combine(_root, ".data", "mobile-version-pieces", film.AssetId.ToString("N"), "mobile");
        var notedDuringAPiece = new List<string>();
        _ffmpeg.ReportedStart = new BackgroundProcessStart(777, LeftoverStart, "/tools/ffmpeg");
        _ffmpeg.OnPiece = _ => notedDuringAPiece.Add(File.ReadAllText(Path.Combine(folder, "encoder-process.txt")));

        var service = Service();
        await service.TickAsync(CancellationToken.None);
        await service.WhenIdleAsync();

        Assert.NotEmpty(notedDuringAPiece);
        Assert.All(notedDuringAPiece, note => Assert.StartsWith("777", note));
        Assert.Equal(MediaVersionStates.Ready, (await _versions.GetAsync(film.AssetId, "mobile"))!.State);
        Assert.False(Directory.Exists(folder));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private MobileVersionConversionService Service() => new(
        _versions, _store, _readiness, _readiness, _assets, _ffmpeg, _configuration, Policy(), new FixedLanguages(), _activity, _clock,
        NullLogger<MobileVersionConversionService>.Instance, new NoProfiles(), _registry, _slots, _processes)
    {
        PieceLength = TimeSpan.FromSeconds(20),
        RetryAfter = TimeSpan.Zero,
    };

    private MobileVersionQueueingService Queueing() => new(
        _versions, _store, Policy(), new HighVersionRuleMatcher(_database, new EmptyProfiles(), _clock), new StubKnownDevices(), _clock,
        NullLogger<MobileVersionQueueingService>.Instance);

    private MobileVersionFileAttacher Attacher() => new(_versions, _ffmpeg, Policy(), _clock, NullLogger<MobileVersionFileAttacher>.Instance);

    private MobileVersionFolderPolicy Policy() => new(_folders, _configuration);

    private MobileVersionStatusService StatusService() =>
        new(_store, _versions, _readiness, _readiness, _configuration, _folders, _clock, _activity, new StubKnownDevices(),
            new HighVersionRuleMatcher(_database, new EmptyProfiles(), _clock), new SpyJobControl(), new MobileVersionCleanupReader(_versions, _configuration));

    private void Measured() => _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.Mobile, 1.5, InWindow)).GetAwaiter().GetResult();

    // Both qualities are measured together (Mobile is what lets automatic work start at all).
    private void MeasuredHigh()
    {
        Measured();
        _measurements.SaveAsync(new ConversionSpeedMeasurementRow("box", "libx264", MediaVersionLabels.High, 1.5, InWindow)).GetAwaiter().GetResult();
    }

    private static MediaVersionRow Row(Guid assetId, string label, string state) => new(
        Guid.NewGuid(), assetId, label, state, null, 0, 0, null, null, null, null, InWindow, null, null, false, false, null, null, 0);

    private string WriteCopy((Guid WorkId, Guid AssetId, string Path) film, string name, double seconds)
    {
        var path = Path.Combine(Path.GetDirectoryName(film.Path)!, name);
        File.WriteAllText(path, "an old copy");
        _ffmpeg.Durations[path] = TimeSpan.FromSeconds(seconds);
        return path;
    }

    private (Guid WorkId, Guid AssetId, string Path) SeedFilm(bool managed = true, string? name = null, double seconds = 100, DateTimeOffset? presentedAt = null, bool present = true)
    {
        name ??= $"Film {++_films} (2020)";
        var path = Path.Combine(_root, managed ? "films" : "old-films", name + ".mkv");
        File.WriteAllText(path, "film");
        _ffmpeg.Durations[path] = TimeSpan.FromSeconds(seconds);
        _ffmpeg.JoinedDuration = TimeSpan.FromSeconds(seconds);
        return SeedFilmFile(path, present ? presentedAt ?? Daytime : null);
    }

    private (Guid WorkId, Guid AssetId, string Path) SeedFilmFile(string path, DateTimeOffset? presentedAt)
    {
        var work = Guid.NewGuid();
        var edition = Guid.NewGuid();
        var asset = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("INSERT INTO works(id, media_type, work_kind) VALUES (@work, 'Movies', 'standalone');", new { work });
        connection.Execute("INSERT INTO editions(id, work_id) VALUES (@edition, @work);", new { edition, work });
        connection.Execute(
            "INSERT INTO media_assets(id, edition_id, content_hash, file_path_root, presented_at) VALUES (@asset, @edition, @hash, @path, @presentedAt);",
            new { asset, edition, hash = asset.ToString("N"), path, presentedAt = presentedAt?.UtcDateTime.ToString("O") });
        return (work, asset, path);
    }

    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public void Set(DateTimeOffset moment) => _now = moment;
    }

    /// <summary>No profiles: a copy's language then comes from the film's original language.</summary>
    private sealed class NoProfiles : IProfileRepository
    {
        public Task<IReadOnlyList<MediaEngine.Domain.Aggregates.Profile>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaEngine.Domain.Aggregates.Profile>>([]);

        public Task<MediaEngine.Domain.Aggregates.Profile?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<MediaEngine.Domain.Aggregates.Profile?>(null);

        public Task<bool> UpdateAsync(MediaEngine.Domain.Aggregates.Profile profile, CancellationToken ct = default) => Task.FromResult(false);
    }

    /// <summary>The library is not being scanned.</summary>
    private sealed class IdleIngestion : IIngestionQueueProgressService
    {
        public IngestionQueueProgressDto Current { get; } = new() { State = "idle" };
    }

    /// <summary>A film copy's languages: English, so no profile lookup is needed.</summary>
    private sealed class FixedLanguages : IEncodeLanguageSource
    {
        public Task<EncodeLanguages> ForAsync(Guid assetId, Guid? ownerProfileId, CancellationToken ct = default) =>
            Task.FromResult(new EncodeLanguages("English", "English"));
    }

    /// <summary>Stands in for the speed measurement: this computer is "box", and every request is counted.</summary>
    private sealed class StubReadiness(ConversionSpeedMeasurementRepository measurements) : IMobileVersionMeasurementRunner, IMeasurementReadiness
    {
        public int Requests { get; private set; }

        public bool IsMeasuring => false;

        public string CurrentFingerprint => "box";

        public Task<bool> RequestMeasurementAsync(CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(true);
        }

        public Task<MeasurementOutcome> MeasureAsync(CancellationToken cancellationToken) => Task.FromResult(MeasurementOutcome.Failed("spy"));

        public Task<bool> RemeasureIfHardwareChangedAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public async Task<MeasurementReadinessSnapshot> GetAsync(CancellationToken cancellationToken) =>
            MeasurementReadinessSnapshot.From(await measurements.ListAsync(cancellationToken), CurrentFingerprint, IsMeasuring);
    }

    /// <summary>Resolves a file under the "films" folder to a managed writable folder, and under "old-films" to a read-only one.</summary>
    private sealed class SpyResolver : ILibraryFolderResolver
    {
        public LibraryFolderEntry? ResolveById(string libraryId) => null;

        public LibraryFolderEntry? ResolveForPath(string absolutePath) => ResolveSourceForPath(absolutePath)?.Library;

        public string? ResolveSourcePath(string absolutePath) => ResolveSourceForPath(absolutePath)?.Source.Path;

        public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath)
        {
            var managed = absolutePath.Contains($"{Path.DirectorySeparatorChar}films{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !absolutePath.Contains($"{Path.DirectorySeparatorChar}old-films{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
            var otherFolder = absolutePath.Contains($"{Path.DirectorySeparatorChar}old-films{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);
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

    /// <summary>Stands in for the system's process list: what is running, and what was ended.</summary>
    private sealed class SpyProcesses : IRunningProcessControl
    {
        public Dictionary<int, RunningProcessFacts> Running { get; } = [];

        public List<int> Stopped { get; } = [];

        public bool RefuseToStop { get; set; }

        /// <summary>When set, looking at this process id fails, like a system call that throws.</summary>
        public int? ThrowFor { get; set; }

        public RunningProcessFacts? Find(int processId) =>
            processId == ThrowFor ? throw new InvalidOperationException("The system refused.") : Running.GetValueOrDefault(processId);

        public bool Stop(int processId, RunningProcessFacts verified)
        {
            if (RefuseToStop)
            {
                return false;
            }

            Stopped.Add(processId);
            Running.Remove(processId);
            return true;
        }
    }

    /// <summary>
    /// The video tool as a spy: it knows how long each file is, writes the part, joined and subtitle files the real tool would, notes the start
    /// second of every piece, and lets a test act while a piece is being made.
    /// </summary>
    private sealed class ScriptedFfmpeg : IFFmpegService
    {
        private static readonly Regex PieceStart = new(@"-ss (?<start>\S+) -t (?<length>\S+) -i ""(?<input>[^""]+)""", RegexOptions.Compiled);
        private readonly object _gate = new();
        private int _runs;

        public ConcurrentDictionary<string, TimeSpan> Durations { get; } = new(StringComparer.OrdinalIgnoreCase);

        public TimeSpan? JoinedDuration { get; set; }

        public List<double> PieceStarts { get; } = [];

        public List<string> SourcesInOrder { get; } = [];

        public Action<double>? OnPiece { get; set; }

        /// <summary>When set, every background run reports this process as just started, like the real tool does.</summary>
        public BackgroundProcessStart? ReportedStart { get; set; }

        public bool FailPieces { get; set; }

        public int RunCount => Volatile.Read(ref _runs);

        public string? FfmpegPath => "ffmpeg";

        public string? FfprobePath => "ffprobe";

        public bool IsAvailable => true;

        public HardwareCapabilities HardwareCapabilities { get; } = new();

        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default)
        {
            if (Durations.TryGetValue(filePath, out var duration))
            {
                return Task.FromResult<MediaProbeResult?>(new MediaProbeResult { Duration = duration, Height = 1080, VideoCodec = "h264" });
            }

            if (filePath.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) && JoinedDuration is { } joined)
            {
                return Task.FromResult<MediaProbeResult?>(new MediaProbeResult { Duration = joined, Height = 480, VideoCodec = "h264" });
            }

            return Task.FromResult<MediaProbeResult?>(null);
        }

        public Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default) =>
            throw new NotSupportedException("Mobile versions run in the background.");

        public Task<(int ExitCode, string Output, string Error)> RunBackgroundAsync(
            string arguments, Action<BackgroundProcessStart> started, CancellationToken ct)
        {
            if (ReportedStart is { } start)
            {
                started(start);
            }

            return RunBackgroundAsync(arguments, ct);
        }

        public Task<(int ExitCode, string Output, string Error)> RunBackgroundAsync(string arguments, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _runs);
            var end = arguments.LastIndexOf('"');
            var start = arguments.LastIndexOf('"', end - 1);
            var output = arguments[(start + 1)..end];

            if (arguments.Contains("-f concat", StringComparison.Ordinal))
            {
                File.WriteAllText(output, "joined");
                return Task.FromResult((0, string.Empty, string.Empty));
            }

            var piece = PieceStart.Match(arguments);
            if (!piece.Success)
            {
                return Task.FromResult((0, string.Empty, string.Empty)); // the subtitle run
            }

            var seconds = double.Parse(piece.Groups["start"].Value, CultureInfo.InvariantCulture);
            lock (_gate)
            {
                PieceStarts.Add(seconds);
                SourcesInOrder.Add(piece.Groups["input"].Value);
            }

            if (FailPieces)
            {
                return Task.FromResult((1, string.Empty, "Conversion failed."));
            }

            File.WriteAllText(output, "piece");
            OnPiece?.Invoke(seconds);
            return Task.FromResult((0, string.Empty, string.Empty));
        }
    }
}
