using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.Tests.LiveTv;

/// <summary>
/// The recording engine (spec live-tv-and-dvr WP4, WP5) with fake tuners and fake streams: booking and permission, tuner conflicts that never
/// drop a recording, the disk guard, recording with no screen open, the Engine restarting, and filing the result as TV.
/// </summary>
public sealed class LiveTvRecordingTests : IDisposable
{
    private readonly LiveTvWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static LiveStreamPlan Plan(MediaEngine.Domain.Models.MediaProbeResult? probe) => new(
        "repackage", "container-not-supported", true, true, "aac", 2, null, new MediaEngine.Contracts.Playback.PlaybackPathDto());

    private async Task<(LiveTvSource Source, LiveTvChannel Channel, LiveTvGuideEntry Program)> NewsAsync(int streams = 1, int startsInMinutes = 10, int minutes = 30)
    {
        var source = await _world.AddSourceAsync(streams, "HDHomeRun");
        var channel = await _world.AddChannelAsync(source);
        var program = LiveTvWorld.Program("Evening News", LiveTvWorld.Start.AddMinutes(startsInMinutes), TimeSpan.FromMinutes(minutes), 2, 4);
        await _world.AddGuideAsync(channel, program);
        return (source, channel, program);
    }

    private static ScheduleLiveTvRecordingRequest Once(LiveTvChannel channel, LiveTvGuideEntry program) =>
        new() { ChannelId = channel.Id, ProgramStartsAt = program.StartsAt, Scope = LiveTvRuleScopeNames.Once };

    private async Task<LiveTvRecording> OnlyRecordingAsync() => Assert.Single((await _world.Recordings.ListAsync(new LiveTvRecordingQuery())).Items);

    private async Task TickUntilAsync(Func<LiveTvRecording, bool> done)
    {
        await _world.Engine.TickAsync(default);
        await LiveTvWorld.UntilAsync(async () => done(await OnlyRecordingAsync()));
    }

    // ---- Who may record, and where ----

    [Fact]
    public async Task AKidsProfile_CannotRecord_UntilTheAdministratorAllowsIt()
    {
        var (_, channel, program) = await NewsAsync();
        var kid = _world.Caller("Kid", kids: true);

        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(kid, Once(channel, program), default));
        Assert.Equal(LiveTvRefusal.Forbidden, refused.Kind);

