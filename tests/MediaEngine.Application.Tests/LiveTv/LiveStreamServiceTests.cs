using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.Tests.LiveTv;

/// <summary>Watching Live TV (spec live-tv-and-dvr WP3): the stream starts through the ladder, frees its tuner, and refuses with a plain sentence when the tuners are busy.</summary>
public sealed class LiveStreamServiceTests : IDisposable
{
    private readonly LiveTvWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static LiveStreamPlan Plan(MediaProbeResult? probe) => new(
        PlaybackRungs.Repackage, "container-not-supported", true, true, "aac", 2, null,
        new PlaybackPathDto { Rung = PlaybackRungs.Repackage, Reason = "A live channel is cut into pieces" });

    [Fact]
    public async Task AChannel_StartsAsALiveStream_WithNowAndNext_AndARewindWindowOfTheBuffer()
    {
        var source = await _world.AddSourceAsync(2);
        var channel = await _world.AddChannelAsync(source);
        await _world.AddGuideAsync(
            channel,
            LiveTvWorld.Program("Evening News", LiveTvWorld.Start.AddMinutes(-30), TimeSpan.FromHours(1)),
            LiveTvWorld.Program("Weather", LiveTvWorld.Start.AddMinutes(30), TimeSpan.FromHours(1)));
        var viewer = _world.Caller("Alex");

        var stream = await _world.Streams.StartAsync(viewer, channel.Id, Plan, default);

        Assert.Equal(LiveTvStreamStates.Live, stream.State);
        Assert.True(stream.IsLive);
        Assert.Equal("KABC", stream.ChannelName);
        Assert.Equal("Evening News", stream.Now!.Title);
        Assert.Equal("Weather", stream.Next!.Title);
        Assert.Equal(120 * 60, stream.MaxRewindSeconds);
        Assert.Equal(PlaybackRungs.Repackage, stream.PlaybackPath!.Rung);
        Assert.Equal(PlaybackPathPhases.Ready, stream.PlaybackPath.Phase);
        Assert.True(Directory.Exists(Path.Combine(_world.Streams.Root, stream.Id.ToString("N"))));
    }

    [Fact]
    public async Task TheLadder_IsGivenWhatTheStreamHolds_AndItsPlanReachesThePackager()
    {
        var source = await _world.AddSourceAsync();
        var channel = await _world.AddChannelAsync(source);
        MediaProbeResult? seen = null;

        await _world.Streams.StartAsync(_world.Caller("Alex"), channel.Id, probe =>
        {
            seen = probe;
            return Plan(probe) with { Rung = PlaybackRungs.EncodePicture, CopyVideo = false, MaxHeight = 720 };
        }, default);

        Assert.Equal("h264", seen!.VideoCodec);
        var run = Assert.Single(_world.Packager.Runs);
        Assert.Equal(PlaybackRungs.EncodePicture, run.Plan.Rung);
        Assert.Equal(720, run.Plan.MaxHeight);
        Assert.Equal(LiveTvWorld.Address, run.Address);
        Assert.Equal(120 * 60 / 4, run.ListSegments);
    }

    [Fact]
    public async Task AStreamTheProbeCouldNotRead_IsStillOffered_ToTheLadderWithNoFacts()
    {
        var source = await _world.AddSourceAsync();
        var channel = await _world.AddChannelAsync(source);
        _world.Probe.Result = null;
        var asked = false;

        var stream = await _world.Streams.StartAsync(_world.Caller("Alex"), channel.Id, probe =>
        {
            asked = probe is null;
            return Plan(probe);
        }, default);

        Assert.True(asked);
        Assert.Equal(LiveTvStreamStates.Live, stream.State);
    }

    [Fact]
    public async Task WhenEveryStreamIsInUse_TheStartIsRefused_NamingWhoIsWatching_AndStoppingThemFreesIt()
    {
        var source = await _world.AddSourceAsync(1, "HDHomeRun");
        var channel = await _world.AddChannelAsync(source);
        var alex = _world.Caller("Alex");
        var sam = _world.Caller("Sam");
        var first = await _world.Streams.StartAsync(alex, channel.Id, Plan, default);

        var refused = await Assert.ThrowsAsync<LiveTvBusyException>(() => _world.Streams.StartAsync(sam, channel.Id, Plan, default));

        Assert.Equal("The tuner on HDHomeRun is busy: Alex is watching KABC. Stop one to continue.", refused.Message);
        Assert.Equal(LiveTvRefusal.Busy, refused.Kind);
        Assert.Equal("tuners_busy", refused.Code);
        Assert.Single(refused.Busy.InUse);

        Assert.True(await _world.Streams.StopAsync(first.Id, alex, default));
        var second = await _world.Streams.StartAsync(sam, channel.Id, Plan, default);
        Assert.Equal(LiveTvStreamStates.Live, second.State);
    }

