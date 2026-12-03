using MediaEngine.Contracts.Music;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The radio the person is listening to (spec music-similar-songs-and-radio D4): it queues the first songs under a "Radio: from ..." label,
/// keeps the next ten ready, lets go the moment something else is played, and saves what it played as a playlist. The Engine's answers are
/// hand-written; the player's queue is the real one.
/// </summary>
public sealed class MusicRadioSessionTests : IAsyncLifetime
{
    private static readonly Guid RadioId = Guid.NewGuid();
    private readonly List<(string Kind, Guid? Id)> _started = [];
    private readonly List<int?> _nextAsks = [];
    private readonly List<Guid> _ended = [];
    private readonly List<(string Name, IReadOnlyList<Guid> Songs)> _playlists = [];
    private UIOrchestratorService? _orchestrator;
    private PlaybackSessionController _playback = null!;
    private MusicRadioSession _radio = null!;
    private int _numbered;
    private bool _engineFindsSongs = true;

    public Task InitializeAsync()
    {
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.StartMusicRadioAsync), args =>
            {
                var request = (StartRadioRequest)args![0]!;
                _started.Add((request.Kind, request.Id));
                return Task.FromResult<RadioBatchResponse?>(_engineFindsSongs ? Batch("Dune Theme", 4) : null);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetNextMusicRadioSongsAsync), args =>
            {
                _nextAsks.Add((int?)args![1]);
                return Task.FromResult<RadioBatchResponse?>(Batch("Dune Theme", (int?)args[1] ?? 10));
            });
            stub.SetHandler(nameof(IEngineApiClient.EndMusicRadioAsync), args =>
            {
                _ended.Add((Guid)args![0]!);
                return Task.FromResult(true);
            });
            stub.SetHandler(nameof(IEngineApiClient.CreateCollectionWithItemsAsync), args =>
            {
                _playlists.Add(((string)args![0]!, (IReadOnlyList<Guid>)args[8]!));
                return Task.FromResult<Guid?>(Guid.NewGuid());
            });
        });
        _orchestrator = new UIOrchestratorService(api, null!, null!, new ConfigurationManager(), NullLogger<UIOrchestratorService>.Instance);
        _playback = new PlaybackSessionController(_orchestrator, api);
        _radio = new MusicRadioSession(api, _playback, NullLogger<MusicRadioSession>.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _radio.Dispose();
        if (_orchestrator is not null)
        {
            await _orchestrator.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartingARadio_QueuesTheSeedAndTheNextSongs_UnderARadioLabel()
    {
        var started = await _radio.StartAsync(MusicRadioSeeds.Song, RadioId, null);

        Assert.True(started);
        Assert.True(_radio.IsActive);
        Assert.Equal([(MusicRadioSeeds.Song, (Guid?)RadioId)], _started);
        Assert.Equal(4, _playback.Queue.Count);
        Assert.Equal("Song 1", _playback.Queue[0].Title);
        Assert.Equal("Radio: from Dune Theme", _playback.SourceLabel);
        Assert.Equal(_radio.SourceLabel, _playback.SourceLabel);
    }

    [Fact]
    public async Task StartingARadio_WhereTheEngineFindsNoSongs_StartsNothingAndLeavesThePlayerAlone()
    {
        _engineFindsSongs = false;

        var started = await _radio.StartAsync(MusicRadioSeeds.Artist, null, "Nobody");

        Assert.False(started);
        Assert.False(_radio.IsActive);
        Assert.Empty(_playback.Queue);
    }

    [Fact]
    public async Task APlayingRadio_AsksForEnoughSongsToKeepTenReady_AndQueuesThem()
    {
        await _radio.StartAsync(MusicRadioSeeds.Song, RadioId, null);
        var before = _playback.Queue.Count;

        // Any change to the queue is a moment to look at how many songs are left.
        await _playback.AddQueueItemAsync(Item("Extra"));
        await EventuallyAsync(() => _nextAsks.Count > 0);

        var upcoming = _nextAsks[0];
        Assert.True(upcoming is > 0 and <= MusicRadioSession.ReadyAhead);
        await EventuallyAsync(() => _playback.Queue.Count > before + 1);
        Assert.Contains(_radio.Songs, id => _playback.Queue.Any(item => item.WorkId == id));
    }

    [Fact]
    public async Task PlayingSomethingElse_EndsTheRadio_AndTellsTheEngine()
    {
        await _radio.StartAsync(MusicRadioSeeds.Song, RadioId, null);
        var session = _radio.SourceLabel;
        Assert.NotNull(session);

        await _playback.ReplaceQueueItemsAsync([Item("An album track")], 0, "Dune Original Soundtrack", shuffle: false);
        await EventuallyAsync(() => !_radio.IsActive);

        Assert.Single(_ended);
        Assert.Null(_radio.SourceLabel);
        Assert.Empty(_nextAsks);
    }

    [Fact]
    public async Task StoppingTheRadio_EndsItOnTheEngine_AndKeepsWhatIsPlaying()
    {
        await _radio.StartAsync(MusicRadioSeeds.Song, RadioId, null);

        await _radio.EndAsync();

        Assert.False(_radio.IsActive);
        Assert.Single(_ended);
        Assert.Equal(4, _playback.Queue.Count);
    }

    [Fact]
    public async Task SavingTheRadioAsAPlaylist_KeepsEverySongItHasQueued_UnderTheRadioName()
    {
        await _radio.StartAsync(MusicRadioSeeds.Song, RadioId, null);

        var saved = await _radio.SaveAsPlaylistAsync(Guid.NewGuid());

        Assert.True(saved is { Created: true });
        var playlist = Assert.Single(_playlists);
        Assert.Equal("Radio: Dune Theme", playlist.Name);
        Assert.Equal(_radio.Songs, playlist.Songs);
        Assert.Equal(4, playlist.Songs.Count);
    }

    [Fact]
    public async Task SavingWithoutARadio_SavesNothing()
    {
        Assert.Null(await _radio.SaveAsPlaylistAsync(Guid.NewGuid()));
        Assert.Empty(_playlists);
    }

    [Fact]
    public void ASong_BecomesAMusicQueueItemThatStreamsItsOwnFile()
    {
        var asset = Guid.NewGuid();
        var item = MusicRadioSession.ToQueueItem(new MusicSongDto
        {
            WorkId = Guid.NewGuid(),
            AssetId = asset,
            AlbumId = Guid.NewGuid(),
            Title = "Song",
            Artist = "A feat. B",
            Album = "Album",
            CoverUrl = "/cover.jpg",
        });

        Assert.Equal("Music", item.MediaType);
        Assert.Equal("A feat. B", item.Subtitle);
        Assert.Equal($"/media/assets/{asset:D}/stream", item.StreamUrl);
    }

    private RadioBatchResponse Batch(string seed, int count) => new()
    {
        SessionId = RadioId,
        SeedKind = MusicRadioSeeds.Song,
        SeedLabel = seed,
        Variety = RadioVarieties.Mixed,
        Items = [.. Enumerable.Range(0, count).Select(_ => Song($"Song {++_numbered}"))],
    };

    private static MusicSongDto Song(string title) => new()
    {
        WorkId = Guid.NewGuid(),
        AssetId = Guid.NewGuid(),
        Title = title,
        Artist = "Artist",
    };

    private static ListenQueueItem Item(string title) => MusicRadioSession.ToQueueItem(Song(title));

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "The condition was not met in time.");
            await Task.Delay(20);
        }
    }
}
