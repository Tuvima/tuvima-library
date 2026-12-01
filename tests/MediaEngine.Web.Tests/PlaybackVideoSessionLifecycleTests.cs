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
        // The stop names the film this player showed, so the Engine can ignore it once another device or film holds the player.
        Assert.NotNull(stop.QueueItemId);
        Assert.NotNull(stop.AssetId);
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

    [Fact]
    public async Task AFilmWaitingForAConversionSlot_KeepsPollingPastTheOldTwoMinuteLimit()
    {
        var handler = new EngineHandler { Manifest = count => count <= 200 ? Preparing() : Streaming() };
        var playback = NewPlayback(handler, out var delays);

        await playback.PlayVideoAsync(FilmToConvert("Film", startSeconds: null)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("http://engine.test/stream/hls/master.m3u8", playback.CurrentItem!.StreamUrl);
        Assert.Null(playback.CurrentWaiting);
        Assert.Null(playback.CurrentError);
        // One request to start, then a poll per pause: a second apart for the first minute, two seconds apart after it.
        Assert.Equal(201, handler.ManifestRequests.Count);
        Assert.Equal(200, delays.Count);
        Assert.All(delays.Take(60), delay => Assert.Equal(TimeSpan.FromSeconds(1), delay));
        Assert.All(delays.Skip(60), delay => Assert.Equal(TimeSpan.FromSeconds(2), delay));
    }

    [Fact]
    public async Task EveryPollAsksForTheSameStartAsTheFirstRequest()
    {
        var handler = new EngineHandler { Manifest = count => count <= 4 ? Preparing() : Streaming() };
        var playback = NewPlayback(handler, out _);

        await playback.PlayVideoAsync(FilmToConvert("Film", startSeconds: 1234)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(5, handler.ManifestRequests.Count);
        Assert.All(handler.ManifestRequests, request =>
        {
            Assert.Contains("start=1234", request, StringComparison.Ordinal);
            Assert.DoesNotContain("burnSubtitle", request, StringComparison.Ordinal);
            Assert.DoesNotContain("delivery=hls", request, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ThreeUnusableAnswersInARow_ShowTheFailedStateInsteadOfWaiting()
    {
        var handler = new EngineHandler { Manifest = count => count == 1 ? Preparing() : null };
        var playback = NewPlayback(handler, out _);

        await playback.PlayVideoAsync(FilmToConvert("Film", startSeconds: null)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(4, handler.ManifestRequests.Count);
        Assert.Equal(PlaybackWaitingKind.Failed, playback.CurrentWaiting!.Kind);
        Assert.False(string.IsNullOrWhiteSpace(playback.CurrentError));
        Assert.False(playback.IsPlaying);
    }

    [Fact]
    public async Task AFailedAnswerThreeTimesInARow_ShowsTheFailedState()
    {
        var handler = new EngineHandler { Manifest = count => count == 1 ? Preparing() : new PlaybackManifestDto { HlsStatus = "failed", RecommendedDelivery = PlaybackDeliveryModes.Hls } };
        var playback = NewPlayback(handler, out _);

        await playback.PlayVideoAsync(FilmToConvert("Film", startSeconds: null)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(4, handler.ManifestRequests.Count);
        Assert.Equal(PlaybackWaitingKind.Failed, playback.CurrentWaiting!.Kind);
    }

    [Fact]
    public async Task UnusableAnswersThatAreNotInARow_DoNotFailAFilmStillBeingPrepared()
    {
        // Preparing, then two missing answers, a good one, two more missing answers, then the stream.
        var handler = new EngineHandler
        {
            Manifest = count => count switch
            {
                1 or 4 => Preparing(),
                2 or 3 or 5 or 6 => null,
                _ => Streaming(),
            },
        };
        var playback = NewPlayback(handler, out _);

        await playback.PlayVideoAsync(FilmToConvert("Film", startSeconds: null)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("http://engine.test/stream/hls/master.m3u8", playback.CurrentItem!.StreamUrl);
        Assert.Null(playback.CurrentWaiting);
    }

    [Fact]
    public async Task ClosingThePlayerWhileAFilmWaits_StopsThePolling()
    {
        var handler = new EngineHandler { Manifest = _ => Preparing() };
        var playback = NewPlayback(handler, out var delays);
        playback.PreparationPollDelay = (delay, _) =>
        {
            lock (delays)
            {
                delays.Add(delay);
                if (delays.Count == 5)
                {
                    playback.ClosePlayer();
                }
            }
            return Task.CompletedTask;
        };

        await playback.PlayVideoAsync(FilmToConvert("Film", startSeconds: null)).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(5, delays.Count);
        Assert.Equal(5, handler.ManifestRequests.Count);
        Assert.Empty(playback.Queue);
    }

    [Fact]
    public async Task OpeningAFilmAfterOneFailed_ShowsTheNewFilmWithNoLeftoverFailure()
    {
        var handler = new EngineHandler { Manifest = _ => null };
        var playback = NewPlayback(handler, out _);
        await playback.PlayVideoAsync(FilmToConvert("First film", startSeconds: null));
        Assert.Equal(PlaybackWaitingKind.Failed, playback.CurrentWaiting!.Kind);
        Assert.False(string.IsNullOrWhiteSpace(playback.CurrentError));

        var second = DirectPlayFilm("Second film") with { ContentRating = "PG-13" };
        await playback.PlayVideoAsync(second);

        Assert.Equal("Second film", playback.CurrentItem!.Title);
        Assert.Equal(second.WorkId, playback.CurrentItem.WorkId);
        Assert.Equal("PG-13", playback.CurrentItem.ContentRating);
        Assert.Null(playback.CurrentWaiting);
        Assert.Null(playback.CurrentError);
        Assert.True(playback.IsPlaying);
        Assert.Single(playback.Queue);
    }

    [Fact]
    public async Task OpeningAFilmAfterClosingAFailedOne_StartsFromAnEmptyPlayer()
    {
        var handler = new EngineHandler { Manifest = _ => null };
        var playback = NewPlayback(handler, out _);
        await playback.PlayVideoAsync(FilmToConvert("First film", startSeconds: null));

        playback.ClosePlayer();

        Assert.Null(playback.CurrentItem);
        Assert.Null(playback.CurrentWaiting);
        Assert.Null(playback.CurrentError);
        Assert.False(playback.IsVideoMode);
    }

    [Fact]
    public async Task OpeningAnotherFilmWhileOneWaits_EndsTheWaitForTheFirstFilm()
    {
        var handler = new EngineHandler { Manifest = _ => Preparing() };
        var playback = NewPlayback(handler, out var delays);
        var second = DirectPlayFilm("Second film");
        playback.PreparationPollDelay = (delay, _) =>
        {
            lock (delays)
            {
                delays.Add(delay);
                if (delays.Count == 3)
                {
                    playback.PlayVideoAsync(second).GetAwaiter().GetResult();
                }
            }
            return Task.CompletedTask;
        };

        await playback.PlayVideoAsync(FilmToConvert("First film", startSeconds: null)).WaitAsync(TimeSpan.FromSeconds(10));

        // The first film asked once to start and twice more while waiting; once the second film was opened it asked no more.
        Assert.Equal(3, handler.ManifestRequests.Count);
        Assert.Equal(second.WorkId, playback.CurrentItem!.WorkId);
        Assert.Null(playback.CurrentWaiting);
        Assert.Null(playback.CurrentError);
    }

    [Fact]
    public void TheTabTitle_IsTheNameOfTheFilmOpenInThePlayer_AndStillGenericForAVaultFilm()
    {
        var film = DirectPlayFilm("Arrival");
        var vault = film with { Manifest = film.Manifest! with { IsVault = true } };

        Assert.Equal("Arrival", VaultPrivacy.PageTitle(film, film.WorkId, null));
        Assert.Equal("Arrival", VaultPrivacy.PageTitle(film, film.WorkId, "Another name"));
        Assert.Equal("Video", VaultPrivacy.PageTitle(vault, vault.WorkId, "Arrival"));
        Assert.Equal("Player", VaultPrivacy.PageTitle(null, film.WorkId, null));
    }

    [Fact]
    public async Task AHeartbeatRefusedBecauseAnotherTabChangedTheProgress_LeavesNoErrorBehind()
    {
        var handler = new EngineHandler { HeartbeatConflict = true };
        var api = NewApi(handler);

        var state = await api.PostPlayerHeartbeatAsync(new PlayerHeartbeatDto { AssetId = Guid.NewGuid(), PositionSeconds = 30 });

        Assert.Null(state);
        Assert.Null(api.LastError);
    }

    [Fact]
    public async Task AHeartbeatTheEngineFailsForAnyOtherReason_StillRecordsTheError()
    {
        var handler = new EngineHandler { HeartbeatFailure = true };
        var api = NewApi(handler);

        var state = await api.PostPlayerHeartbeatAsync(new PlayerHeartbeatDto { AssetId = Guid.NewGuid(), PositionSeconds = 30 });

        Assert.Null(state);
        Assert.False(string.IsNullOrWhiteSpace(api.LastError));
    }

    private static PlaybackSessionController NewPlayback(EngineHandler handler, out List<TimeSpan> delays)
    {
        var recorded = new List<TimeSpan>();
        delays = recorded;
        return new PlaybackSessionController(null!, NewApi(handler))
        {
            PreparationPollDelay = (delay, _) =>
            {
                lock (recorded)
                {
                    recorded.Add(delay);
                }
                return Task.CompletedTask;
            },
        };
    }

    private static PlaybackManifestDto Preparing() => new() { HlsStatus = "preparing", RecommendedDelivery = PlaybackDeliveryModes.Hls };

    private static PlaybackManifestDto Streaming() => new()
    {
        HlsStatus = "streaming",
        RecommendedDelivery = PlaybackDeliveryModes.Hls,
        HlsUrl = "/stream/hls/master.m3u8",
    };

    /// <summary>A film with no manifest yet, so starting it asks the Engine for one.</summary>
    private static ListenQueueItem FilmToConvert(string title, double? startSeconds) => new()
    {
        WorkId = Guid.NewGuid(),
        AssetId = Guid.NewGuid(),
        MediaType = "Movie",
        Title = title,
        InitialPositionSeconds = startSeconds,
    };

    private static EngineApiClient NewApi(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://engine.test") }, NullLogger<EngineApiClient>.Instance);

    private static ListenQueueItem DirectPlayFilm(string title) => new()
    {
        PersistedQueueItemId = Guid.NewGuid(),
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

        /// <summary>The manifest answer to the Nth manifest request (counted from 1); null answers with a server error.</summary>
        public Func<int, PlaybackManifestDto?>? Manifest { get; init; }

        /// <summary>Answers a heartbeat the way the Engine does when another tab changed the same progress.</summary>
        public bool HeartbeatConflict { get; init; }

        /// <summary>Answers a heartbeat with a server error that has nothing to do with another tab.</summary>
        public bool HeartbeatFailure { get; init; }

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
            if (request.RequestUri?.AbsolutePath == "/api/v1/player/heartbeat" && (HeartbeatConflict || HeartbeatFailure))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent(HeartbeatConflict
                        ? "{\"title\":\"An error occurred\",\"detail\":\"Progress changed on another session. Refresh before changing its status.\"}"
                        : "{\"title\":\"An error occurred\",\"detail\":\"The data store is busy.\"}",
                        System.Text.Encoding.UTF8, "application/problem+json"),
                };
            }
            if (request.RequestUri?.AbsolutePath.EndsWith("/manifest", StringComparison.Ordinal) == true)
            {
                int count;
                lock (ManifestRequests)
                {
                    ManifestRequests.Add(request.RequestUri.PathAndQuery);
                    count = ManifestRequests.Count;
                }
                if (Manifest is not null)
                {
                    return Manifest(count) is { } manifest
                        ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(manifest) }
                        : new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PlayerStateDto()) };
        }
    }
}