    [Fact]
    public async Task AnIptvSource_HonoursItsStreamsAtOnceNumber_LikeATuner()
    {
        var source = await _world.AddSourceAsync(2, "Provider", LiveTvSourceKinds.Iptv);
        var one = await _world.AddChannelAsync(source, "One");
        var two = await _world.AddChannelAsync(source, "Two");
        var three = await _world.AddChannelAsync(source, "Three");
        await _world.Streams.StartAsync(_world.Caller("A"), one.Id, Plan, default);
        await _world.Streams.StartAsync(_world.Caller("B"), two.Id, Plan, default);

        var refused = await Assert.ThrowsAsync<LiveTvBusyException>(() => _world.Streams.StartAsync(_world.Caller("C"), three.Id, Plan, default));

        Assert.Equal(2, refused.Busy.Limit);
        Assert.StartsWith("Both streams Provider allows are in use: A is watching One and B is watching Two.", refused.Message);
    }

    [Fact]
    public async Task ASecondStart_OfTheSameChannelBySamePerson_GivesBackTheSameStream()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        var alex = _world.Caller("Alex");

        var first = await _world.Streams.StartAsync(alex, channel.Id, Plan, default);
        var again = await _world.Streams.StartAsync(alex, channel.Id, Plan, default);

        Assert.Equal(first.Id, again.Id);
        Assert.Single(_world.Packager.Runs);
    }

    [Fact]
    public async Task AProgramRatedAboveTheProfilesLimit_IsRefused_BeforeATunerIsTaken()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        await _world.AddGuideAsync(channel, LiveTvWorld.Program("Late Movie", LiveTvWorld.Start.AddMinutes(-10), TimeSpan.FromHours(2), rating: "TV-MA"));
        var kid = _world.Caller("Kid", kids: true, allows: rating => rating is null or "TV-Y" or "TV-G");

        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Streams.StartAsync(kid, channel.Id, Plan, default));

        Assert.Equal(LiveTvRefusal.Forbidden, refused.Kind);
        Assert.Empty(_world.Ledger.InUse(source.Id));
        Assert.Empty(_world.Packager.Runs);
    }

    [Fact]
    public async Task AStreamThatRunsIntoAProgramRatedAboveTheLimit_IsEndedAtTheNextLook_WithAPlainSentence()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        await _world.AddGuideAsync(
            channel,
            LiveTvWorld.Program("Cartoons", LiveTvWorld.Start.AddMinutes(-10), TimeSpan.FromMinutes(30), rating: "TV-Y"),
            LiveTvWorld.Program("Late Movie", LiveTvWorld.Start.AddMinutes(20), TimeSpan.FromHours(2), rating: "TV-MA"));
        var kid = _world.Caller("Kid", kids: true, allows: rating => rating is null or "TV-Y");
        var stream = await _world.Streams.StartAsync(kid, channel.Id, Plan, default);

        Assert.Equal(0, await _world.Streams.EndIdleAsync());
        _world.Clock.Advance(TimeSpan.FromMinutes(25));
        var ended = await _world.Streams.EndIdleAsync();

        Assert.Equal(1, ended);
        var gone = await _world.Streams.GetAsync(stream.Id, kid, default);
        Assert.Equal(LiveTvStreamStates.Ended, gone!.State);
        Assert.Equal("Live TV stopped because the program that is on now is rated above this profile's limit.", gone.EndedReason);
        Assert.Empty(_world.Ledger.InUse(source.Id));
    }

    [Fact]
    public async Task AStreamThatCannotStart_IsRefusedWithAPlainSentence_NamesNoAddress_AndFreesTheTuner()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        _world.Packager.Fail = true;

        var refused = await Assert.ThrowsAsync<LiveTvRefusedException>(() => _world.Streams.StartAsync(_world.Caller("Alex"), channel.Id, Plan, default));

        Assert.Equal(LiveTvRefusal.Unavailable, refused.Kind);
        Assert.DoesNotContain("192.168", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_world.Ledger.InUse(source.Id));
    }

    [Fact]
    public async Task AStreamNobodyAsksAbout_EndsAfterTheIdleTime_AndFreesItsTuner_ButAKeepAliveKeepsIt()
    {
        var source = await _world.AddSourceAsync(2);
        var one = await _world.AddChannelAsync(source, "One");
        var two = await _world.AddChannelAsync(source, "Two");
        var alex = _world.Caller("Alex");
        var sam = _world.Caller("Sam");
        var forgotten = await _world.Streams.StartAsync(alex, one.Id, Plan, default);
        var paused = await _world.Streams.StartAsync(sam, two.Id, Plan, default);

        _world.Clock.Advance(TimeSpan.FromMinutes(20));
        Assert.True(_world.Streams.KeepAlive(paused.Id, sam));
        _world.Clock.Advance(TimeSpan.FromMinutes(15));
        var ended = await _world.Streams.EndIdleAsync();

        Assert.Equal(1, ended);
        var gone = await _world.Streams.GetAsync(forgotten.Id, alex, default);
        Assert.Equal(LiveTvStreamStates.Ended, gone!.State);
        Assert.Contains("nobody watching", gone.EndedReason, StringComparison.Ordinal);
        Assert.Equal(LiveTvStreamStates.Live, (await _world.Streams.GetAsync(paused.Id, sam, default))!.State);
        Assert.Single(_world.Ledger.InUse(source.Id));
    }

    [Fact]
    public async Task AStream_IsOnlyServedToItsOwner_OrAnAdministrator_AndNeverOutsideItsFolder()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        var alex = _world.Caller("Alex");
        var stream = await _world.Streams.StartAsync(alex, channel.Id, Plan, default);
        var stranger = _world.Caller("Sam");
        var admin = _world.Caller("Admin", administrator: true);

        Assert.True(_world.Streams.CanAccess(stream.Id, alex));
        Assert.False(_world.Streams.CanAccess(stream.Id, stranger));
        Assert.True(_world.Streams.CanAccess(stream.Id, admin));
        Assert.Null(await _world.Streams.GetAsync(stream.Id, stranger, default));
        using (var playlist = _world.Streams.OpenResource(stream.Id, ILiveStreamPackager.PlaylistName))
        {
            Assert.NotNull(playlist);
        }

        Assert.Null(_world.Streams.OpenResource(stream.Id, "../../library.db"));
        Assert.Null(_world.Streams.OpenResource(stream.Id, "notes.txt"));
        Assert.Null(_world.Streams.OpenResource(Guid.NewGuid(), ILiveStreamPackager.PlaylistName));
    }

    [Fact]
    public async Task ADifferentProfile_CannotStopSomeoneElsesStream_ButAnAdministratorCan()
    {
        var source = await _world.AddSourceAsync(1);
        var channel = await _world.AddChannelAsync(source);
        var stream = await _world.Streams.StartAsync(_world.Caller("Alex"), channel.Id, Plan, default);

        Assert.False(await _world.Streams.StopAsync(stream.Id, _world.Caller("Sam"), default));
        Assert.True(await _world.Streams.StopAsync(stream.Id, _world.Caller("Admin", administrator: true), default));
        Assert.Empty(_world.Ledger.InUse(source.Id));
    }

    [Fact]
    public async Task TheTunerStatus_ListsEverySourceWithWhatIsUsingIt()
    {
        var source = await _world.AddSourceAsync(2, "HDHomeRun");
        var channel = await _world.AddChannelAsync(source);
        await _world.Streams.StartAsync(_world.Caller("Alex"), channel.Id, Plan, default);

        var status = await _world.Streams.TunerStatusAsync(default);

        var item = Assert.Single(status);
        Assert.Equal("HDHomeRun", item.Source.Name);
        Assert.Equal("Alex", Assert.Single(item.InUse).ProfileName);
    }

    [Fact]
    public async Task EndingStreamsForARecording_EndsTheNewestViewerFirst_WithASentenceOnTheirStream()
    {
        var source = await _world.AddSourceAsync(2);
        var one = await _world.AddChannelAsync(source, "One");
        var two = await _world.AddChannelAsync(source, "Two");
        var early = _world.Caller("Early");
        var late = _world.Caller("Late");
        var first = await _world.Streams.StartAsync(early, one.Id, Plan, default);
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await _world.Streams.StartAsync(late, two.Id, Plan, default);

        var ended = await _world.Streams.EndForRecordingAsync(source.Id, 1, "Evening News");

        Assert.Equal(1, ended);
        Assert.Equal(LiveTvStreamStates.Live, (await _world.Streams.GetAsync(first.Id, early, default))!.State);
        var lost = await _world.Streams.GetAsync(second.Id, late, default);
        Assert.Equal(LiveTvStreamStates.Ended, lost!.State);
        Assert.Equal("Live TV stopped because a scheduled recording of Evening News needed the tuner.", lost.EndedReason);
    }
}
