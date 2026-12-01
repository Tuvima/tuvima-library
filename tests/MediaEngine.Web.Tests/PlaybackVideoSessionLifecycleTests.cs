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

    [Fact]
    public async Task AFilmRestoredAfterAReload_LoadsNoStreamAndAsksForNoManifest()
    {
        var handler = new EngineHandler();
        var playback = new PlaybackSessionController(null!, NewApi(handler));
        var film = DirectPlayFilm("Film");

        playback.RestoreInitialState(new ListenPlaybackSnapshot
        {
            Queue = [film],
            CurrentIndex = 0,
            Experience = PlayerExperienceModes.Video,
            IsVideoExpanded = true,
            IsPlaying = true,
            CurrentTimeSeconds = 120,
        });

        Assert.True(playback.IsVideoMode);
        Assert.True(playback.RestoredVideoNeedsStart);
        Assert.Null(playback.CurrentBrowserStreamUrl);
        Assert.Null(playback.CurrentManifest);
        Assert.False(playback.IsPlaying);
        Assert.False(playback.IsVideoExpanded);
        Assert.Equal(film.WorkId, playback.CurrentItem!.WorkId);
        Assert.Equal(120, playback.CurrentTimeSeconds);
        Assert.Empty(handler.ManifestRequests);
    }

    [Fact]
    public void MusicRestoredAfterAReload_KeepsItsStream()
    {
        var playback = new PlaybackSessionController(null!, null!);

        playback.RestoreInitialState(new ListenPlaybackSnapshot
        {
            Queue = [new ListenQueueItem { WorkId = Guid.NewGuid(), AssetId = Guid.NewGuid(), MediaType = "Music", Title = "Song", StreamUrl = "stream://song" }],
            CurrentIndex = 0,
            Experience = PlayerExperienceModes.Music,
        });

        Assert.False(playback.RestoredVideoNeedsStart);
        Assert.Equal("stream://song", playback.CurrentBrowserStreamUrl);
    }

    [Fact]
    public async Task ClosingAFilmThatWasRestoredAndNeverStarted_SendsNoStop()
    {
        var handler = new EngineHandler();
        var playback = new PlaybackSessionController(null!, NewApi(handler));
        playback.RestoreInitialState(new ListenPlaybackSnapshot
        {
            Queue = [DirectPlayFilm("Film")],
            CurrentIndex = 0,
            Experience = PlayerExperienceModes.Video,
        });

        playback.ClosePlayer();
        await playback.VideoStopReport.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(handler.Commands);
        Assert.False(playback.RestoredVideoNeedsStart);
    }

    [Fact]
    public async Task StartingARestoredFilm_LoadsItsStreamAndClearsTheWaitingStart()
    {
        var handler = new EngineHandler();
        var playback = new PlaybackSessionController(null!, NewApi(handler));
        var film = DirectPlayFilm("Film");
        playback.RestoreInitialState(new ListenPlaybackSnapshot { Queue = [film], CurrentIndex = 0, Experience = PlayerExperienceModes.Video });

        await playback.PlayVideoAsync(film);

        Assert.False(playback.RestoredVideoNeedsStart);
        Assert.False(string.IsNullOrWhiteSpace(playback.CurrentBrowserStreamUrl));
        Assert.True(playback.IsVideoExpanded);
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
        public List<string> ManifestRequests { get; } = [];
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
            if (request.RequestUri?.AbsolutePath.EndsWith("/manifest", StringComparison.Ordinal) == true)
            {
                lock (ManifestRequests)
                {
                    ManifestRequests.Add(request.RequestUri.PathAndQuery);
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PlayerStateDto()) };
        }
    }
}
