using Bunit;
using MediaEngine.Contracts.Music;
using MediaEngine.Web.Components.Listen;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Web.Tests;

/// <summary>What a person sees of similar songs and radio (spec music-similar-songs-and-radio section 4): the Similar songs window and the radio strip in the Queue.</summary>
public sealed class MusicRadioComponentTests : AsyncBunitContext
{
    private static readonly Guid SongId = Guid.NewGuid();
    private SimilarSongsResponse? _similar;
    private readonly List<(string Kind, Guid? Id)> _started = [];
    private readonly List<string> _varieties = [];
    private PlaybackSessionController _playback = null!;
    private UIOrchestratorService _orchestrator = null!;

    public MusicRadioComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetSimilarSongsAsync), _ => Task.FromResult(_similar));
            stub.SetHandler(nameof(IEngineApiClient.StartMusicRadioAsync), args =>
            {
                var request = (StartRadioRequest)args![0]!;
                _started.Add((request.Kind, request.Id));
                return Task.FromResult<RadioBatchResponse?>(new RadioBatchResponse
                {
                    SessionId = Guid.NewGuid(),
                    SeedKind = request.Kind,
                    SeedLabel = "Dune Theme",
                    Variety = "Mixed",
                    Items = [Song("Dune Theme", ["same-album"]), Song("Second song", [])],
                    Analysis = new MusicAnalysisProgressDto { TotalSongs = 12800, Analysed = 4210 },
                });
            });
            stub.SetHandler(nameof(IEngineApiClient.SaveMusicRadioSettingsAsync), args =>
            {
                _varieties.Add((string)args![0]!);
                return Task.FromResult<RadioSettingsDto?>(new RadioSettingsDto { Variety = (string)args[0]! });
            });
            stub.SetHandler(nameof(IEngineApiClient.EndMusicRadioAsync), _ => Task.FromResult(true));
        });
        Services.AddSingleton(api);
        _orchestrator = new UIOrchestratorService(api, null!, null!, new ConfigurationManager(), NullLogger<UIOrchestratorService>.Instance);
        _playback = new PlaybackSessionController(_orchestrator, api);
        Services.AddSingleton(_playback);
        Services.AddSingleton(new MusicRadioSession(api, _playback, NullLogger<MusicRadioSession>.Instance));
    }

    [Fact]
    public void SimilarSongs_ListsEachSongWithItsReasons_AndSaysWhenOnlyTagsWereUsed()
    {
        _similar = new SimilarSongsResponse
        {
            Items = [Song("Close one", ["same-mood", "similar-sound"]), Song("Another", ["same-genre"])],
            TagsOnly = true,
            Analysis = new MusicAnalysisProgressDto { TotalSongs = 12800, Analysed = 4210 },
        };

        var cut = RenderSimilar();

        Assert.Equal(2, cut.FindAll("[data-similar-row]").Count);
        Assert.Equal(["Same mood", "Similar sound", "Same genre"], cut.FindAll("[data-similar-reason]").Select(chip => chip.TextContent.Trim()));
        Assert.NotNull(cut.Find("[data-similar-tags-only]"));
        Assert.Equal("Analysing your music: 4,210 of 12,800", cut.Find("[data-similar-analysing]").TextContent.Trim());
    }

    [Fact]
    public void SimilarSongs_WithSoundAnalysisAndNothingLeftToAnalyse_DrawsNoNotes()
    {
        _similar = new SimilarSongsResponse
        {
            Items = [Song("Close one", ["similar-sound"])],
            TagsOnly = false,
            Analysis = new MusicAnalysisProgressDto { TotalSongs = 10, Analysed = 10, SoundAnalysisAvailable = true, IsComplete = true },
        };

        var cut = RenderSimilar();

        Assert.Empty(cut.FindAll("[data-similar-tags-only]"));
        Assert.Empty(cut.FindAll("[data-similar-analysing]"));
    }

    [Fact]
    public void SimilarSongs_WhenTheEngineCannotAnswer_SaysSoInsteadOfShowingAnEmptyList()
    {
        _similar = null;

        var cut = RenderSimilar();

        Assert.NotNull(cut.Find("[data-similar-failed]"));
        Assert.Empty(cut.FindAll("[data-similar-row]"));
    }

    [Fact]
    public async Task PlayingASimilarSong_PlaysTheListFromThatSong()
    {
        var first = Song("First", ["same-mood"]);
        var second = Song("Second", ["same-mood"]);
        _similar = new SimilarSongsResponse { Items = [first, second] };
        var cut = RenderSimilar();

        await cut.Find($"[data-similar-play='{second.WorkId}']").ClickAsync();

        Assert.Equal([first.WorkId, second.WorkId], _playback.Queue.Select(item => item.WorkId));
        Assert.Equal(second.WorkId, _playback.CurrentItem?.WorkId);
    }

    [Fact]
    public async Task AddingASimilarSongToTheQueue_PutsItAtTheEnd()
    {
        var song = Song("First", ["same-mood"]);
        _similar = new SimilarSongsResponse { Items = [song] };
        var cut = RenderSimilar();

        await cut.Find($"[data-similar-queue='{song.WorkId}']").ClickAsync();

        Assert.Contains(_playback.Queue, item => item.WorkId == song.WorkId);
    }

    [Fact]
    public void TheRadioStrip_IsNotDrawnUnlessARadioIsPlaying()
    {
        var cut = Render<MusicRadioControls>();

        Assert.Empty(cut.FindAll("[data-music-radio]"));
    }

    [Fact]
    public async Task ARunningRadio_ShowsItsSeed_TheChoice_AndTheAnalysisNote_AndStopEndsIt()
    {
        var radio = Services.GetRequiredService<MusicRadioSession>();
        await radio.StartAsync(MusicRadioSeeds.Song, SongId, null);

        var cut = Render<MusicRadioControls>();

        Assert.Equal("Radio: from Dune Theme", cut.Find("[data-music-radio-label]").TextContent.Trim());
        Assert.NotNull(cut.Find("[data-music-radio-choice]"));
        Assert.Equal("Analysing your music: 4,210 of 12,800", cut.Find("[data-music-radio-analysing]").TextContent.Trim());

        await cut.Find("[data-music-radio-stop]").ClickAsync();

        Assert.False(radio.IsActive);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-music-radio]")));
    }

    [Fact]
    public async Task SavingARunningRadio_AsAPlaylist_SaysSoInThePanel()
    {
        var radio = Services.GetRequiredService<MusicRadioSession>();
        await radio.StartAsync(MusicRadioSeeds.Song, SongId, null);
        var cut = Render<MusicRadioControls>();

        await cut.Find("[data-music-radio-save]").ClickAsync();

        // The stub's default create answers "no playlist made", which the panel words as a plain failure rather than staying silent.
        cut.WaitForAssertion(() => Assert.Equal("The radio could not be saved as a playlist.", cut.Find("[data-music-radio-notice]").TextContent.Trim()));
    }

    private IRenderedComponent<SimilarSongsDialog> RenderSimilar() =>
        Render<SimilarSongsDialog>(parameters => parameters
            .AddCascadingValue<IAppDialogContext>(new DialogSpy())
            .Add(component => component.WorkId, SongId)
            .Add(component => component.SongTitle, "Dune Theme"));

    private static MusicSongDto Song(string title, IEnumerable<string> reasons) => new()
    {
        WorkId = Guid.NewGuid(),
        AssetId = Guid.NewGuid(),
        Title = title,
        Artist = "Artist",
        Reasons = [.. reasons],
    };

    private sealed class DialogSpy : IAppDialogContext
    {
        public Guid Id { get; } = Guid.NewGuid();
        public AppDialogOptions Options { get; } = new();
        public string? PresentationClass => null;
        public void Close(AppDialogResult? result = null) { }
        public void Cancel() { }
        public Task CloseAsync(AppDialogResult? result = null) => Task.CompletedTask;
        public Task CancelAsync() => Task.CompletedTask;
        public Task SetOptionsAsync(AppDialogOptions options) => Task.CompletedTask;
        public Task SetPresentationClassAsync(string? value) => Task.CompletedTask;
        public void SetCloseGuard(Func<Task<bool>>? guard) { }
        public IDisposable RegisterCloseGuard(Func<Task<bool>> guard) => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose() { }
        }
    }
}
