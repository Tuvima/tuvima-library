using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Playback;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

/// <summary>Playing now (spec playing-now-and-general-tabs): the live list, Stop, the grace period and the heaviness words.</summary>
public sealed class PlayingNowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_playing_now_{Guid.NewGuid():N}");
    private readonly TestClock _clock = new();
    private readonly PlaybackActivityRegistry _registry;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly Lazy<DatabaseConnection> _database;
    private DeliveryDiagnostics Diagnostics => new(_registry, new DeliveryHistoryStore(_database.Value), _configuration, _clock, new EncodeSlotGate(() => 2));

    public PlayingNowTests()
    {
        Directory.CreateDirectory(_root);

        _registry = new PlaybackActivityRegistry(_clock);
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _database = new Lazy<DatabaseConnection>(() =>
        {
            var db = new DatabaseConnection(Path.Combine(_root, "activity.db"));
            db.InitializeSchema();
            return db;
        });
        _configuration.SaveTranscoding(new TranscodingSettings { GraceSecondsAfterLastViewer = 120, PausedCountsAsWatchingMinutes = 10, MaxConcurrentTranscodes = 2 });
    }

    public void Dispose()
    {
        if (_database.IsValueCreated)
        {
            _database.Value.Dispose();
        }

        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData(0.0, "light")]
    [InlineData(0.149, "light")]
    [InlineData(0.15, "medium")]
    [InlineData(0.449, "medium")]
    [InlineData(0.45, "heavy")]
    [InlineData(1.0, "heavy")]
    public void Classify_GivesTheWordForTheProcessorShare(double share, string word) =>
        Assert.Equal(word, EncodeHeaviness.Classify(share));

    [Fact]
    public async Task Tick_StopsAnEncodeTwoMinutesAfterTheLastViewerLeft()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        encode.WaitingForSlot = false;
        var service = Service();

        _clock.Advance(TimeSpan.FromSeconds(119));
        await service.TickAsync();
        Assert.Equal(0, stopped);

        _clock.Advance(TimeSpan.FromSeconds(2));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_GivesAnUnwatchedEncodeUpEarlyWhenAnotherTitleIsWaiting()
    {
        var stopped = 0;
        var running = Begin(Guid.NewGuid(), () => { stopped++; return Task.CompletedTask; });
        running.WaitingForSlot = false;
        Begin(Guid.NewGuid(), () => Task.CompletedTask);
        var service = Service();

        _clock.Advance(TimeSpan.FromSeconds(10));
        await service.TickAsync();
        Assert.Equal(0, stopped);

        _clock.Advance(TimeSpan.FromSeconds(10));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_KeepsAWatchedEncodeEvenWhenAnotherTitleIsWaiting()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var running = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        running.WaitingForSlot = false;
        Begin(Guid.NewGuid(), () => Task.CompletedTask);
        var service = Service();

        _clock.Advance(TimeSpan.FromSeconds(30));
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing));
        await service.TickAsync();

        Assert.Equal(0, stopped);
    }

    [Fact]
    public async Task Tick_ResetsTheCountdownWhenSomeoneReturns()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        Begin(asset, () => { stopped++; return Task.CompletedTask; });
        var service = Service();
        _clock.Advance(TimeSpan.FromSeconds(100));
        await service.TickAsync();

        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing));
        await service.TickAsync();
        _clock.Advance(TimeSpan.FromSeconds(30));
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing));
        await service.TickAsync();
        _clock.Advance(TimeSpan.FromSeconds(100));
        await service.TickAsync();

        Assert.Equal(0, stopped);
    }

    [Fact]
    public async Task Tick_KeepsAnEncodeForAPausedPlayerForTenMinutes()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        Begin(asset, () => { stopped++; return Task.CompletedTask; });
        var service = Service();
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Paused));

        _clock.Advance(TimeSpan.FromMinutes(9));
        await service.TickAsync();
        Assert.Equal(0, stopped);

        // The paused allowance ends at ten minutes; then the two-minute grace begins.
        _clock.Advance(TimeSpan.FromMinutes(2));
        await service.TickAsync();
        _clock.Advance(TimeSpan.FromMinutes(2));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_StopsAnEncodeSecondsAfterItsPlayerClosed_InsteadOfAfterTheWholeGracePeriod()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        encode.WaitingForSlot = false;
        var service = Service();
        var watch = Watch(asset, PlaybackTelemetryStates.Paused);
        _registry.ObserveWatch(watch);
        _registry.NoteRead(asset, encode.Id);
        await service.TickAsync();

        _registry.CloseWatch(watch.PlayerSessionId);
        _clock.Advance(TimeSpan.FromSeconds(5));
        await service.TickAsync();
        Assert.Equal(0, stopped);

        _clock.Advance(TimeSpan.FromSeconds(10));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_StopsAClosedFilmsEncode_EvenWhenARequestAlreadyOnItsWayArrivesJustAfterTheClose()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        encode.WaitingForSlot = false;
        var service = Service();
        var watch = Watch(asset, PlaybackTelemetryStates.Playing);
        _registry.ObserveWatch(watch);
        _registry.NoteRead(asset, encode.Id);
        await service.TickAsync();

        _registry.CloseWatch(watch.PlayerSessionId);
        // One more piece of the stream and one more progress report were already on their way when the film closed.
        _clock.Advance(TimeSpan.FromSeconds(1));
        _registry.NoteRead(asset, encode.Id);
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing));
        await service.TickAsync();
        Assert.Equal(0, stopped);

        _clock.Advance(TimeSpan.FromSeconds(14));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_StopsAnEncodeSoonAfterItsPlayingViewerGoesSilent_AsWhenTheTabIsClosed()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        encode.WaitingForSlot = false;
        var service = Service();
        _clock.Advance(TimeSpan.FromSeconds(1));
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing));
        _registry.NoteRead(asset, encode.Id);
        await service.TickAsync();

        // No report and no read for longer than a playing film is ever silent: the player has gone.
        _clock.Advance(PlaybackActivityRegistry.PlayingStaleAfter + TimeSpan.FromSeconds(1));
        await service.TickAsync();
        Assert.Equal(0, stopped);

        _clock.Advance(TimeSpan.FromSeconds(15));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task ClosingAFilmByProfile_StopsItsEncode_AndAnotherProfileStillWatchingKeepsIt()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        encode.WaitingForSlot = false;
        var service = Service();
        var mine = Watch(asset, PlaybackTelemetryStates.Playing);
        var theirs = Watch(asset, PlaybackTelemetryStates.Playing) with { ProfileId = Guid.NewGuid() };
        _registry.ObserveWatch(mine);
        _registry.ObserveWatch(theirs);
        _registry.NoteRead(asset, encode.Id);
        await service.TickAsync();

        _registry.ClosePlayersOf(mine.ProfileId, asset);
        _clock.Advance(TimeSpan.FromSeconds(15));
        _registry.ObserveWatch(theirs with { LastObservedAt = _clock.GetUtcNow() });
        await service.TickAsync();
        Assert.Equal(0, stopped);

        _registry.ClosePlayersOf(theirs.ProfileId, asset);
        _clock.Advance(TimeSpan.FromSeconds(15));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_KeepsAnEncodeWhoseClosedPlayerStartsReadingAgain()
    {
        var stopped = 0;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped++; return Task.CompletedTask; });
        var service = Service();
        var watch = Watch(asset, PlaybackTelemetryStates.Playing);
        _registry.ObserveWatch(watch);
        _registry.CloseWatch(watch.PlayerSessionId);

        _clock.Advance(TimeSpan.FromSeconds(8));
        _registry.NoteRead(asset, encode.Id);
        await service.TickAsync();
        _clock.Advance(TimeSpan.FromSeconds(20));
        await service.TickAsync();

        Assert.Equal(0, stopped);
    }

    [Fact]
    public async Task Tick_StopsTheLeftoverEncodeOfAFilm_WhileTheOneBeingReadKeepsRunning()
    {
        var stoppedLeftover = 0;
        var stoppedCurrent = 0;
        var asset = Guid.NewGuid();
        var leftover = Begin(asset, () => { stoppedLeftover++; return Task.CompletedTask; });
        _clock.Advance(TimeSpan.FromSeconds(1));
        var current = Begin(asset, () => { stoppedCurrent++; return Task.CompletedTask; });
        leftover.WaitingForSlot = false;
        current.WaitingForSlot = false;
        var service = Service();

        for (var second = 0; second < 130; second += 5)
        {
            _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing) with { PlayerSessionId = SameSession });
            _registry.NoteRead(asset, current.Id);
            await service.TickAsync();
            _clock.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(1, stoppedLeftover);
        Assert.Equal(0, stoppedCurrent);
    }

    [Fact]
    public async Task Tick_KeepsAWaitingViewersPlaceInLine_WhileTheirPlayerKeepsAsking()
    {
        var stopped = 0;
        var waiting = Begin(Guid.NewGuid(), () => { stopped++; return Task.CompletedTask; });
        var service = Service();

        for (var second = 0; second < 300; second += 10)
        {
            _registry.NoteInterest(waiting.Id);
            await service.TickAsync();
            _clock.Advance(TimeSpan.FromSeconds(10));
        }
        Assert.Equal(0, stopped);

        // The player went away: the place is given up after the grace period.
        _clock.Advance(TimeSpan.FromSeconds(125));
        await service.TickAsync();
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_StillStopsForgottenEncodes_WhenTheLoadCannotBeMeasured()
    {
        var stopped = 0;
        var encode = Begin(Guid.NewGuid(), () => { stopped++; return Task.CompletedTask; });
        encode.WaitingForSlot = false;
        var service = new PlaybackActivityService(_registry, new BrokenLoad(), _configuration, _clock, NullLogger<PlaybackActivityService>.Instance, Diagnostics);

        _clock.Advance(TimeSpan.FromSeconds(125));
        await service.TickAsync();

        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Tick_NeverCallsEncodesLight_WhenTogetherTheyTakeMostOfTheMachine()
    {
        var encodes = Enumerable.Range(0, 7).Select(_ => Begin(Guid.NewGuid(), () => Task.CompletedTask)).ToArray();
        foreach (var encode in encodes)
        {
            encode.WaitingForSlot = false;
        }
        var service = new PlaybackActivityService(_registry, new FixedLoad(0.99), _configuration, _clock, NullLogger<PlaybackActivityService>.Instance, Diagnostics);

        await service.TickAsync();

        Assert.All(encodes, encode => Assert.Equal(PlayingNowHeaviness.Heavy, encode.Heaviness));
    }

    [Theory]
    [InlineData(1, false, 12, 3)]
    [InlineData(1, false, 8, 2)]
    [InlineData(1, false, 2, 1)]
    [InlineData(1, false, 64, 4)]
    [InlineData(1, true, 12, 1)]
    [InlineData(4, false, 12, 4)]
    [InlineData(20, true, 12, 8)]
    public void EffectiveMaxEncodes_GuessesFromTheProcessorOnlyWhenNeverMeasuredAndStillTheShippedOne(int configured, bool measured, int processors, int expected) =>
        Assert.Equal(expected, PlaybackCapacityBenchmark.EffectiveMaxEncodes(configured, measured, processors));

    [Fact]
    public async Task Tick_NeverStopsAnOfflineCopyByItself()
    {
        var stopped = 0;
        _registry.BeginEncode(Guid.NewGuid(), PlayingNowKinds.OfflineEncode, Guid.NewGuid(), () => { stopped++; return Task.CompletedTask; });
        _clock.Advance(TimeSpan.FromHours(3));

        await Service().TickAsync();

        Assert.Equal(0, stopped);
    }

    [Fact]
    public async Task StopUnwatchedAsync_StopsOnlyTheEncodesNobodyWatches()
    {
        var stopped = new List<Guid>();
        var watched = Guid.NewGuid();
        var forgotten = Guid.NewGuid();
        var watchedId = Guid.NewGuid();
        var forgottenId = Guid.NewGuid();
        _registry.BeginEncode(watchedId, PlayingNowKinds.PlaybackEncode, watched, () => { stopped.Add(watchedId); return Task.CompletedTask; });
        _registry.BeginEncode(forgottenId, PlayingNowKinds.PlaybackEncode, forgotten, () => { stopped.Add(forgottenId); return Task.CompletedTask; });
        _registry.ObserveWatch(Watch(watched, PlaybackTelemetryStates.Playing));

        var count = await _registry.StopUnwatchedAsync(TimeSpan.FromMinutes(10));

        Assert.Equal(1, count);
        Assert.Equal([forgottenId], stopped);
    }

    [Fact]
    public async Task StopAsync_ReturnsFalseForAnEncodeThatAlreadyFinished()
    {
        var id = Guid.NewGuid();
        _registry.BeginEncode(id, PlayingNowKinds.PlaybackEncode, Guid.NewGuid(), () => Task.CompletedTask);
        _registry.EndEncode(id);

        Assert.False(await _registry.StopAsync(id));
    }

    [Fact]
    public async Task GetAsync_NamesPersonProfileAndDevice_ForAWatchedEncode()
    {
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => Task.CompletedTask);
        encode.WaitingForSlot = false;
        encode.Step = PlayingNowSteps.EncodingPicture;
        encode.Heaviness = PlayingNowHeaviness.Heavy;
        encode.RanOn = PlaybackEncodePlaces.GraphicsCard;
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing) with { Title = "Dune", Subtitle = null });

        var list = await Read().GetAsync(CancellationToken.None);

        var row = Assert.Single(list.Rows);
        Assert.Equal("Dana", row.PersonName);
        Assert.Equal("Kids", row.ProfileName);
        Assert.True(row.IsKidsProfile);
        Assert.Equal("Living room TV", row.DeviceName);
        Assert.Equal("Graphics card", row.RanOn);
        Assert.Equal(PlayingNowHeaviness.Heavy, list.HeaviestLoad);
        Assert.Equal(2, list.MaxActiveEncodes);
    }

    [Fact]
    public async Task AnEngineRecordedViewer_ShowsTitlePersonAndDevice_WhenThePlayerSendsNoReports_AndStaysWhileItsStreamIsRead()
    {
        var asset = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var encode = Begin(asset, () => Task.CompletedTask);
        encode.WaitingForSlot = false;
        _registry.ObserveEngineWatch(Watch(asset, PlaybackTelemetryStates.Playing) with
        {
            PlayerSessionId = PlaybackActivityRegistry.EngineWatchId(profile, asset),
            ProfileId = profile,
            Title = "I Am Number Four",
        });

        var row = Assert.Single((await Read().GetAsync(CancellationToken.None)).Rows);
        Assert.Equal("I Am Number Four", row.Title);
        Assert.True(row.IsWatched);
        Assert.Equal("Living room TV", row.DeviceName);

        // Past the silence allowance only a read of the stream keeps it listed.
        _clock.Advance(TimeSpan.FromSeconds(60));
        Assert.False((await Read().GetAsync(CancellationToken.None)).Rows.Single().IsWatched);
        _registry.NoteRead(asset);
        Assert.True((await Read().GetAsync(CancellationToken.None)).Rows.Single().IsWatched);
    }

    [Fact]
    public async Task APlayersOwnReport_ReplacesTheEngineRecordedViewerOfTheSameVideoAndProfile()
    {
        var asset = Guid.NewGuid();
        var profile = Guid.NewGuid();
        _registry.ObserveEngineWatch(Watch(asset, PlaybackTelemetryStates.Playing) with
        {
            PlayerSessionId = PlaybackActivityRegistry.EngineWatchId(profile, asset),
            ProfileId = profile,
        });
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing) with { ProfileId = profile });

        Assert.Single(_registry.Watches);
    }

    [Fact]
    public async Task GetAsync_NamesNothingOfAVaultTitle()
    {
        var asset = Guid.NewGuid();
        Begin(asset, () => Task.CompletedTask);
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Playing) with { Title = "Secret", Subtitle = "Show · S1E1", CoverUrl = "/cover", IsVault = true });

        var row = Assert.Single((await Read().GetAsync(CancellationToken.None)).Rows);

        Assert.Equal(PlayingNowReadService.VaultTitle, row.Title);
        Assert.Null(row.Subtitle);
        Assert.Null(row.CoverUrl);
    }

    [Fact]
    public async Task GetAsync_ListsAPlayerWithoutAReadAsUnattributedWithNothingToStop()
    {
        _registry.ObserveWatch(Watch(Guid.NewGuid(), PlaybackTelemetryStates.Playing));

        var row = Assert.Single((await Read().GetAsync(CancellationToken.None)).Rows);

        Assert.Equal(PlayingNowKinds.Watching, row.Kind);
        Assert.Equal(PlayingNowSteps.Watching, row.Step);
        Assert.Null(row.ObservedMethod);
        Assert.False(row.CanStop);
        Assert.Equal(string.Empty, row.Id);
    }

    [Fact]
    public async Task GetAsync_ShowsAWaitingEncodeWithItsReason()
    {
        Begin(Guid.NewGuid(), () => Task.CompletedTask);

        var list = await Read().GetAsync(CancellationToken.None);

        var row = Assert.Single(list.Rows);
        Assert.True(row.WaitingForSlot);
        Assert.Equal("Waiting for a free slot", row.PreparingReason);
        Assert.Equal(0, list.ActiveEncodes);
    }

    [Fact]
    public async Task GetAsync_CountsDownToTheAutomaticStopForAnUnwatchedEncode()
    {
        Begin(Guid.NewGuid(), () => Task.CompletedTask);
        _clock.Advance(TimeSpan.FromSeconds(78));

        var row = Assert.Single((await Read().GetAsync(CancellationToken.None)).Rows);

        Assert.False(row.IsWatched);
        Assert.Equal(42, row.StopsInSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SameFilm_CountsEachSessionAndEachJobOnceWithoutGuessingWhoUsesIt(int jobCount)
    {
        var asset = Guid.NewGuid();
        for (var i = 0; i < jobCount; i++)
        {
            Begin(asset, () => Task.CompletedTask);
        }

        var one = Watch(asset, PlaybackTelemetryStates.Playing);
        _registry.ObserveWatch(one);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var two = Watch(asset, PlaybackTelemetryStates.Paused);
        _registry.ObserveWatch(two);

        var list = await Read().GetAsync(CancellationToken.None);

        Assert.Equal(2, list.WatchingCount);
        Assert.Equal(jobCount, list.PreparingCount);
        Assert.Equal(2 + jobCount, list.Rows.Count);
        Assert.Single(list.Rows, r => r.ProfileId == one.ProfileId.ToString());
        Assert.Single(list.Rows, r => r.ProfileId == two.ProfileId.ToString());
        Assert.All(list.Rows.Where(r => r.Kind == PlayingNowKinds.PlaybackEncode), r => Assert.Null(r.ProfileId));
        Assert.All(list.Rows.Where(r => r.Kind == PlayingNowKinds.Watching),
            r => Assert.Equal(PlayingNowSteps.Watching, r.Step));
    }

    [Fact]
    public async Task SameProfile_TwoDevicesCanShareAJobThenOneSwitchesToDirectAndCloses()
    {
        var asset = Guid.NewGuid();
        var job = Begin(asset, () => Task.CompletedTask);
        var profile = Guid.NewGuid();
        var tv = Guid.NewGuid();
        var tablet = Guid.NewGuid();
        RequestAuthority Reader(Guid device) => new(PrincipalKind.Human, true, ActiveProfileId: profile, DeviceId: device);
        foreach (var device in new[] { tv, tablet })
        {
            var watch = Watch(asset, PlaybackTelemetryStates.Playing) with { ProfileId = profile, DeviceId = device, ClientId = device };
            _registry.ObserveEngineWatch(watch with { PlayerSessionId = PlaybackActivityRegistry.EngineWatchId(profile, asset, device) });
            _registry.NoteRead(asset, job.Id, Reader(device));
            _registry.ObserveWatch(watch);
            _registry.ObserveWatch(watch with { PositionSeconds = 20 });
        }

        var shared = await Read().GetAsync(CancellationToken.None);
        Assert.Equal(2, shared.WatchingCount);
        Assert.Equal(1, shared.PreparingCount);
        Assert.Equal(2, shared.Rows.Count(r => r.ProfileId == profile.ToString()));
        Assert.Null(Assert.Single(shared.Rows, r => r.CanStop).DeviceId);

        _registry.NoteRead(asset, reader: Reader(tv));
        var mixed = await Read().GetAsync(CancellationToken.None);
        Assert.Equal(2, mixed.WatchingCount);
        Assert.Equal(tablet.ToString(), Assert.Single(mixed.Rows, r => r.CanStop).DeviceId);
        Assert.Equal(tv.ToString(), Assert.Single(mixed.Rows, r => r.Step == PlayingNowSteps.PlayingDirectly).DeviceId);
        _registry.ClosePlayersOf(profile, asset, tv);
        Assert.Equal(tablet.ToString(), Assert.Single(_registry.Watches).DeviceId.ToString());
    }

    [Fact]
    public async Task DistinctPackages_KeepTheirOwnReaders_AndOfflineCopiesNeverBorrowAViewer()
    {
        var asset = Guid.NewGuid();
        var offline = _registry.BeginEncode(Guid.NewGuid(), PlayingNowKinds.OfflineEncode, asset, () => Task.CompletedTask);
        var expected = new Dictionary<string, string>();
        for (var i = 0; i < 2; i++)
        {
            var job = Begin(asset, () => Task.CompletedTask);
            var session = Guid.NewGuid();
            var watch = Watch(asset, PlaybackTelemetryStates.Playing) with { IsVault = true, Title = "Hidden", ClientId = session, DeviceId = null };
            _registry.ObserveWatch(watch);
            _registry.NoteRead(asset, job.Id, new RequestAuthority(PrincipalKind.Human, true, ActiveProfileId: watch.ProfileId, SessionId: session));
            expected[job.Id.ToString()] = watch.ProfileId.ToString();
        }

        var list = await Read().GetAsync(CancellationToken.None);
        Assert.Equal(2, list.WatchingCount);
        Assert.Equal(3, list.PreparingCount);
        Assert.All(list.Rows, row => Assert.Equal(PlayingNowReadService.VaultTitle, row.Title));
        Assert.Null(Assert.Single(list.Rows, r => r.Id == offline.Id.ToString()).ProfileId);
        Assert.All(list.Rows.Where(r => r.Kind == PlayingNowKinds.PlaybackEncode), row => Assert.Equal(expected[row.Id], row.ProfileId));
    }

    private EncodeEntry Begin(Guid asset, Func<Task> stop) =>
        _registry.BeginEncode(Guid.NewGuid(), PlayingNowKinds.PlaybackEncode, asset, stop);

    private WatchEntry Watch(Guid asset, string state) => new(
        Guid.NewGuid(), asset, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Living room TV", "Title", null, null, false, state, 10, 100,
        _clock.GetUtcNow(), _clock.GetUtcNow());

    private PlaybackActivityService Service() => new(
        _registry, new FixedLoad(0.6), _configuration, _clock, NullLogger<PlaybackActivityService>.Instance, Diagnostics);

    [Fact]
    public void Usage_SplitsAtLocalMidnightAcrossDaylightSavingAndRemovesStopsBeforeStarts()
    {
        var day = new DateOnly(2026, 3, 7);
        var range = DeliveryDiagnostics.Boundaries(day, 2, TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"));
        Assert.Equal(23 * 3600000, range[2] - range[1]);
        var midnight = range[1];
        var days = DeliveryDiagnostics.Summarize([
            new() { StartMs = midnight - 5000, EndMs = midnight + 5000, IsStart = true },
            new() { StartMs = midnight + 1000, EndMs = midnight + 4000, IsStart = true },
            new() { StartMs = midnight + 4000, EndMs = midnight + 9000, IsStart = true },
            new() { StartMs = midnight + 20000, EndMs = midnight + 20000 },
        ], day, range);
        Assert.Equal(new DeliveryDayDto(day, 1, 5, 1), days[0]);
        Assert.Equal(new DeliveryDayDto(day.AddDays(1), 2, 13, 2), days[1]);
    }

    [Fact]
    public async Task Stop_RechecksViewerIdentityBeforeCanceling()
    {
        var stopped = false;
        var asset = Guid.NewGuid();
        var encode = Begin(asset, () => { stopped = true; return Task.CompletedTask; });
        var before = Assert.Single((await Read().GetAsync(default)).Rows);
        _registry.ObserveWatch(Watch(asset, PlaybackTelemetryStates.Paused));
        Assert.False(await _registry.StopCheckedAsync(encode.Id, before.StopToken, TimeSpan.FromMinutes(10)));
        Assert.False(stopped);
        var current = Assert.Single((await Read().GetAsync(default)).Rows);
        Assert.Equal("paused", current.PlaybackState);
        Assert.Single(current.AffectedViewers);
        Assert.True(await _registry.StopCheckedAsync(encode.Id, current.StopToken, TimeSpan.FromMinutes(10)));
        Assert.True(stopped);
    }

    private PlayingNowReadService Read() => new(_registry, new FixedNames(), _configuration, _clock, new EncodeSlotGate(() => 2));

    private static readonly Guid SameSession = Guid.NewGuid();

    private sealed class BrokenLoad : IEncodeLoadSampler
    {
        public double? Sample() => throw new InvalidOperationException("The process list could not be read.");
    }

    private sealed class FixedLoad(double share) : IEncodeLoadSampler
    {
        public double? Sample() => share;
    }

    private sealed class FixedNames : IPlayingNowNames
    {
        public Task<(string? Name, bool Kids)> ProfileAsync(Guid profileId, CancellationToken ct) => Task.FromResult<(string?, bool)>(("Kids", true));

        public Task<string?> PersonAsync(Guid accountId, CancellationToken ct) => Task.FromResult<string?>("Dana");
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
