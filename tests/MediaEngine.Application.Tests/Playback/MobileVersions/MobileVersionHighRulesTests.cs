using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

/// <summary>
/// The extra High version (spec mobile-versions-of-films D14, A9, WP9): made on demand or by the Settings rules, ordered after every Mobile version, never made
/// when it would add nothing and never remade after a person removed it. Real temp data store; the devices Library knows about are a hand-written stub.
/// </summary>
public sealed class MobileVersionHighRulesTests : IDisposable
{
    private readonly ExtrasWorld _world = new();

    public void Dispose() => _world.Dispose();

    private Task RulesAsync(params HighRuleFilter[] filters) =>
        _world.Store.SaveAsync(new MobileVersionSettings { High = new HighVersionRules { Enabled = true, Filters = filters } }, CancellationToken.None);

    // ── The rules decide which films get a High, after every Mobile ─────────────────────────────

    [Fact]
    public async Task ARuleForActionFilms_MakesHighOnlyForThoseFilms_AfterEveryMobileVersion()
    {
        var olderAction = _world.SeedFilm("Older action", genre: ExtrasWorld.ActionGenre, presentedAt: ExtrasWorld.Daytime.AddDays(-40));
        var newerAction = _world.SeedFilm("Newer action", genre: ExtrasWorld.ActionGenre, presentedAt: ExtrasWorld.Daytime.AddDays(-2));
        var comedy = _world.SeedFilm("A comedy", genre: ExtrasWorld.ComedyGenre, presentedAt: ExtrasWorld.Daytime.AddDays(-1));
        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre));

        var queueing = _world.Queueing();
        await queueing.QueueNewFilmsAsync(CancellationToken.None);
        var added = await queueing.QueueHighByRulesAsync(CancellationToken.None);

        Assert.Equal(2, added);
        var queue = await _world.Versions.ListQueueAsync(20);
        Assert.Equal(
            [
                (comedy.AssetId, "mobile"), (newerAction.AssetId, "mobile"), (olderAction.AssetId, "mobile"),
                (newerAction.AssetId, "high"), (olderAction.AssetId, "high"),
            ],
            queue.Select(row => (row.AssetId, row.Label)));
        Assert.Null(await _world.Versions.GetAsync(comedy.AssetId, MediaVersionLabels.High));
    }

    [Fact]
    public async Task ARuleThatNamesNoFilms_MakesNoHigh_AndASecondPassAddsNothingNew()
    {
        _world.SeedFilm("A comedy", genre: ExtrasWorld.ComedyGenre);
        var action = _world.SeedFilm("An action film", genre: ExtrasWorld.ActionGenre);
        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre));

        Assert.Equal(1, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));
        Assert.Equal(0, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));
        Assert.Equal(MediaVersionStates.Waiting, (await _world.Versions.GetAsync(action.AssetId, MediaVersionLabels.High))!.State);
    }

    [Fact]
    public async Task EveryFilterOfARuleMustMatch_AFilmOutsideTheFolderOrTooOldIsLeftOut()
    {
        var recent = _world.SeedFilm("Recent action", genre: ExtrasWorld.ActionGenre, presentedAt: DateTimeOffset.UtcNow.AddDays(-2));
        var old = _world.SeedFilm("Old action", genre: ExtrasWorld.ActionGenre, presentedAt: DateTimeOffset.UtcNow.AddDays(-90));
        await RulesAsync(
            new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre),
            new HighRuleFilter(HighRuleFilterKind.AddedInLastDays, Days: 30),
            new HighRuleFilter(HighRuleFilterKind.Folder, "films"));

        await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None);

        Assert.NotNull(await _world.Versions.GetAsync(recent.AssetId, MediaVersionLabels.High));
        Assert.Null(await _world.Versions.GetAsync(old.AssetId, MediaVersionLabels.High));
    }

    [Fact]
    public async Task TheResolutionFilter_KeepsOnlyFilmsAbove1080p()
    {
        var fourK = _world.SeedFilm("Four K", height: 2160, codec: "hevc");
        var hd = _world.SeedFilm("Plain HD", height: 1080, codec: "hevc");
        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.ResolutionAbove1080));

        await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None);

        Assert.NotNull(await _world.Versions.GetAsync(fourK.AssetId, MediaVersionLabels.High));
        Assert.Null(await _world.Versions.GetAsync(hd.AssetId, MediaVersionLabels.High));
    }

    [Fact]
    public async Task AFilmOf1080pH264_GetsNoHighFromTheRules_ButOneWhoseCodecAKnownDeviceCannotPlayDoes()
    {
        var film = _world.SeedFilm("Already fine", height: 1080, codec: "h264", genre: ExtrasWorld.ActionGenre);
        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre));

        Assert.Equal(0, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));
        Assert.Null(await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.High));

        var hevcFilm = _world.SeedFilm("Needs hevc", height: 1080, codec: "hevc", genre: ExtrasWorld.ActionGenre);
        _world.Devices.Devices.Add(new ClientCapabilitiesDto { VideoCodecs = ["h264"] });
        Assert.Equal(1, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));
        Assert.NotNull(await _world.Versions.GetAsync(hevcFilm.AssetId, MediaVersionLabels.High));
    }

    [Fact]
    public async Task AHighThatAPersonRemoved_IsNotRemadeByTheRules()
    {
        var film = _world.SeedFilm("Removed on purpose", genre: ExtrasWorld.ActionGenre);
        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre));
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Removed) with { RemovedOnPurpose = true });

        Assert.Equal(0, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));
        var row = (await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Removed, true), (row.State, row.RemovedOnPurpose));
    }

    [Fact]
    public async Task WithTheRulesSwitchedOff_OrTheFilmInAReadOnlyFolder_NoHighIsQueued()
    {
        _world.SeedFilm("In a managed folder", genre: ExtrasWorld.ActionGenre);
        var readOnly = _world.SeedFilm("In a read-only folder", managed: false, genre: ExtrasWorld.ActionGenre);
        await _world.Store.SaveAsync(new MobileVersionSettings
        {
            High = new HighVersionRules { Enabled = false, Filters = [new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre)] },
        }, CancellationToken.None);
        Assert.Equal(0, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));

        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre));
        Assert.Equal(1, await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None));
        Assert.Null(await _world.Versions.GetAsync(readOnly.AssetId, MediaVersionLabels.High));
    }

    // ── A person asks for High ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddingHigh_ForA1080pH264Film_IsRefusedWithAPlainReason_AndTheFilmSaysHighAddsNothing()
    {
        var film = _world.SeedFilm("Plays everywhere", height: 1080, codec: "h264");

        var added = await _world.Status().AddVersionAsync(film.WorkId, new AddFilmVersionRequest(), CancellationToken.None);
        var versions = await _world.Status().GetFilmVersionsAsync(film.WorkId, CancellationToken.None);

        Assert.Equal(MobileVersionFailure.Conflict, added.Failure);
        Assert.Equal(HighVersionPolicy.AddsNothingReason, added.Message);
        Assert.Null(await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.High));
        Assert.True(versions.Value!.HighAddsNothing);
        Assert.Equal(HighVersionPolicy.AddsNothingReason, versions.Value.HighAddsNothingReason);
        Assert.Null(versions.Value.HighSizeEstimateBytes);
    }

    [Fact]
    public async Task AddingHigh_ForA4KFilm_QueuesItAtOnce_AndTheFilmShowsASizeAndATimeEstimate()
    {
        var film = _world.SeedFilm("Big film", height: 2160, codec: "hevc", durationSeconds: 7200);
        _world.Measured(timesRealTime: 4);

        var before = await _world.Status().GetFilmVersionsAsync(film.WorkId, CancellationToken.None);
        var added = await _world.Status().AddVersionAsync(film.WorkId, new AddFilmVersionRequest(), CancellationToken.None);

        // Two hours at about 2.5 GB an hour is 5 GB; at 4 times real time the film takes 30 minutes.
        Assert.False(before.Value!.HighAddsNothing);
        Assert.Equal((5L * 1024 * 1024 * 1024, 30), (before.Value.HighSizeEstimateBytes, before.Value.HighTimeEstimateMinutes));
        Assert.True(added.IsSuccess);
        var row = (await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.High))!;
        Assert.Equal(MediaVersionStates.Waiting, row.State);
        Assert.NotNull(row.MakeNowAt);
    }

    [Fact]
    public async Task MakingAHighAgain_AfterAPersonRemovedIt_IsNotSecondGuessedByTheRules()
    {
        var film = _world.SeedFilm("Made again", height: 1080, codec: "h264");
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Removed) with { RemovedOnPurpose = true });

        var again = await _world.Status().MakeNowAsync(film.WorkId, new MakeMobileVersionNowRequest { Label = "high" }, CancellationToken.None);

        Assert.True(again.IsSuccess);
        var row = (await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Waiting, false), (row.State, row.RemovedOnPurpose));
    }

    // ── The estimate before saving ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheEstimate_CountsMatchingFilms_TheRoomTheyNeedAndTheTime_AndMatchesWhatTheQueueThenMakes()
    {
        _world.SeedFilm("Action one", height: 2160, genre: ExtrasWorld.ActionGenre, durationSeconds: 7200);
        var already = _world.SeedFilm("Action two", height: 2160, genre: ExtrasWorld.ActionGenre, durationSeconds: 3600);
        _world.SeedFilm("Action plays everywhere", height: 1080, codec: "h264", genre: ExtrasWorld.ActionGenre);
        _world.SeedFilm("A comedy", height: 2160, genre: ExtrasWorld.ComedyGenre);
        _world.SeedFilm("Action in a read-only folder", managed: false, height: 2160, genre: ExtrasWorld.ActionGenre);
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(already.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready));
        _world.Measured(timesRealTime: 4);
        var request = new MobileVersionEstimateRequest
        {
            Filters = [new MobileVersionHighFilterDto { Kind = "genre", Value = ExtrasWorld.ActionGenre }],
        };

        var estimate = (await _world.Status().EstimateAsync(request, CancellationToken.None)).Value!;
        await RulesAsync(new HighRuleFilter(HighRuleFilterKind.Genre, ExtrasWorld.ActionGenre));
        var made = await _world.Queueing().QueueHighByRulesAsync(CancellationToken.None);

        // Two useful films match (one already has its High), one more adds nothing. The one still to make is 2 hours: 5 GB, and at half of 4 times real time, 60 minutes.
        Assert.Equal((2, 1, 1), (estimate.FilmCount, estimate.ToMakeCount, estimate.SkippedAddsNothingCount));
        Assert.Equal(5L * 1024 * 1024 * 1024, estimate.TotalSizeBytes);
        Assert.Equal(60, estimate.EstimateMinutes);
        Assert.Equal(estimate.ToMakeCount, made);
    }

    [Fact]
    public async Task TheEstimate_RefusesARuleWithNoFilters_AndOneItDoesNotUnderstand()
    {
        var empty = await _world.Status().EstimateAsync(new MobileVersionEstimateRequest(), CancellationToken.None);
        var unknown = await _world.Status().EstimateAsync(
            new MobileVersionEstimateRequest { Filters = [new MobileVersionHighFilterDto { Kind = "colour", Value = "red" }] }, CancellationToken.None);

        Assert.Equal((MobileVersionFailure.Invalid, MobileVersionFailure.Invalid), (empty.Failure, unknown.Failure));
    }

    // ── Run now, cancel, keep ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunNow_StartsWaitingWorkOutsideTheHours_IsRefusedWhilePaused_AndEndsWithAPause()
    {
        var film = _world.SeedFilm("Waiting film");
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Waiting));
        _world.Measured();
        var status = _world.Status();

        var started = await status.RunNowAsync(CancellationToken.None);
        Assert.True(_world.Activity.RunNowActive);
        Assert.Equal(("running", "Running now", true), (started.Value!.State, started.Value.StateText, started.Value.RunNowActive));

        var paused = await status.PauseAsync(new MobileVersionPauseRequest { Hours = 2 }, CancellationToken.None);
        Assert.True(paused.IsSuccess);
        Assert.False(_world.Activity.RunNowActive);

        var refused = await status.RunNowAsync(CancellationToken.None);
        Assert.Equal(MobileVersionFailure.Conflict, refused.Failure);
        Assert.False(_world.Activity.RunNowActive);
    }

    [Fact]
    public async Task Cancel_TakesAWaitingVersionOffTheQueue_StopsTheRunningCopy_AndItIsNotMadeAgainByTheQueue()
    {
        var film = _world.SeedFilm("Cancelled film", createFile: true);
        var jobs = new SpyJobControl();
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.High, MediaVersionStates.Waiting));

        var result = await _world.Status(jobs).CancelAsync(film.WorkId, new CancelFilmVersionRequest { Label = "high" }, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var row = (await _world.Versions.GetAsync(film.AssetId, MediaVersionLabels.High))!;
        Assert.Equal((MediaVersionStates.Removed, true), (row.State, row.RemovedOnPurpose));
        Assert.Equal([(film.AssetId, MediaVersionLabels.High)], jobs.Cancelled);
        Assert.Empty(await _world.Versions.ListQueueAsync(10));
    }

    [Fact]
    public async Task Cancel_RefusesAVersionThatIsNotBeingMade()
    {
        var film = _world.SeedFilm("Finished film");
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(film.AssetId, MediaVersionLabels.Mobile, MediaVersionStates.Ready));

        var result = await _world.Status().CancelAsync(film.WorkId, new CancelFilmVersionRequest(), CancellationToken.None);

        Assert.Equal(MobileVersionFailure.Conflict, result.Failure);
    }

    [Fact]
    public async Task Keep_CountsAPlannedVersionAsUsedToday_AndKeepAllDoesItForEveryPlannedRemoval()
    {
        _world.LimitGb(1);
        var first = _world.SeedFilm("Kept alone", createFile: true);
        var second = _world.SeedFilm("Kept with all", createFile: true);
        var old = ExtrasWorld.Daytime.AddDays(-90);
        var big = 500_000_000L;
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(first.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready, old) with { SizeBytes = big, WarnedAt = old });
        await _world.Versions.UpsertAsync(ExtrasWorld.Row(second.AssetId, MediaVersionLabels.High, MediaVersionStates.Ready, old) with { SizeBytes = big });

        var alone = await _world.Status().KeepForNowAsync(first.WorkId, new KeepFilmVersionForNowRequest(), CancellationToken.None);
        var kept = (await _world.Versions.GetAsync(first.AssetId, MediaVersionLabels.High))!;
        Assert.True(alone.IsSuccess);
        Assert.Equal((ExtrasWorld.Daytime, null), (kept.LastUsedAt, kept.WarnedAt));

        var status = await _world.Status().KeepAllAsync(CancellationToken.None);
        var all = (await _world.Versions.GetAsync(second.AssetId, MediaVersionLabels.High))!;
        Assert.Equal(ExtrasWorld.Daytime, all.LastUsedAt);
        Assert.Null(status.CleanupWarning);
    }
}
