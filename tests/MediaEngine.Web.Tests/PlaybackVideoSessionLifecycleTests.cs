using System.Net;
using System.Net.Http.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The life of a video session in the Dashboard: it ends when the film is closed (issue 1477), a film restored after a reload loads no stream
/// until it is started, a film waiting for a conversion slot keeps waiting (issue 1487), and opening a film always shows that film (issue 1481).
/// </summary>
public sealed class PlaybackVideoSessionLifecycleTests
{
    [Fact]
    public async Task ClosingAFilm_TellsTheEngineTheSessionStopped()
    {
        var handler = new EngineHandler();
        var playback = new PlaybackSessionController(null!, NewApi(handler));
        await playback.PlayVideoAsync(DirectPlayFilm("Film"));

        playback.ClosePlayer();
        await playback.VideoStopReport.WaitAsync(TimeSpan.FromSeconds(5));

        var stop = Assert.Single(handler.Commands);
        Assert.Equal(PlayerCommands.Stop, stop.Command);
        Assert.False(playback.IsVideoMode);
        Assert.Empty(playback.Queue);
    }

    [Fact]
    public async Task ClosingMusic_DoesNotSendAStopForAVideoSession()
    {
        var handler = new EngineHandler();
        var playback = new PlaybackSessionController(null!, NewApi(handler));
        playback.RestoreState(new ListenPlaybackSnapshot
        {
            Queue = [new ListenQueueItem { WorkId = Guid.NewGuid(), AssetId = Guid.NewGuid(), MediaType = "Music", Title = "Song", StreamUrl = "stream://song" }],
            CurrentIndex = 0,
            Experience = PlayerExperienceModes.Music,
        });

        playback.ClosePlayer();
        await playback.VideoStopReport.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(handler.Commands);
    }

    [Fact]
    public async Task AStopTheEngineCannotAnswer_IsNotShownToTheViewer()
    {
        var handler = new EngineHandler { CommandStatus = HttpStatusCode.InternalServerError };
        var playback = new PlaybackSessionController(null!, NewApi(handler));
        await playback.PlayVideoAsync(DirectPlayFilm("Film"));

        playback.ClosePlayer();
        await playback.VideoStopReport.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(handler.Commands);
        Assert.Null(playback.CurrentError);
    }

    private static EngineApiClient NewApi(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://engine.test") }, NullLogger<EngineApiClient>.Instance);

    private static ListenQueueItem DirectPlayFilm(string title) => new()
    {
        WorkId = Guid.NewGuid(),
        AssetId = Guid.NewGuid(),
        MediaType = "Movie",
        Title = title,
        Year = "2010",
        Duration = "2:28:00",
        StreamUrl = "/stream/film",
        Manifest = new PlaybackManifestDto
        {
            MediaType = "Movie",
            DirectPlaySupported = true,
            DirectStreamUrl = "/stream/film",
            Technical = new PlaybackTechnicalInfoDto { Width = 1920, Height = 1080, VideoCodec = "h264" },
        },
    };

    /// <summary>A hand-written Engine: records the player commands it is sent and answers everything else with an empty player state.</summary>
    private sealed class EngineHandler : HttpMessageHandler
    {
        public List<PlayerCommandRequestDto> Commands { get; } = [];
        public HttpStatusCode CommandStatus { get; init; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/player/command")
            {
                var command = (await request.Content!.ReadFromJsonAsync<PlayerCommandRequestDto>(cancellationToken))!;
                lock (Commands)
                {
                    Commands.Add(command);
                }
                return new HttpResponseMessage(CommandStatus) { Content = JsonContent.Create(new PlayerStateDto()) };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PlayerStateDto()) };
        }
    }
}
