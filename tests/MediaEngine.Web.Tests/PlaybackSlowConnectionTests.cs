using System.Net;
using System.Net.Http.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// Slow-connection pictures (issue 1489): the speed the browser measures is kept for the session and travels with every manifest request, and a
/// restart for a slow connection happens only when it can give a smaller picture.
/// </summary>
public sealed class PlaybackSlowConnectionTests
{
    [Fact]
    public async Task AFilmStartedBeforeAnySpeedIsMeasured_AsksTheEngineWithNoBandwidth()
    {
        var handler = new ManifestHandler();
        var playback = NewPlayback(handler);

        await playback.PlayVideoAsync(Film()).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(playback.MeasuredConnectionMbps);
        Assert.DoesNotContain("bandwidthMbps", Assert.Single(handler.ManifestRequests), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFilmStartedAfterASpeedIsMeasured_CarriesTheSpeedInItsManifestRequest()
    {
        var handler = new ManifestHandler();
        var playback = NewPlayback(handler);
        playback.ReportMeasuredConnection(3.5);

        await playback.PlayVideoAsync(Film()).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3.5, playback.MeasuredConnectionMbps);
        Assert.Contains("bandwidthMbps=3.5", Assert.Single(handler.ManifestRequests), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestartingAFilmAtASecondAfterASpeedIsMeasured_AsksForTheStreamAtThatSecondWithTheSpeed()
    {
        var handler = new ManifestHandler();
        var playback = NewPlayback(handler);
        await playback.PlayVideoAsync(Film()).WaitAsync(TimeSpan.FromSeconds(10));
        playback.ReportMeasuredConnection(1.25);

        var restarted = await playback.RestartVideoAtAsync(600).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(restarted);
        var request = handler.ManifestRequests[^1];
        Assert.Contains("bandwidthMbps=1.25", request, StringComparison.Ordinal);
        Assert.Contains("start=600", request, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.05)]
    [InlineData(0)]
    [InlineData(-4)]
    [InlineData(100_000.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ASpeedThatIsNotARealSpeed_IsIgnoredAndTheEarlierSpeedStays(double notASpeed)
    {
        var playback = new PlaybackSessionController(null!, null!);
        playback.ReportMeasuredConnection(8);

        playback.ReportMeasuredConnection(notASpeed);

        Assert.Equal(8, playback.MeasuredConnectionMbps);
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(100_000)]
    public void ASpeedAtTheEdgeOfTheSaneRange_IsKept(double speed)
    {
        var playback = new PlaybackSessionController(null!, null!);

        playback.ReportMeasuredConnection(speed);

        Assert.Equal(speed, playback.MeasuredConnectionMbps);
    }

    [Fact]
    public void TheAdaptivePlayersOwnEstimate_IsTheSpeedWhenItHasOne()
    {
        Assert.Equal(2.5, VideoSlowConnectionRule.SpeedMbps(2.5, 0.5, 8000, 9));
    }

    [Fact]
    public void WithNoEstimate_TheSpeedIsTheBufferGrowthTimesTheBitrate()
    {
        // The buffer gained half a second of film per second of waiting, and the film needs 8 Mbps: the connection carries about 4.
        Assert.Equal(4d, VideoSlowConnectionRule.SpeedMbps(null, 0.5, 8000, 9));
    }

    [Fact]
    public void WithNoEstimateAndNoBitrate_TheSpeedIsTheTransferRate()
    {
        Assert.Equal(1.5, VideoSlowConnectionRule.SpeedMbps(null, 0.5, null, 1.5));
    }

    [Fact]
    public void WithNothingToGoOn_NoSpeedIsGuessed()
    {
        Assert.Null(VideoSlowConnectionRule.SpeedMbps(null, null, 8000, null));
        Assert.Null(VideoSlowConnectionRule.SpeedMbps(null, 0.5, null, null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7.9)]
    public void ASpeedBelowWhatTheFilmNeeds_RestartsTheFilm(double speed)
    {
        Assert.True(VideoSlowConnectionRule.ShouldRestart(speed, 8000, null));
    }

    [Theory]
    [InlineData(12)]
    [InlineData(8)]
    public void ASpeedAtOrAboveWhatTheFilmNeeds_DoesNotRestartTheFilm(double speed)
    {
        Assert.False(VideoSlowConnectionRule.ShouldRestart(speed, 8000, null));
    }

    [Fact]
    public void AFilmWhoseBitrateIsNotKnown_DoesNotRestart()
    {
        Assert.False(VideoSlowConnectionRule.ShouldRestart(1, null, null));
    }

    [Fact]
    public void ASecondRestartWithinNinetySeconds_DoesNotHappenButOneAfterThemDoes()
    {
        Assert.False(VideoSlowConnectionRule.ShouldRestart(2, 8000, TimeSpan.FromSeconds(89)));
        Assert.True(VideoSlowConnectionRule.ShouldRestart(2, 8000, TimeSpan.FromSeconds(90)));
        // Restarted at 2 Mbps before: about the same speed gains nothing, a clearly slower one does.
        Assert.False(VideoSlowConnectionRule.ShouldRestart(1.9, 8000, TimeSpan.FromSeconds(300), 2));
        Assert.True(VideoSlowConnectionRule.ShouldRestart(1.2, 8000, TimeSpan.FromSeconds(300), 2));
    }

    private static PlaybackSessionController NewPlayback(ManifestHandler handler) =>
        new(null!, new EngineApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://engine.test") }, NullLogger<EngineApiClient>.Instance))
        {
            PreparationPollDelay = (_, _) => Task.CompletedTask,
        };

    private static ListenQueueItem Film() => new()
    {
        WorkId = Guid.NewGuid(),
        AssetId = Guid.NewGuid(),
        MediaType = "Movie",
        Title = "Film",
    };

    /// <summary>A hand-written Engine that records every manifest request and answers with a ready converted stream.</summary>
    private sealed class ManifestHandler : HttpMessageHandler
    {
        public List<string> ManifestRequests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/manifest", StringComparison.Ordinal) == true)
            {
                lock (ManifestRequests)
                {
                    ManifestRequests.Add(request.RequestUri.PathAndQuery);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new PlaybackManifestDto
                    {
                        HlsStatus = "streaming",
                        RecommendedDelivery = PlaybackDeliveryModes.Hls,
                        HlsUrl = "/stream/hls/master.m3u8",
                        SourceBitrateKbps = 8000,
                    }),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PlayerStateDto()) });
        }
    }
    [Theory]
    [InlineData("fragLoadTimeOut", true)]
    [InlineData("levelLoadTimeOut", true)]
    [InlineData("bufferStalledError", true)]
    [InlineData("fragLoadError", false)]
    [InlineData("manifestParsingError", false)]
    [InlineData(null, false)]
    public void APlayerErrorCausedByPiecesArrivingTooSlowly_IsTheConnection_NotTheFile(string? detail, bool slow)
        => Assert.Equal(slow, VideoSlowConnectionRule.IsSlowLinkError(detail));

    [Fact]
    public void AfterASlowLinkError_TheSpeedToldToTheEngineIsBelowTheFilmsBitrate()
    {
        Assert.Equal(4.8, VideoSlowConnectionRule.SpeedAfterSlowLinkError(20, 8000)!.Value, 3);
        Assert.Equal(2.5, VideoSlowConnectionRule.SpeedAfterSlowLinkError(2.5, 8000)!.Value, 3);
        Assert.Equal(4.8, VideoSlowConnectionRule.SpeedAfterSlowLinkError(null, 8000)!.Value, 3);
        Assert.Null(VideoSlowConnectionRule.SpeedAfterSlowLinkError(2, null));
    }
}
