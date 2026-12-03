using System.Text;
using System.Text.Json;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.LiveTv;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.LiveTv;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests.LiveTv;

/// <summary>
/// Live TV in the shell (spec live-tv-and-dvr WP3): the playback decision ladder is asked for every live stream, a refused start tells the person what
/// is using the tuners, and a stream's pieces are only served to the person who started it.
/// </summary>
public sealed class LiveTvWatchingTests : IDisposable
{
    private static readonly PlaybackConnectionContextDto Home = new();
    private static readonly PlaybackConnectionContextDto Away = new() { ConnectionPath = PlaybackConnectionPaths.RemoteDirect };
    private static readonly NetworkStreamingSettings Unlimited = new();

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-live-watch-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is harmless.
        }
    }

    private static PlaybackProfileDto Web => PlaybackCapabilitiesService.ProfileFor("web");

    private static MediaProbeResult Broadcast(string video = "h264", string audio = "aac", int height = 1080, int channels = 2) =>
        new() { VideoCodec = video, AudioCodec = audio, Height = height, Channels = channels };

    private static LiveStreamPlan Decide(
        MediaProbeResult? probe, PlaybackConnectionContextDto? connection = null, NetworkStreamingSettings? network = null, PlaybackChoices? choices = null, PlaybackProfileDto? profile = null) =>
        LiveTvStreamPlanner.Decide(probe, profile ?? Web, choices ?? PlaybackChoices.Automatic, connection ?? Home, network ?? Unlimited, null, null);

    // ---- The ladder ----

    [Fact]
    public void AnH264ChannelWithAacSound_IsCutIntoPieces_WithNothingEncoded()
    {
        var plan = Decide(Broadcast());

        Assert.Equal(PlaybackRungs.Repackage, plan.Rung);
        Assert.True(plan.CopyVideo);
        Assert.True(plan.CopyAudio);
        Assert.Equal(PlaybackRungs.Repackage, plan.Path.Rung);
        Assert.Contains("rewound", plan.Path.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ALiveStream_NeverPlaysAsItIs_EvenForAPlayerThatPlaysTheFileDirectly()
    {
        var plan = Decide(Broadcast(), profile: Web with { SupportedContainers = [.. Web.SupportedContainers, "ts"] });

        Assert.NotEqual(PlaybackRungs.Direct, plan.Rung);
        Assert.Equal(PlaybackRungs.Repackage, plan.Rung);
    }

    [Fact]
    public void AnMpeg2Channel_ForABrowser_HasItsPictureEncoded_ButAacSoundIsStillCopied()
    {
        var plan = Decide(Broadcast("mpeg2video"));

        Assert.Equal(PlaybackRungs.EncodePicture, plan.Rung);
        Assert.False(plan.CopyVideo);
        Assert.True(plan.CopyAudio);
    }

    [Fact]
    public void Ac3Sound_ThatABrowserCannotPlay_IsConverted_WhileThePictureIsStillCopied()
    {
        var plan = Decide(Broadcast(audio: "ac3", channels: 6));

        Assert.Equal(PlaybackRungs.ConvertSound, plan.Rung);
        Assert.True(plan.CopyVideo);
        Assert.False(plan.CopyAudio);
        Assert.Equal("aac", plan.AudioCodec);
        Assert.Equal(2, plan.AudioChannels);
    }

    [Fact]
    public void APlayerThatPlaysAc3_KeepsTheSurroundSoundAsItArrives()
    {
        var plan = Decide(Broadcast(audio: "ac3", channels: 6), profile: Web with { SupportedAudioCodecs = [.. Web.SupportedAudioCodecs, "ac3"] });

        Assert.True(plan.CopyAudio);
        Assert.True(plan.CopyVideo);
    }

    [Fact]
    public void AStreamTheProbeCouldNotRead_IsEncoded_BecauseThatAlwaysPlays()
    {
        var plan = Decide(null);

        Assert.Equal(PlaybackRungs.EncodePicture, plan.Rung);
        Assert.False(plan.CopyVideo);
        Assert.False(plan.CopyAudio);
    }

    [Fact]
    public void ARemoteConnection_WithACap_GetsASmallerPicture_AndAtHomeNothingIsCapped()
    {
        var capped = new NetworkStreamingSettings { RemoteQuality = RemoteStreamingQualities.Hd720 };

        var away = Decide(Broadcast(), Away, capped);
        var home = Decide(Broadcast(), Home, capped);
        var small = Decide(Broadcast(height: 480), Away, capped);

        Assert.Equal(PlaybackRungs.EncodePicture, away.Rung);
        Assert.Equal(720, away.MaxHeight);
        Assert.Contains("capped at 720p", away.Path.Reason, StringComparison.Ordinal);
        Assert.Equal(PlaybackRungs.Repackage, home.Rung);
        Assert.Equal(PlaybackRungs.Repackage, small.Rung);
    }

    [Fact]
    public void AProfilesDataSaverChoice_CapsThePicture_OnMobileData_ThroughTheSameRuleAsVideo()
    {
        var choices = new PlaybackChoices(MobileDataQuality: PlaybackPreferenceValues.DataSaver);

        var plan = Decide(Broadcast(), Away, choices: choices);
        var home = Decide(Broadcast(), Home, choices: choices);

        Assert.Equal(PlaybackRungs.EncodePicture, plan.Rung);
        Assert.Equal(480, plan.MaxHeight);
        Assert.Equal(PlaybackRungs.Repackage, home.Rung);
    }

    [Fact]
    public void AStereoOnlyDevice_NeverCopiesSurround()
    {
        var plan = Decide(Broadcast(audio: "ac3", channels: 6), choices: new PlaybackChoices(StereoOnly: true), profile: Web with { SupportedAudioCodecs = [.. Web.SupportedAudioCodecs, "ac3"] });

        Assert.False(plan.CopyAudio);
        Assert.Equal(2, plan.AudioChannels);
    }

    // ---- Refusals ----

    private static async Task<(int Status, string Body)> RunAsync(IResult result)
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider() };
        context.Response.Body = new MemoryStream();
        await result.ExecuteAsync(context);
        context.Response.Body.Position = 0;
        return (context.Response.StatusCode, await new StreamReader(context.Response.Body).ReadToEndAsync());
    }

    [Fact]
    public async Task ABusyTuner_AnswersWithAConflict_NamingWhatUsesIt_AndOfferingToStopOnlyWhatTheCallerMay()
    {
        var alex = Guid.NewGuid();
        var sam = Guid.NewGuid();
        var source = new LiveTvSource { Id = Guid.NewGuid(), Name = "HDHomeRun", Kind = LiveTvSourceKinds.NetworkTuner, MaxStreams = 2 };
        var uses = new[]
        {
            new TunerUse(Guid.NewGuid(), TunerUseKind.Live, source.Id, "KABC", null, alex, "Alex", DateTimeOffset.UnixEpoch),
            new TunerUse(Guid.NewGuid(), TunerUseKind.Recording, source.Id, "KNBC", "News", sam, null, DateTimeOffset.UnixEpoch),
        };
        var busy = new LiveTvBusy(source.Id, source.Name, 2, LiveTvTunerLedger.BuildMessage(source, uses), uses);

        var (status, body) = await RunAsync(LiveTvEndpointResults.Refused(new LiveTvBusyException(busy), new LiveTvCaller(alex, "Alex", false, false)));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("tuners_busy", root.GetProperty("code").GetString());
        Assert.Equal("Both tuners on HDHomeRun are busy: Alex is watching KABC and News is recording on KNBC. Stop one to continue.", root.GetProperty("message").GetString());
        Assert.Equal(2, root.GetProperty("limit").GetInt32());
        var inUse = root.GetProperty("in_use").EnumerateArray().ToList();
        Assert.Equal(["live", "recording"], inUse.Select(item => item.GetProperty("kind").GetString()));
        Assert.Equal([true, false], inUse.Select(item => item.GetProperty("can_stop").GetBoolean()));
    }

    [Fact]
    public void AnAdministrator_MayStopAnyUse_AndAPersonOnlyTheirOwn()
    {
        var owner = Guid.NewGuid();
        var use = new TunerUse(Guid.NewGuid(), TunerUseKind.Live, Guid.NewGuid(), "KABC", null, owner, "Alex", DateTimeOffset.UnixEpoch);

        Assert.True(LiveTvEndpointResults.ToDto(use, new LiveTvCaller(owner, "Alex", false, false)).CanStop);
        Assert.False(LiveTvEndpointResults.ToDto(use, new LiveTvCaller(Guid.NewGuid(), "Sam", false, false)).CanStop);
        Assert.True(LiveTvEndpointResults.ToDto(use, new LiveTvCaller(Guid.NewGuid(), "Admin", true, false)).CanStop);
        Assert.False(LiveTvEndpointResults.ToDto(use, null).CanStop);
    }

    [Theory]
    [InlineData(LiveTvRefusal.NotFound, StatusCodes.Status404NotFound)]
    [InlineData(LiveTvRefusal.Forbidden, StatusCodes.Status403Forbidden)]
    [InlineData(LiveTvRefusal.BadRequest, StatusCodes.Status400BadRequest)]
    [InlineData(LiveTvRefusal.Unavailable, StatusCodes.Status503ServiceUnavailable)]
    public async Task EveryRefusal_BecomesAPlainAnswer_ThatCarriesTheSentence(LiveTvRefusal kind, int expected)
    {
        var (status, body) = await RunAsync(LiveTvEndpointResults.Refused(new LiveTvRefusedException(kind, "A plain sentence.")));

        Assert.Equal(expected, status);
        Assert.Contains("A plain sentence.", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalWithACode_CarriesItAsAConflict_SoAClientCanSwitchOnIt()
    {
        var (status, body) = await RunAsync(LiveTvEndpointResults.Refused(new LiveTvRefusedException(LiveTvRefusal.Unavailable, "Recording is not set up yet.", "recording_not_set_up")));

        Assert.Equal(StatusCodes.Status409Conflict, status);
        Assert.Contains("recording_not_set_up", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("upcoming", new[] { "scheduled", "conflict" })]
    [InlineData("now", new[] { "recording" })]
    [InlineData("recorded", new[] { "recorded", "partial" })]
    [InlineData("problems", new[] { "conflict", "partial", "failed", "missed" })]
    public void TheRecordingListStates_StandForTheStatesTheEngineKeeps(string state, string[] expected) =>
        Assert.Equal(expected, LiveTvRecordingService.StatusesFor(state));

    [Fact]
    public void AnUnknownListState_IsRefused_NotTreatedAsEverything()
    {
        Assert.Empty(LiveTvRecordingService.StatusesFor("everything-please")!);
        Assert.Null(LiveTvRecordingService.StatusesFor(null));
        Assert.Null(LiveTvRecordingService.StatusesFor("all"));
    }

    [Fact]
    public void ARecordingAndARule_ShowOnlyWhoAskedForThemByName_AndWhoMayManageThem()
    {
        var owner = Guid.NewGuid();
        var recording = new LiveTvRecording { Id = Guid.NewGuid(), ProfileId = owner, Title = "News", Status = LiveTvRecordingStatuses.Partial, StatusNote = "Ended early.", FilePath = "/secret/place/News.ts", HandedToLibraryAt = DateTimeOffset.UnixEpoch };
        var names = new Dictionary<Guid, string> { [owner] = "Alex" };

        var mine = LiveTvRecordingWire.ToDto(recording, names, new LiveTvCaller(owner, "Alex", false, false));
        var theirs = LiveTvRecordingWire.ToDto(recording, names, new LiveTvCaller(Guid.NewGuid(), "Sam", false, false));

        Assert.Equal("Alex", mine.ProfileName);
        Assert.True(mine.CanManage);
        Assert.False(theirs.CanManage);
        Assert.True(mine.InLibrary);
        Assert.Equal("partial", mine.State);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(mine), StringComparison.Ordinal);
    }

    // ---- Serving the pieces ----

    private sealed class FixedProbe : ILiveStreamProbe
    {
        public Task<MediaProbeResult?> ProbeAsync(string address, TimeSpan timeout, CancellationToken ct) => Task.FromResult<MediaProbeResult?>(Broadcast());
    }

    private sealed class WritingPackager : ILiveStreamPackager
    {
        public async Task<LiveStreamEnd> RunAsync(LiveStreamRun run, CancellationToken ct)
        {
            await File.WriteAllTextAsync(Path.Combine(run.Directory, ILiveStreamPackager.PlaylistName), "#EXTM3U\n#EXTINF:4.0,\nsegment_00001.ts\n", ct);
            await File.WriteAllBytesAsync(Path.Combine(run.Directory, "segment_00001.ts"), [1, 2, 3, 4], ct);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                // Stopped, as when the viewer leaves.
            }

            return new LiveStreamEnd(true, null);
        }
    }

    private async Task<(LiveStreamService Streams, Guid StreamId, Guid Owner, LiveTvTestKit Kit)> StartedAsync()
    {
        var kit = new LiveTvTestKit();
        var source = new LiveTvSource { Id = Guid.NewGuid(), Kind = LiveTvSourceKinds.Iptv, Name = "Provider", MaxStreams = 2, PlaylistLocationKind = LiveTvLocationKinds.Address, CreatedAt = LiveTvTestKit.Start, UpdatedAt = LiveTvTestKit.Start };
        await kit.Sources.AddAsync(source);
        await kit.Channels.ApplyRefreshAsync(source.Id, [new RefreshedChannel("a", null, null, "News", "News", kit.Protector.Encrypt("http://provider.example/live/shy/hunter2secret/1.ts"))], false, LiveTvTestKit.Start, 30);
        var channel = (await kit.Channels.ListAsync(new LiveTvChannelQuery { SourceId = source.Id, WatchableOnly = true })).Items.Single();
        var recordings = new LiveTvRecordingRepository(kit.Database);
        var streams = new LiveStreamService(
            kit.Channels, kit.Sources, kit.Guide, recordings, new LiveTvRecordingPermissions(recordings), kit.Protector, new LiveTvTunerLedger(), new FixedProbe(), new WritingPackager(),
            kit.Configuration, new MediaEngine.Domain.Services.AssetPathService(Path.Combine(_root, "library"), dataRoot: Path.Combine(_root, "data")), kit.Clock, NullLogger<LiveStreamService>.Instance);
        var owner = Guid.NewGuid();
        var stream = await streams.StartAsync(new LiveTvCaller(owner, "Alex", false, false), channel.Id, probe => LiveTvStreamPlanner.Decide(probe, Web, PlaybackChoices.Automatic, Home, Unlimited, null, null), default);
        return (streams, stream.Id, owner, kit);
    }

    private static RequestAuthority Person(Guid profileId, bool administrator = false) => new(
        PrincipalKind.Human, true, Guid.NewGuid(), profileId, SessionId: Guid.NewGuid(), AccountEnabled: true, ActiveProfileInUserHousehold: true,
        ActiveProfileIsServerAdministrator: administrator);

    private static DefaultHttpContext Request(string method = "GET")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Response.Body = new MemoryStream();
        return context;
    }

    [Fact]
    public async Task ThePlaylistAndPieces_AreServedToTheStreamsOwner_WithTheRightTypes_AndNoCaching()
    {
        var (streams, id, owner, kit) = await StartedAsync();
        using var owned = kit;

        var playlist = Request();
        var served = await LiveTvStreamEndpoints.TryServePieceAsync(playlist, Person(owner), streams, id, ILiveStreamPackager.PlaylistName, default);
        var piece = Request();
        await LiveTvStreamEndpoints.TryServePieceAsync(piece, Person(owner), streams, id, "segment_00001.ts", default);
        var head = Request("HEAD");
        await LiveTvStreamEndpoints.TryServePieceAsync(head, Person(owner), streams, id, ILiveStreamPackager.PlaylistName, default);

        Assert.True(served);
        Assert.Equal("application/vnd.apple.mpegurl", playlist.Response.ContentType);
        Assert.Contains("segment_00001.ts", Encoding.UTF8.GetString(((MemoryStream)playlist.Response.Body).ToArray()), StringComparison.Ordinal);
        Assert.Equal("video/mp2t", piece.Response.ContentType);
        Assert.Equal(4, ((MemoryStream)piece.Response.Body).Length);
        Assert.Equal(0, ((MemoryStream)head.Response.Body).Length);
        Assert.True(head.Response.ContentLength > 0);
        await streams.EndAllAsync();
    }

    [Fact]
    public async Task AnotherPerson_IsNotServedSomeoneElsesStream_ButAnAdministratorIs_AndAnUnknownIdFallsThroughToVideo()
    {
        var (streams, id, owner, kit) = await StartedAsync();
        using var owned = kit;

        var stranger = Request();
        var admin = Request();
        var unknown = Request();
        var strangerServed = await LiveTvStreamEndpoints.TryServePieceAsync(stranger, Person(Guid.NewGuid()), streams, id, ILiveStreamPackager.PlaylistName, default);
        var adminServed = await LiveTvStreamEndpoints.TryServePieceAsync(admin, Person(Guid.NewGuid(), administrator: true), streams, id, ILiveStreamPackager.PlaylistName, default);
        var unknownServed = await LiveTvStreamEndpoints.TryServePieceAsync(unknown, Person(owner), streams, Guid.NewGuid(), ILiveStreamPackager.PlaylistName, default);

        Assert.False(strangerServed);
        Assert.Equal(0, ((MemoryStream)stranger.Response.Body).Length);
        Assert.True(adminServed);
        Assert.False(unknownServed);
        await streams.EndAllAsync();
    }

    [Fact]
    public async Task APieceOutsideTheStreamsFolder_Or_OfAnotherKind_IsNotServed()
    {
        var (streams, id, owner, kit) = await StartedAsync();
        using var owned = kit;

        foreach (var path in new[] { "../../library.db", "..%2f..%2flibrary.db", "notes.txt", "segment_00099.ts" })
        {
            var context = Request();
            var handled = await LiveTvStreamEndpoints.TryServePieceAsync(context, Person(owner), streams, id, path, default);

            Assert.True(handled);
            Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
            Assert.Equal(0, ((MemoryStream)context.Response.Body).Length);
        }

        await streams.EndAllAsync();
    }

    [Fact]
    public async Task OnlyAPerson_CanOwnAStreamPiece_NeverAnApplicationWithNoProfile()
    {
        var (streams, id, _, kit) = await StartedAsync();
        using var owned = kit;
        var application = new RequestAuthority(PrincipalKind.ServiceApplication, true, ApplicationId: Guid.NewGuid(), ApplicationEnabled: true);

        var served = await LiveTvStreamEndpoints.TryServePieceAsync(Request(), application, streams, id, ILiveStreamPackager.PlaylistName, default);

        Assert.False(served);
        await streams.EndAllAsync();
    }
}