        await _world.Service.SetPermissionAsync(kid.ProfileId, true, default);
        var outcome = await _world.Service.ScheduleAsync(kid, Once(channel, program), default);
        Assert.NotNull(outcome.Recording);
    }

    [Fact]
    public async Task AStandardProfile_MayRecordByDefault_AndAnAdministratorCanStopThemAndGoBackToTheDefault()
    {
        var (_, channel, program) = await NewsAsync();
        var alex = _world.Caller("Alex");
        Assert.True(await _world.Permissions.CanRecordAsync(alex, default));

        await _world.Service.SetPermissionAsync(alex.ProfileId, false, default);
        Assert.False(await _world.Permissions.CanRecordAsync(alex, default));
        await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(alex, Once(channel, program), default));

        await _world.Service.SetPermissionAsync(alex.ProfileId, null, default);
        Assert.True(await _world.Permissions.CanRecordAsync(alex, default));
        Assert.True(await _world.Permissions.CanRecordAsync(_world.Caller("Admin", administrator: true), default));
    }

    [Fact]
    public async Task APermissionListShowsEveryProfile_WithKidsOffByDefault()
    {
        _world.AddProfile("Alex");
        _world.AddProfile("Kid", kids: true);

        var items = await _world.Service.ListPermissionsAsync(default);

        Assert.True(items.Single(item => item.Name == "Alex").CanRecord);
        var kid = items.Single(item => item.Name == "Kid");
        Assert.False(kid.CanRecord);
        Assert.True(kid.IsDefault);
    }

    [Fact]
    public async Task WithNoFolderChosen_BookingIsRefusedWithAPlainSentenceAndACode()
    {
        using var world = new LiveTvWorld(setUp: false);
        var source = await world.AddSourceAsync();
        var channel = await world.AddChannelAsync(source);
        var program = LiveTvWorld.Program("Evening News", LiveTvWorld.Start.AddMinutes(10), TimeSpan.FromMinutes(30));
        await world.AddGuideAsync(channel, program);

        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => world.Service.ScheduleAsync(world.Caller("Alex"), Once(channel, program), default));

        Assert.Equal("recording_not_set_up", refused.Code);
        Assert.Contains("administrator chooses where recordings are saved", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRecordingsFolder_MustBeInsideAManagedTvFolder_AndWritable()
    {
        var outside = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.SettingsService.SetFolderAsync(Path.Combine(_world.Root, "elsewhere"), default));
        var relative = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.SettingsService.SetFolderAsync("recordings", default));
        var readOnly = new LiveTvRecordingSettingsService(_world.Recordings, new FakeLibraryResolver(Path.Combine(_world.Root, "tv"), managed: false), _world.Clock);
        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => readOnly.SetFolderAsync(_world.RecordingsFolder, default));

        Assert.Equal(LiveTvRefusal.BadRequest, outside.Kind);
        Assert.Equal(LiveTvRefusal.BadRequest, relative.Kind);
        Assert.Contains("read-only", refused.Message, StringComparison.Ordinal);
        var saved = await _world.SettingsService.GetAsync(default);
        Assert.Equal(_world.RecordingsFolder, saved!.Folder);
        Assert.Equal("tv-library", saved.LibraryId);
    }

    // ---- Booking and conflicts ----

    [Fact]
    public async Task ABooking_NeedsAGuideProgram_ThatHasNotFinished()
    {
        var (_, channel, program) = await NewsAsync();
        var alex = _world.Caller("Alex");

        var nothing = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(
            alex, new ScheduleLiveTvRecordingRequest { ChannelId = channel.Id, ProgramStartsAt = LiveTvWorld.Start.AddHours(9) }, default));
        _world.Clock.Advance(TimeSpan.FromHours(2));
        var over = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(alex, Once(channel, program), default));

        Assert.Contains("nothing on that channel", nothing.Message, StringComparison.Ordinal);
        Assert.Contains("already finished", over.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BookingTheSameShowingTwice_IsOneRecording_AndSaysSo()
    {
        var (_, channel, program) = await NewsAsync();
        var alex = _world.Caller("Alex");

        var first = await _world.Service.ScheduleAsync(alex, Once(channel, program), default);
        var again = await _world.Service.ScheduleAsync(alex, Once(channel, program), default);

        Assert.Equal(first.Recording!.Id, again.Recording!.Id);
        Assert.Equal("It was already booked.", again.Note);
        await OnlyRecordingAsync();
    }

    [Fact]
    public async Task StartEarlyAndEndLate_MoveTheRecordingsOwnTimes_NotTheProgramsTimes()
    {
        var (_, channel, program) = await NewsAsync();
        var request = Once(channel, program);
        request.StartEarlyMinutes = 2;
        request.EndLateMinutes = 5;

        var recording = (await _world.Service.ScheduleAsync(_world.Caller("Alex"), request, default)).Recording!;

        Assert.Equal(program.StartsAt.AddMinutes(-2), recording.StartsAt);
        Assert.Equal(program.EndsAt.AddMinutes(5), recording.EndsAt);
        Assert.Equal(program.StartsAt, recording.ProgramStartsAt);
        var tooLong = Once(channel, program);
        tooLong.EndLateMinutes = 24 * 60;
        await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(_world.Caller("Alex"), tooLong, default));
    }

    [Fact]
    public async Task ASecondBookingAtTheSameTime_OnAOneTunerBox_IsRefused_NamingWhatIsBooked()
    {
        var (source, channel, program) = await NewsAsync(1);
        var other = LiveTvWorld.Program("Sports Night", program.StartsAt.AddMinutes(10), TimeSpan.FromMinutes(30));
        var second = await _world.AddChannelAsync(source, "KNBC");
        await _world.AddGuideAsync(second, other);
        var alex = _world.Caller("Alex");
        await _world.Service.ScheduleAsync(alex, Once(channel, program), default);

        var refused = await Assert.ThrowsAsync<LiveTvBusyException>(() => _world.Service.ScheduleAsync(
            alex, new ScheduleLiveTvRecordingRequest { ChannelId = second.Id, ProgramStartsAt = other.StartsAt }, default));

        Assert.StartsWith("The tuner on HDHomeRun is booked then: Evening News (", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("Cancel one to book this.", refused.Message, StringComparison.Ordinal);
        await OnlyRecordingAsync();
    }

    [Fact]
    public async Task ATwoTunerBox_TakesTwoAtOnce_ButNotThree()
    {
        var (source, channel, program) = await NewsAsync(2);
        var channels = new List<(LiveTvChannel Channel, LiveTvGuideEntry Program)> { (channel, program) };
        foreach (var name in new[] { "KNBC", "KCBS" })
        {
            var extra = await _world.AddChannelAsync(source, name);
            var entry = LiveTvWorld.Program("Show on " + name, program.StartsAt, TimeSpan.FromMinutes(30));
            await _world.AddGuideAsync(extra, entry);
            channels.Add((extra, entry));
        }

        var alex = _world.Caller("Alex");
        await _world.Service.ScheduleAsync(alex, Once(channels[0].Channel, channels[0].Program), default);
        await _world.Service.ScheduleAsync(alex, Once(channels[1].Channel, channels[1].Program), default);
        var refused = await Assert.ThrowsAsync<LiveTvBusyException>(() => _world.Service.ScheduleAsync(alex, Once(channels[2].Channel, channels[2].Program), default));

        Assert.StartsWith("Both tuners on HDHomeRun are booked then", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARuleForNewEpisodes_BooksEachEpisodeOnce_AndARuleForAllBooksTheRepeatsToo()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        var first = LiveTvWorld.Program("Mystery", LiveTvWorld.Start.AddDays(1), TimeSpan.FromHours(1), 1, 1);
        var second = LiveTvWorld.Program("Mystery", LiveTvWorld.Start.AddDays(2), TimeSpan.FromHours(1), 1, 2);
        var repeat = LiveTvWorld.Program("Mystery", LiveTvWorld.Start.AddDays(3), TimeSpan.FromHours(1), 1, 1);
        await _world.AddGuideAsync(channel, first, second, repeat);
        var alex = _world.Caller("Alex");

        var newOnly = await _world.Service.ScheduleAsync(alex, new ScheduleLiveTvRecordingRequest
        {
            ChannelId = channel.Id,
            ProgramStartsAt = first.StartsAt,
            Scope = LiveTvRuleScopeNames.SeriesNew,
            KeepLast = 3,
        }, default);

        Assert.Equal(2, newOnly.Booked);
        Assert.Equal(0, newOnly.Conflicts);
        Assert.Equal(3, newOnly.Rule!.KeepLast);
        Assert.Equal(2, (await _world.Recordings.ListAsync(new LiveTvRecordingQuery())).Total);

        var all = await _world.Service.ScheduleAsync(alex, new ScheduleLiveTvRecordingRequest
        {
            ChannelId = channel.Id,
            ProgramStartsAt = first.StartsAt,
            Scope = LiveTvRuleScopeNames.SeriesAll,
        }, default);

        Assert.Equal(1, all.Booked);
        Assert.Equal(3, (await _world.Recordings.ListAsync(new LiveTvRecordingQuery())).Total);
        Assert.Single(await _world.Service.ListRulesAsync(alex, default));
    }

    [Fact]
    public async Task ARuleShowingThatCannotFit_IsListedAsAConflict_NeverDropped_AndIsBookedOnceTheTunerFrees()
    {
        var (source, channel, program) = await NewsAsync(1, startsInMinutes: 60 * 24);
        var other = await _world.AddChannelAsync(source, "KNBC");
        var sports = LiveTvWorld.Program("Sports Night", program.StartsAt, TimeSpan.FromMinutes(30));
        await _world.AddGuideAsync(other, sports);
        var alex = _world.Caller("Alex");
        var blocker = (await _world.Service.ScheduleAsync(alex, Once(channel, program), default)).Recording!;

        var outcome = await _world.Service.ScheduleAsync(alex, new ScheduleLiveTvRecordingRequest
        {
            ChannelId = other.Id,
            ProgramStartsAt = sports.StartsAt,
            Scope = LiveTvRuleScopeNames.SeriesAll,
        }, default);

        Assert.Equal(0, outcome.Booked);
        Assert.Equal(1, outcome.Conflicts);
        Assert.Contains("nothing was dropped", outcome.Note, StringComparison.Ordinal);
        var conflict = (await _world.Recordings.ListAsync(new LiveTvRecordingQuery { Statuses = [LiveTvRecordingStatuses.Conflict] })).Items.Single();
        Assert.Contains("Evening News", conflict.StatusNote, StringComparison.Ordinal);

        Assert.True(await _world.Service.RemoveAsync(alex, blocker.Id, default));
        await _world.Engine.TickAsync(default);

        Assert.Equal(LiveTvRecordingStatuses.Scheduled, (await _world.Recordings.FindAsync(conflict.Id))!.Status);
    }

    [Fact]
    public async Task AConflictThatIsNeverResolved_BecomesMissedWithAnHonestNote_WhenItsTimeHasPassed()
    {
        var (source, channel, program) = await NewsAsync(1, startsInMinutes: 60 * 24);
        var other = await _world.AddChannelAsync(source, "KNBC");
        var sports = LiveTvWorld.Program("Sports Night", program.StartsAt, TimeSpan.FromMinutes(30));
        await _world.AddGuideAsync(other, sports);
        var alex = _world.Caller("Alex");
        await _world.Service.ScheduleAsync(alex, Once(channel, program), default);
        await _world.Service.ScheduleAsync(alex, new ScheduleLiveTvRecordingRequest { ChannelId = other.Id, ProgramStartsAt = sports.StartsAt, Scope = LiveTvRuleScopeNames.SeriesAll }, default);

        _world.Clock.Advance(TimeSpan.FromHours(30));
        await _world.Engine.TickAsync(default);

        var missed = (await _world.Recordings.ListAsync(new LiveTvRecordingQuery { Statuses = [LiveTvRecordingStatuses.Missed] })).Items;
        Assert.Contains(missed, recording => recording.Title == "Sports Night" && recording.StatusNote!.StartsWith("Not recorded", StringComparison.Ordinal));
    }

    // ---- Recording with no screen open ----

    [Fact]
    public async Task ABookedShowing_RecordsByItself_WhenItsTimeComes_AndIsFiledAsTvWhenItEnds()
    {
        var (_, channel, program) = await NewsAsync();
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);

        await _world.Engine.TickAsync(default);
        Assert.Empty(_world.Recorder.Requests);

        _world.Clock.Advance(TimeSpan.FromMinutes(11));
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording && _world.Recorder.Requests.Count == 1);

        var running = await OnlyRecordingAsync();
        Assert.EndsWith("Evening News - S02E04.ts.recording", running.FilePath, StringComparison.Ordinal);
        Assert.Equal(LiveTvWorld.Address, _world.Recorder.Requests[0].Address);
        Assert.Single(_world.Ledger.InUse(running.SourceId));
        Assert.Empty(_world.Intake.Queued);

        _world.Clock.Advance(TimeSpan.FromMinutes(30));
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recorded);

        var done = await OnlyRecordingAsync();
        Assert.EndsWith("Evening News - S02E04.ts", done.FilePath, StringComparison.Ordinal);
        Assert.True(File.Exists(done.FilePath));
        Assert.False(File.Exists(done.FilePath + RecordingFileNamer.InProgressEnding));
        Assert.Equal(64, done.FileBytes);
        Assert.Empty(_world.Ledger.InUse(done.SourceId));
        var queued = Assert.Single(_world.Intake.Queued);
        Assert.Equal((done.FilePath, "tv-library", "tv-source"), queued);
        Assert.NotNull((await _world.Recordings.FindAsync(done.Id))!.HandedToLibraryAt);
    }

    [Fact]
    public async Task AFileThatIsStillBeingRecorded_IsNeverHandedToTheLibrary()
    {
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);

        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);
        await _world.Engine.TickAsync(default);

        Assert.Empty(_world.Intake.Queued);
        Assert.EndsWith(RecordingFileNamer.InProgressEnding, (await OnlyRecordingAsync()).FilePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFinishedRecordingThatCouldNotBeHandedOver_IsTriedAgainOnTheNextTick()
    {
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);
        _world.Intake.Fail = true;
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);

        _world.Clock.Advance(TimeSpan.FromMinutes(40));
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recorded);
        Assert.Empty(_world.Intake.Queued);
        Assert.Null((await OnlyRecordingAsync()).HandedToLibraryAt);

        _world.Intake.Fail = false;
        await _world.Engine.TickAsync(default);

        Assert.Single(_world.Intake.Queued);
        Assert.NotNull((await OnlyRecordingAsync()).HandedToLibraryAt);
    }

    [Fact]
    public async Task ARecordingBooked_TakesTheTunerFromSomeoneWatching_WhoIsToldWhy_NeverTheOtherWayRound()
    {
        var (source, channel, program) = await NewsAsync(1);
        var alex = _world.Caller("Alex");
        await _world.Service.ScheduleAsync(alex, Once(channel, program), default);
        var watching = await _world.Streams.StartAsync(_world.Caller("Sam"), channel.Id, Plan, default);

        _world.Clock.Advance(TimeSpan.FromMinutes(11));
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);

        var sam = await _world.Streams.GetAsync(watching.Id, _world.Caller("Admin", administrator: true), default);
        Assert.Equal(LiveTvStreamStates.Ended, sam!.State);
        Assert.Equal("Live TV stopped because a scheduled recording of Evening News needed the tuner.", sam.EndedReason);
        Assert.Equal(TunerUseKind.Recording, _world.Ledger.InUse(source.Id).Single().Kind);
    }

    [Fact]
    public async Task WhileARecordingRuns_ANewViewerOnAOneTunerBox_IsRefused_NamingTheRecording()
    {
        var (_, channel, program) = await NewsAsync(1, startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);

        var refused = await Assert.ThrowsAsync<LiveTvBusyException>(() => _world.Streams.StartAsync(_world.Caller("Sam"), channel.Id, Plan, default));

        Assert.Equal("The tuner on HDHomeRun is busy: Evening News is recording on KABC. Stop one to continue.", refused.Message);
    }

    [Fact]
    public async Task RecordThis_NeedsASecondStream_AndRefusesWhenTheOnlyOneIsWatching()
    {
        var (_, channel, _) = await NewsAsync(1, startsInMinutes: -5);
        var alex = _world.Caller("Alex");
        await _world.Streams.StartAsync(alex, channel.Id, Plan, default);

        var refused = await Assert.ThrowsAsync<LiveTvBusyException>(() => _world.Service.RecordNowAsync(alex, new RecordLiveTvNowRequest { ChannelId = channel.Id }, default));
        Assert.Equal("The tuner on HDHomeRun is busy: Alex is watching KABC. Stop one to continue.", refused.Message);

        var twoTuners = await _world.AddSourceAsync(2, "Two");
        var second = await _world.AddChannelAsync(twoTuners, "Second");
        await _world.Streams.StartAsync(alex, second.Id, Plan, default);
        var recording = await _world.Service.RecordNowAsync(alex, new RecordLiveTvNowRequest { ChannelId = second.Id, Minutes = 20 }, default);
        Assert.Equal(LiveTvRecordingStatuses.Recording, recording.Status);
        Assert.Equal(2, _world.Ledger.InUse(twoTuners.Id).Count);
    }

    [Fact]
    public async Task APersonStoppingARunningRecording_KeepsWhatWasRecorded()
    {
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        var alex = _world.Caller("Alex");
        var booked = (await _world.Service.ScheduleAsync(alex, Once(channel, program), default)).Recording!;
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);
        await LiveTvWorld.UntilAsync(() => Task.FromResult(_world.Recorder.Requests.Count == 1));

        Assert.True(await _world.Service.RemoveAsync(alex, booked.Id, default));
        await LiveTvWorld.UntilAsync(async () => (await OnlyRecordingAsync()).Status == LiveTvRecordingStatuses.Partial);

        var kept = await OnlyRecordingAsync();
        Assert.Contains("You stopped this recording", kept.StatusNote, StringComparison.Ordinal);
        Assert.True(File.Exists(kept.FilePath));
        Assert.Empty(_world.Ledger.InUse(kept.SourceId));
    }

    [Fact]
    public async Task APersonCannotCancelSomeoneElsesRecording_ButAnAdministratorCan()
    {
        var (_, channel, program) = await NewsAsync();
        var booked = (await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default)).Recording!;

        await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.RemoveAsync(_world.Caller("Sam"), booked.Id, default));
        Assert.True(await _world.Service.RemoveAsync(_world.Caller("Admin", administrator: true), booked.Id, default));

        Assert.Equal(LiveTvRecordingStatuses.Cancelled, (await OnlyRecordingAsync()).Status);
    }

    [Fact]
    public async Task ADroppedStream_IsPickedUpAgain_IntoTheSameFile_AndTheNoteSaysSo()
    {
        _world.Recorder.EndsAtOnce = call => call == 1;
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);

        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);
        await LiveTvWorld.UntilAsync(() => Task.FromResult(_world.Recorder.Requests.Count == 2));
        _world.Clock.Advance(TimeSpan.FromMinutes(40));
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recorded);

        Assert.False(_world.Recorder.Requests[0].Append);
        Assert.True(_world.Recorder.Requests[1].Append);
        var done = await OnlyRecordingAsync();
        Assert.Contains("dropped 1 time(s) and was picked up again", done.StatusNote, StringComparison.Ordinal);
        Assert.Equal(128, done.FileBytes);
    }

    [Fact]
    public async Task AStreamThatNeverComesBack_EndsPartial_WithAnHonestNote_AndKeepsTheFile()
    {
        _world.Recorder.EndsAtOnce = _ => true;
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);

        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Partial);

        var kept = await OnlyRecordingAsync();
        Assert.Contains("could not be picked up again", kept.StatusNote, StringComparison.Ordinal);
        Assert.True(File.Exists(kept.FilePath));
        Assert.Equal(3, _world.Recorder.Requests.Count);
    }

    [Fact]
    public async Task AChannelThatSendsNothing_IsFailed_WithAPlainNote_AndLeavesNoEmptyFile()
    {
        _world.Recorder.BytesPerCall = 0;
        _world.Recorder.EndsAtOnce = _ => true;
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);

        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Failed);

        var failed = await OnlyRecordingAsync();
        Assert.Contains("did not send anything", failed.StatusNote, StringComparison.Ordinal);
        Assert.Null(failed.FilePath);
        Assert.Empty(Directory.EnumerateFiles(_world.RecordingsFolder, "*", SearchOption.AllDirectories));
    }

    // ---- The disk guard ----

    [Fact]
    public async Task WhenTheDriveIsNearlyFull_NewBookingsArePaused_WithASentence_AndNothingRecordedIsDeleted()
    {
        var (_, channel, program) = await NewsAsync();
        var kept = Path.Combine(_world.RecordingsFolder, "Old Show", "Old Show - S01E01.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        await File.WriteAllBytesAsync(kept, [1, 2, 3]);
        _world.Disk.Free = 5 * FakeDiskSpace.Gigabyte;

        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default));
        var summary = await _world.Service.SummaryAsync(_world.Caller("Alex"), default);

        Assert.Equal("disk_low", refused.Code);
        Assert.Contains("Nothing already recorded is deleted", refused.Message, StringComparison.Ordinal);
        Assert.True(summary.RecordingsPaused);
        Assert.Contains("New recordings are paused: only 5 GB is free", summary.Warning, StringComparison.Ordinal);
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public async Task ABookingWhoseTimeComesWhenTheDriveIsFull_IsMissedWithANote_NotSilentlyDropped()
    {
        var (_, channel, program) = await NewsAsync();
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);
        _world.Disk.Free = 3 * FakeDiskSpace.Gigabyte;

        _world.Clock.Advance(TimeSpan.FromMinutes(11));
        await _world.Engine.TickAsync(default);

        var missed = await OnlyRecordingAsync();
        Assert.Equal(LiveTvRecordingStatuses.Missed, missed.Status);
        Assert.Contains("only 3 GB was free", missed.StatusNote, StringComparison.Ordinal);
        Assert.Empty(_world.Recorder.Requests);
    }

    [Fact]
    public async Task ARecordingThatFillsTheDrive_StopsEarly_KeepsItsFile_AndSaysWhy()
    {
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);
        await LiveTvWorld.UntilAsync(() => Task.FromResult(_world.Recorder.Requests.Count == 1));

        _world.Disk.Free = FakeDiskSpace.Gigabyte;
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Partial);

        var kept = await OnlyRecordingAsync();
        Assert.Contains("the drive was nearly full (1 GB free)", kept.StatusNote, StringComparison.Ordinal);
        Assert.Contains("nothing already recorded was deleted", kept.StatusNote, StringComparison.Ordinal);
        Assert.True(File.Exists(kept.FilePath));
    }

    // ---- The Engine restarting ----

    [Fact]
    public async Task AfterARestart_ARecordingStillInItsTime_CarriesOnIntoTheSameFile_AndSaysThereIsAGap()
    {
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);
        await LiveTvWorld.UntilAsync(() => Task.FromResult(_world.Recorder.Requests.Count == 1));

        await _world.Engine.StopForShutdownAsync();
        Assert.Equal(LiveTvRecordingStatuses.Recording, (await OnlyRecordingAsync()).Status);
        Assert.Empty(_world.Ledger.InUse((await OnlyRecordingAsync()).SourceId));

        var restarted = _world.RestartEngine();
        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        await restarted.TickAsync(default);
        await LiveTvWorld.UntilAsync(() => Task.FromResult(_world.Recorder.Requests.Count == 2));

        Assert.True(_world.Recorder.Requests[1].Append);
        var running = await OnlyRecordingAsync();
        Assert.Equal(LiveTvRecordingStatuses.Recording, running.Status);
        Assert.Contains("The Engine restarted", running.StatusNote, StringComparison.Ordinal);
        Assert.Contains("a gap of a few minutes may be missing", running.StatusNote, StringComparison.Ordinal);
        Assert.Equal(2, running.Attempts);
    }

    [Fact]
    public async Task AfterARestart_ARecordingWhoseTimeIsOver_IsReportedPartial_WithItsFileKept()
    {
        var (_, channel, program) = await NewsAsync(startsInMinutes: -5, minutes: 20);
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);
        await TickUntilAsync(recording => recording.Status == LiveTvRecordingStatuses.Recording);
        await LiveTvWorld.UntilAsync(() => Task.FromResult(_world.Recorder.Requests.Count == 1));
        await _world.Engine.StopForShutdownAsync();

        _world.Clock.Advance(TimeSpan.FromHours(1));
        var restarted = _world.RestartEngine();
        await restarted.TickAsync(default);

        var kept = await OnlyRecordingAsync();
        Assert.Equal(LiveTvRecordingStatuses.Partial, kept.Status);
        Assert.Contains("The Engine restarted", kept.StatusNote, StringComparison.Ordinal);
        Assert.Contains("What was recorded is kept", kept.StatusNote, StringComparison.Ordinal);
        Assert.True(File.Exists(kept.FilePath));
        Assert.EndsWith(".ts", kept.FilePath, StringComparison.Ordinal);
        Assert.Single(_world.Intake.Queued);
        Assert.Single(_world.Recorder.Requests);
    }

    [Fact]
    public async Task ABookingWhoseTimeWentByWhileTheEngineWasOff_IsReportedMissed_NotLeftScheduled()
    {
        var (_, channel, program) = await NewsAsync();
        await _world.Service.ScheduleAsync(_world.Caller("Alex"), Once(channel, program), default);

        _world.Clock.Advance(TimeSpan.FromHours(3));
        await _world.RestartEngine().TickAsync(default);

        var missed = await OnlyRecordingAsync();
        Assert.Equal(LiveTvRecordingStatuses.Missed, missed.Status);
        Assert.Equal("Not recorded: the Engine was not running when this was due.", missed.StatusNote);
    }

    // ---- Keep last N, and the lists ----

    [Fact]
    public async Task KeepLastN_OnlyNotesTheRecordingsBeyondTheLimit_AndDeletesNothing()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        var alex = _world.Caller("Alex");
        var profile = alex.ProfileId;
        var rule = new LiveTvRecordingRule
        {
            Id = Guid.NewGuid(),
            ProfileId = profile,
            Scope = LiveTvRuleScopes.SeriesAll,
            Title = "Mystery",
            TitleKey = LiveTvKeys.TitleKey("Mystery"),
            ChannelId = channel.Id,
            ChannelName = "KABC",
            KeepLast = 1,
            CreatedAt = LiveTvWorld.Start,
            UpdatedAt = LiveTvWorld.Start,
        };
        await _world.Recordings.AddRuleAsync(rule);
        var oldFiles = new List<string>();
        for (var day = 1; day <= 2; day++)
        {
            var path = Path.Combine(_world.RecordingsFolder, "Mystery", $"Mystery - old {day}.ts");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, new byte[100]);
            oldFiles.Add(path);
            await _world.Recordings.AddAsync(new LiveTvRecording
            {
                Id = Guid.NewGuid(),
                RuleId = rule.Id,
                ProfileId = profile,
                ChannelId = channel.Id,
                ChannelName = "KABC",
                SourceId = source.Id,
                SourceName = source.Name,
                Title = "Mystery",
                TitleKey = rule.TitleKey,
                ProgramKey = "old" + day,
                ProgramStartsAt = LiveTvWorld.Start.AddDays(-10 + day),
                ProgramEndsAt = LiveTvWorld.Start.AddDays(-10 + day).AddHours(1),
                StartsAt = LiveTvWorld.Start.AddDays(-10 + day),
                EndsAt = LiveTvWorld.Start.AddDays(-10 + day).AddHours(1),
                Status = LiveTvRecordingStatuses.Recorded,
                FilePath = path,
                FileBytes = 100,
                FinishedAt = LiveTvWorld.Start,
                HandedToLibraryAt = LiveTvWorld.Start,
                CreatedAt = LiveTvWorld.Start,
                UpdatedAt = LiveTvWorld.Start,
            });
        }

        await _world.AddGuideAsync(channel, LiveTvWorld.Program("Mystery", LiveTvWorld.Start.AddMinutes(1), TimeSpan.FromMinutes(20), 1, 9));
        await _world.Booker.ApplyRuleAsync(rule, default);
        _world.Clock.Advance(TimeSpan.FromMinutes(2));
        await TickUntilAsync2(recording => recording.Status == LiveTvRecordingStatuses.Recording && recording.ProgramKey != "old1" && recording.ProgramKey != "old2");
        _world.Clock.Advance(TimeSpan.FromHours(1));
        await _world.Engine.TickAsync(default);
        await LiveTvWorld.UntilAsync(async () =>
        {
            var finished = await _world.Recordings.ListRecordedForRuleAsync(rule.Id);
            return finished.Count == 3 && finished[1].StatusNote is not null;
        });

        var recorded = await _world.Recordings.ListRecordedForRuleAsync(rule.Id);
        Assert.All(oldFiles, path => Assert.True(File.Exists(path)));
        Assert.Contains("Beyond the keep-last 1 limit", recorded[0].StatusNote, StringComparison.Ordinal);
        Assert.Contains("Library never deletes recordings by itself", recorded[1].StatusNote, StringComparison.Ordinal);
        Assert.DoesNotContain("keep-last", recorded[2].StatusNote ?? string.Empty, StringComparison.Ordinal);
    }

    private async Task TickUntilAsync2(Func<LiveTvRecording, bool> any)
    {
        await _world.Engine.TickAsync(default);
        await LiveTvWorld.UntilAsync(async () => (await _world.Recordings.ListAsync(new LiveTvRecordingQuery { Limit = 100 })).Items.Any(any));
    }

    [Fact]
    public async Task TheSummary_CountsWhatIsComingRunningAndKept_AndAProfileWithALimitNeverSeesAProgramAboveIt()
    {
        var (_, channel, program) = await NewsAsync();
        var rated = LiveTvWorld.Program("Late Movie", program.EndsAt.AddMinutes(5), TimeSpan.FromHours(2), rating: "TV-MA");
        await _world.AddGuideAsync(channel, program, rated);
        var alex = _world.Caller("Alex");
        await _world.Service.ScheduleAsync(alex, Once(channel, program), default);
        await _world.Service.ScheduleAsync(alex, new ScheduleLiveTvRecordingRequest { ChannelId = channel.Id, ProgramStartsAt = rated.StartsAt }, default);
        var kid = _world.Caller("Kid", kids: true, allows: rating => rating is null);
        await _world.Service.SetPermissionAsync(kid.ProfileId, true, default);

        var summary = await _world.Service.SummaryAsync(alex, default);
        var kidsList = await _world.Service.ListAsync(kid, null, null, false, 100, 0, false, default);
        var adminList = await _world.Service.ListAsync(_world.Caller("Admin", administrator: true, allows: _ => false), null, null, false, 100, 0, false, default);
        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Service.ScheduleAsync(kid, new ScheduleLiveTvRecordingRequest { ChannelId = channel.Id, ProgramStartsAt = rated.StartsAt }, default));

        Assert.Equal(2, summary.Upcoming);
        Assert.True(summary.IsSetUp);
        Assert.True(summary.CanRecord);
        Assert.False(summary.RecordingsPaused);
        Assert.Equal(["Evening News"], kidsList.Items.Select(item => item.Title));
        Assert.Equal(2, adminList.Total);
        Assert.Equal(LiveTvRefusal.Forbidden, refused.Kind);
    }
}
