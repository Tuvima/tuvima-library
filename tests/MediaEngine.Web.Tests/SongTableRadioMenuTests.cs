using Bunit;
using MediaEngine.Contracts.Music;
using MediaEngine.Web.Components.Listen;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>The "Start radio" and "Similar songs" rows of a song's menu (spec music-similar-songs-and-radio D5, section 4).</summary>
public sealed class SongTableRadioMenuTests : AsyncBunitContext
{
    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());
    private readonly List<(string Kind, Guid? Id)> _started = [];
    private bool _engineFindsSongs = true;

    public SongTableRadioMenuTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(_device);
    }

    [Fact]
    public async Task ASongsMenu_OffersStartRadioAndSimilarSongs_AfterAddToQueue()
    {
        var row = UseRadio();
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));

        var items = OpenMenu(RenderTable(row), row);

        Assert.Equal(["Play next", "Add to queue", "Start radio", "Similar songs", "Go to album", "Go to artist"], items);
    }

    [Fact]
    public async Task ChoosingStartRadio_StartsARadioFromThatSong()
    {
        var row = UseRadio();
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = RenderTable(row);
        OpenMenu(cut, row);

        await cut.FindAll("[role='menuitem']").Single(item => item.TextContent.Trim() == "Start radio").ClickAsync();

        Assert.Equal([(MusicRadioSeeds.Song, row.WorkId)], _started);
    }

    [Fact]
    public async Task WhenThereAreNoSongsToStartFrom_TheTableSaysSoAboveTheSongs()
    {
        var row = UseRadio();
        _engineFindsSongs = false;
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = RenderTable(row);
        OpenMenu(cut, row);

        await cut.FindAll("[role='menuitem']").Single(item => item.TextContent.Trim() == "Start radio").ClickAsync();

        cut.WaitForAssertion(() => Assert.Equal("There are no songs to start a radio from there.", cut.Find("[data-song-table-notice]").TextContent.Trim()));
    }

    [Fact]
    public async Task AMissingSong_HasNoRadioRows()
    {
        var row = UseRadio(owned: false);
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));

        var cut = RenderTable(row);

        Assert.Empty(cut.FindAll("[data-song-row-id] button[aria-haspopup='menu']"));
    }

    private SongRow UseRadio(bool owned = true)
    {
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.StartMusicRadioAsync), args =>
            {
                var request = (StartRadioRequest)args![0]!;
                _started.Add((request.Kind, request.Id));
                return Task.FromResult<RadioBatchResponse?>(_engineFindsSongs
                    ? new RadioBatchResponse { SessionId = Guid.NewGuid(), SeedKind = request.Kind, SeedLabel = "Song", Items = [new MusicSongDto { WorkId = Guid.NewGuid(), AssetId = Guid.NewGuid(), Title = "Song" }] }
                    : null);
            });
        });
        Services.AddSingleton(api);
        var orchestrator = new UIOrchestratorService(api, null!, null!, new ConfigurationManager(), NullLogger<UIOrchestratorService>.Instance);
        var playback = new PlaybackSessionController(orchestrator, api);
        Services.AddSingleton(playback);
        Services.AddSingleton(new MusicRadioSession(api, playback, NullLogger<MusicRadioSession>.Instance));
        return new SongRow
        {
            Id = Guid.NewGuid().ToString("D"),
            Source = SongRowSource.Work,
            Title = "Song",
            Artist = "The Artist",
            Album = "The Album",
            IsOwned = owned,
            DateAdded = new DateTimeOffset(2026, 3, 4, 0, 0, 0, TimeSpan.Zero),
            DurationSeconds = 185,
            WorkId = Guid.NewGuid(),
            CollectionId = Guid.NewGuid(),
            ArtistPersonId = Guid.NewGuid(),
        };
    }

    private IRenderedComponent<SongTable> RenderTable(SongRow row) =>
        Render<SongTable>(parameters => parameters
            .Add(table => table.Place, SongTablePlace.Songs)
            .Add(table => table.Rows, [row])
            .Add(table => table.OnPlayNext, Microsoft.AspNetCore.Components.EventCallback.Factory.Create<SongRow>(this, _ => { }))
            .Add(table => table.OnQueue, Microsoft.AspNetCore.Components.EventCallback.Factory.Create<SongRow>(this, _ => { })));

    private static IReadOnlyList<string> OpenMenu(IRenderedComponent<SongTable> cut, SongRow row)
    {
        cut.Find($"[data-song-row-id='{row.Id}'] .song-table__cell--actions button[aria-haspopup='menu']").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[role='menuitem']")));
        return [.. cut.FindAll("[role='menuitem']").Select(item => item.TextContent.Trim())];
    }
}
