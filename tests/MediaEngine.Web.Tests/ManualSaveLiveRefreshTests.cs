using System.Reflection;
using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.ProfileState;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain.Enums;
using MediaEngine.Web.Components.Browse;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RouteData = Microsoft.AspNetCore.Components.RouteData;

namespace MediaEngine.Web.Tests;

/// <summary>
/// A manual save made in another window (the Engine's "MetadataHarvested" message from "user_manual") refreshes an item page that shows
/// that item, quietly, with no notice. Enrichment messages and messages about other items leave the page alone, and so does a page whose
/// own editor is open: the page behind the editor never changes while someone is editing.
/// </summary>
public sealed class ManualSaveLiveRefreshTests : AsyncBunitContext
{
    private static readonly Guid MovieId = Guid.Parse("11111111-aaaa-bbbb-cccc-000000000001");

    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());
    private readonly DashboardSessionAccessor _session = new();
    private int _pageLoads;
    private string _titleOnTheEngine = "Dune: Part One";
    private readonly IRenderedComponent<EditorPopover> _editor;

    public ManualSaveLiveRefreshTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        var api = EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetDetailPageAsync), _ =>
            {
                Interlocked.Increment(ref _pageLoads);
                return Task.FromResult<DetailPageViewModel?>(Model(_titleOnTheEngine));
            }));
        Services.AddSingleton<IEngineApiClient>(api);
        Services.AddSingleton(_device);
        Services.AddSingleton(_session);
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddScoped<ActiveProfileSessionService>();
        Services.AddScoped<UniverseStateContainer>();
        Services.AddScoped<UIOrchestratorService>();
        Services.AddScoped<CollectionEditorLauncherService>();
        Services.AddSingleton(new SavedItemService(api));
        Services.AddSingleton(new MediaReactionService(api));
        Services.AddSingleton<ListenAudioDragService>();
        Services.AddSingleton(_ => new PlaybackSessionController(null!, null!));
        _editor = Render<EditorPopover>();
    }

    private static DetailPageViewModel Model(string title) => new()
    {
        Id = MovieId.ToString("D"),
        EntityType = DetailEntityType.Movie,
        Title = title,
        Tabs = [new DetailTab { Key = "overview", Label = "Overview" }],
        OverflowActions =
        [
            new DetailAction { Key = "edit", Label = "Edit", Icon = "edit" },
            new DetailAction { Key = "status-history", Label = "Viewing history", Icon = "history" },
        ],
    };

    private IRenderedComponent<DetailPage> RenderPage() =>
        Render<DetailPage>(parameters => parameters.Add(page => page.Model, Model("Dune: Part One")));

    // The live message arrives on a background thread, as the hub's handler runs it.
    private Task Arrive(Guid itemId, string provider, params string[] fields)
    {
        var state = Services.GetRequiredService<UniverseStateContainer>();
        return Task.Run(() => state.PushMetadataHarvested(new MetadataHarvestedEvent(itemId, provider, fields)));
    }

    private static async Task NothingHappens() => await Task.Delay(400);

    [Fact]
    public async Task APageShowingAnItem_WhenAManualSaveOfThatItemArrives_ReloadsAndShowsTheSavedValues()
    {
        var cut = RenderPage();
        var loadsBefore = _pageLoads;
        _titleOnTheEngine = "Dune (Director's Cut)";

        await Arrive(MovieId, "user_manual", "title");

        cut.WaitForAssertion(() => Assert.Contains("Dune (Director's Cut)", cut.Markup, StringComparison.Ordinal));
        Assert.True(_pageLoads > loadsBefore);
    }

    [Fact]
    public async Task APageShowingAnItem_WhenAManualSaveOfAnotherItemArrives_StaysAsItIs()
    {
        var cut = RenderPage();
        var loadsBefore = _pageLoads;

        await Arrive(Guid.NewGuid(), "user_manual", "title");
        await NothingHappens();

        Assert.Equal(loadsBefore, _pageLoads);
        Assert.NotNull(cut.Instance.Model);
    }

    [Fact]
    public async Task APageShowingAnItem_WhenEnrichmentOfThatItemArrives_StaysAsItIs()
    {
        RenderPage();
        var loadsBefore = _pageLoads;

        await Arrive(MovieId, "tmdb", "description");
        await NothingHappens();

        Assert.Equal(loadsBefore, _pageLoads);
    }

    [Fact]
    public async Task APageWhoseEditorIsOpen_WhenAManualSaveArrives_DoesNotChangeBehindTheWindow_AndReloadsWhenItCloses()
    {
        var cut = await OpenTheEditorAsync();
        var loadsBefore = _pageLoads;
        _titleOnTheEngine = "Changed elsewhere";

        await Arrive(MovieId, "user_manual", "title");
        await NothingHappens();

        Assert.Equal(loadsBefore, _pageLoads);
        Assert.DoesNotContain("Changed elsewhere", cut.Markup, StringComparison.Ordinal);

        await CloseTheEditorAsync();

        cut.WaitForAssertion(() => Assert.Contains("Changed elsewhere", cut.Markup, StringComparison.Ordinal));
        Assert.True(_pageLoads > loadsBefore);
    }

    [Fact]
    public async Task APageWhoseEditorWasOpenedAndClosed_WhenAManualSaveArrives_ReloadsAsBefore()
    {
        var cut = await OpenTheEditorAsync();
        await CloseTheEditorAsync();
        var loadsBefore = _pageLoads;
        _titleOnTheEngine = "Saved in the other window";

        await Arrive(MovieId, "user_manual", "title");

        cut.WaitForAssertion(() => Assert.Contains("Saved in the other window", cut.Markup, StringComparison.Ordinal));
        Assert.True(_pageLoads > loadsBefore);
    }

    private async Task<IRenderedComponent<DetailPage>> OpenTheEditorAsync()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var id = Guid.NewGuid();
        _session.Set("test-session-token", id, id, Guid.NewGuid(),
            new DashboardAuthorityResponse(id, id, true, true, 1, 1, true, true, null, 1, [], [], ["metadata.manage"]));
        var cut = RenderPage();
        cut.Find(".tl-detail-secondary-actions button[aria-label='More actions']").Click();
        cut.FindAll("[role='menuitem']").Single(item => item.TextContent.Trim() == "Edit").Click();
        _editor.WaitForAssertion(() => Assert.Single(_editor.FindAll(".tl-editor-window")));
        return cut;
    }

    // The window closes the way a discard or Done ends it: the editor's mode goes off. The editor stays bound to the page afterwards.
    private async Task CloseTheEditorAsync()
    {
        var host = Services.GetRequiredService<EditorHost>();
        await _editor.InvokeAsync(() => host.Mode.Leave());
        Assert.False(host.IsOpen);
    }

    [Fact]
    public async Task APageThatWasLeft_NoLongerReloadsForAManualSave()
    {
        RenderPage();
        await DisposeComponentsAsync();
        var loadsBefore = _pageLoads;

        await Arrive(MovieId, "user_manual", "title");
        await NothingHappens();

        Assert.Equal(loadsBefore, _pageLoads);
    }
}

