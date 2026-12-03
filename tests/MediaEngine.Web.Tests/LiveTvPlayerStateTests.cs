using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.LiveTv;
using MediaEngine.Web.Tests.Support;

namespace MediaEngine.Web.Tests;

/// <summary>Watching one channel live: the stage the player is in, the address it loads, and that leaving frees the tuner.</summary>
public sealed class LiveTvPlayerStateTests
{
    private static readonly Guid Channel = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Stream = Guid.Parse("00000000-0000-0000-0000-0000000000d1");

    private static LiveTvStreamDto Live() => new()
    {
        Id = Stream,
        ChannelId = Channel,
        State = LiveTvStreamStates.Live,
        IsLive = true,
        HlsUrl = "/stream/hls/grant/stream/playlist.m3u8",
        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
    };

    [Fact]
    public async Task StartAsync_PlaysTheChannelFromTheDashboardsOwnAddress_WhenATunerIsFree()
    {
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.StartLiveTvStreamAsync),
            _ => Task.FromResult(LiveTvOutcome<LiveTvStreamDto>.Ok(Live()))));
        await using var state = new LiveTvPlayerState(api, TimeProvider.System);

        await state.StartAsync(Channel);

        Assert.Equal(LiveTvPlayerStage.Playing, state.Stage);
        Assert.Equal("/engine-hls/grant/stream/playlist.m3u8", state.PlayerUrl);
    }

    [Fact]
    public async Task StartAsync_KeepsTheEnginesSentenceAndWhatIsUsingTheTuners_WhenAllAreBusy()
    {
        var busy = new LiveTvBusyResponse { Message = "Both tuners are in use.", InUse = [new LiveTvTunerUseDto { Kind = "recording", Title = "The News" }] };
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.StartLiveTvStreamAsync),
            _ => Task.FromResult(LiveTvOutcome<LiveTvStreamDto>.TunersBusy(busy))));
        await using var state = new LiveTvPlayerState(api, TimeProvider.System);

        await state.StartAsync(Channel);

        Assert.Equal(LiveTvPlayerStage.Busy, state.Stage);
        Assert.Equal("Both tuners are in use.", state.Message);
        Assert.Same(busy, state.Busy);
        Assert.Null(state.PlayerUrl);
    }

    [Fact]
    public async Task StartAsync_IsFailed_WithTheEnginesSentence_WhenTheStartIsRefused()
    {
        var api = EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.StartLiveTvStreamAsync),
            _ => Task.FromResult(LiveTvOutcome<LiveTvStreamDto>.Refused(403, "forbidden", "You do not have access to this channel."))));
        await using var state = new LiveTvPlayerState(api, TimeProvider.System);

        await state.StartAsync(Channel);

        Assert.Equal(LiveTvPlayerStage.Failed, state.Stage);
        Assert.Equal("You do not have access to this channel.", state.Message);
    }

    [Fact]
    public async Task StopAsync_EndsTheStreamSoTheTunerIsFree_AndOnlyOnce()
    {
        var stops = new List<Guid>();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.StartLiveTvStreamAsync), _ => Task.FromResult(LiveTvOutcome<LiveTvStreamDto>.Ok(Live())));
            stub.SetHandler(nameof(IEngineApiClient.StopLiveTvStreamAsync), args =>
            {
                stops.Add((Guid)args![0]!);
                return Task.FromResult(LiveTvOutcome<bool>.Ok(true));
            });
        });
        var state = new LiveTvPlayerState(api, TimeProvider.System);
        await state.StartAsync(Channel);

        await state.StopAsync();
        await state.DisposeAsync();

        Assert.Equal([Stream], stops);
    }
}