/// <summary>
/// The browse lists (Watch, Read, Listen) reload quietly when a manual save is made somewhere else, so a renamed title or a new cover
/// shows without a refresh. Enrichment messages, which arrive by the hundred during ingestion, do not reload the list.
/// </summary>
public sealed class ManualSaveBrowseListRefreshTests : AsyncBunitContext
{
    private static readonly LibraryBrowsePreset Preset = new()
    {
        RouteBase = "/watch",
        Title = "Watch",
        HeroVariant = BrowseHeroVariant.Watch,
        Tabs = [new BrowseTabPreset { Id = "movies", Label = "Movies", MediaType = "Movies" }],
    };

    private static readonly Guid Movie = Guid.Parse("6b0b8b0a-8c8e-4a5e-9c79-0c2d6d4b4f11");

    private int _listLoads;
    private readonly DetailsOverlayState _overlay;

    public ManualSaveBrowseListRefreshTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetProfilesAsync), _ => Task.FromResult(new List<ProfileViewModel>
            {
                new(TestSessions.Profile, "Test User", "#C9922E", "Standard", DateTimeOffset.UtcNow),
            }));
            stub.SetHandler(nameof(IEngineApiClient.GetDetailPageAsync), _ => Task.FromResult<DetailPageViewModel?>(new DetailPageViewModel
            {
                Id = Movie.ToString("D"),
                EntityType = DetailEntityType.Movie,
                Title = "Dune",
                OverflowActions = [new DetailAction { Key = "edit", Label = "Edit", Icon = "edit" }],
            }));
            stub.SetHandler(nameof(IEngineApiClient.GetDisplayBrowseAsync), _ =>
            {
                Interlocked.Increment(ref _listLoads);
                return Task.FromResult<DisplayPageDto?>(new DisplayPageDto("browse", "Browse", null, null, [], []));
            });
        });
        Services.AddSingleton(api);
        Services.AddSingleton(new DeviceContextService(api));
        Services.AddSingleton(TestSessions.For(kids: false, administrator: false, canManageMetadata: true));
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddScoped<ActiveProfileSessionService>();
        Services.AddScoped<UniverseStateContainer>();
        Services.AddScoped<UIOrchestratorService>();
        Services.AddScoped<CollectionEditorLauncherService>();
        Services.AddSingleton(new SavedItemService(api));
        Services.AddSingleton(new MediaReactionService(api));
        Services.AddSingleton<ListenAudioDragService>();
        Services.AddSingleton(_ => new PlaybackSessionController(null!, null!));
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/watch/movies");
        _overlay = new DetailsOverlayState(nav, new NoHistory());
        _overlay.RememberPage("/watch/movies", new RouteData(typeof(Blank), new Dictionary<string, object?>()));
        _overlay.Attach();
    }

    private IRenderedComponent<MediaBrowseShell> RenderList()
    {
        var list = Render<MediaBrowseShell>(parameters => parameters
            .Add(shell => shell.Preset, Preset)
            .Add(shell => shell.Tab, "movies")
            .AddCascadingValue(_overlay));
        list.WaitForAssertion(() => Assert.NotNull(typeof(MediaBrowseShell)
            .GetField("_activeProfileId", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list.Instance)));
        list.WaitForAssertion(() => Assert.True(_listLoads > 0));
        return list;
    }

    private Task Arrive(string provider)
    {
        var state = Services.GetRequiredService<UniverseStateContainer>();
        return Task.Run(() => state.PushMetadataHarvested(new MetadataHarvestedEvent(Guid.NewGuid(), provider, ["title"])));
    }

    [Fact]
    public async Task ABrowseList_WhenAManualSaveArrives_LoadsItsContentAgain()
    {
        RenderList();
        await Task.Delay(300);
        var loadsBefore = _listLoads;

        await Arrive("user_manual");

        // The reload waits a moment so a burst of saves is one reload.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_listLoads == loadsBefore && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.True(_listLoads > loadsBefore);
    }

    [Fact]
    public async Task ABrowseList_WhenEnrichmentArrives_DoesNotLoadItsContentAgain()
    {
        RenderList();
        await Task.Delay(300);
        var loadsBefore = _listLoads;

        await Arrive("tmdb");
        await Task.Delay(1500);

        Assert.Equal(loadsBefore, _listLoads);
    }

    [Fact]
    public async Task ABrowseListWhoseEditorIsOpen_WhenAManualSaveArrives_WaitsAndReloadsOnceWhenTheEditorCloses()
    {
        await Services.GetRequiredService<DeviceContextService>().InitialiseAsync(
            new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var list = RenderList();
        await list.InvokeAsync(() => (Task)typeof(MediaBrowseShell)
            .GetMethod("OpenItemEditorAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(list.Instance, [Movie])!);
        var host = Services.GetRequiredService<EditorHost>();
        Assert.True(host.IsOpen);
        await Task.Delay(300);
        var loadsBefore = _listLoads;

        await Arrive("user_manual");
        await Task.Delay(1500);

        Assert.Equal(loadsBefore, _listLoads);

        await list.InvokeAsync(() => host.Mode.Leave());

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_listLoads == loadsBefore && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        await Task.Delay(1500);
        Assert.Equal(loadsBefore + 1, _listLoads);
    }

    private sealed class Blank : ComponentBase
    {
    }

    private sealed class NoHistory : IDetailsOverlayHistory
    {
        public ValueTask<bool> GoBackAsync(int steps) => ValueTask.FromResult(true);
    }
}
