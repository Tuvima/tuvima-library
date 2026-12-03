using Bunit;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Web.Components.Collections;
using MediaEngine.Web.Models.ViewDTOs;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Curated collections list reloads quietly when a manual save is made somewhere else (a collection renamed in its editor), so the
/// new name shows without a page reload. Enrichment messages never reload it, the tiles stay on screen while the new list loads, and a
/// list whose own editor is open waits for the window to close.
/// </summary>
public sealed class CollectionsPageLiveRefreshTests : AsyncBunitContext
{
    private static readonly Guid CollectionId = Guid.Parse("33333333-aaaa-bbbb-cccc-000000000001");

    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());
    private string _nameOnTheEngine = "Weekend Picks";
    private int _catalogLoads;
    private int _peopleLoads;
    private bool _catalogFails;
    private TaskCompletionSource<List<CollectionManagementCatalogViewModel>>? _held;

    public CollectionsPageLiveRefreshTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetCollectionCatalogAsync), _ =>
            {
                Interlocked.Increment(ref _catalogLoads);
                if (_catalogFails)
                {
                    return Task.FromException<List<CollectionManagementCatalogViewModel>>(new HttpRequestException("The Engine is not answering."));
                }

                return _held?.Task ?? Task.FromResult(Catalog(_nameOnTheEngine));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetPersonsPageAsync), _ =>
            {
                Interlocked.Increment(ref _peopleLoads);
                return Task.FromResult<MediaEngine.Contracts.Paging.PagedResponse<MediaEngine.Contracts.Persons.PersonListItemResponse>?>(null);
            });
        });
        Services.AddSingleton<IEngineApiClient>(api);
        Services.AddSingleton(_device);
        Services.AddSingleton(new DashboardSessionAccessor());
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        Services.AddScoped<ActiveProfileSessionService>();
        Services.AddScoped<UniverseStateContainer>();
        Services.AddScoped<UIOrchestratorService>();
        Services.AddScoped<CollectionEditorLauncherService>();
        Services.AddSingleton(new SavedItemService(api));
        Services.AddSingleton(new MediaReactionService(api));
        Services.AddSingleton<ListenAudioDragService>();
        Services.AddSingleton(_ => new PlaybackSessionController(null!, null!));
    }

    private static List<CollectionManagementCatalogViewModel> Catalog(string name) =>
    [
        new() { Id = CollectionId, Name = name, CollectionType = "Custom", FillKind = CollectionFillKinds.HandPicked },
    ];

    private IRenderedComponent<CollectionsPage> RenderCurated()
    {
        var cut = Render<CollectionsPage>(parameters => parameters.Add(page => page.Section, "curated"));
        cut.WaitForAssertion(() => Assert.Contains(_nameOnTheEngine, cut.Markup, StringComparison.Ordinal));
        return cut;
    }

    // The live message arrives on a background thread, as the hub's handler runs it.
    private Task Arrive(string provider)
    {
        var state = Services.GetRequiredService<UniverseStateContainer>();
        return Task.Run(() => state.PushMetadataHarvested(new MetadataHarvestedEvent(CollectionId, provider, ["name"])));
    }

    private static async Task NothingHappens() => await Task.Delay(400);

    // A quiet reload draws nothing until its answer arrives, so wait on the Engine call itself rather than on a render.
    private async Task WaitForCatalogLoadAsync(int loadsBefore)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_catalogLoads == loadsBefore && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.True(_catalogLoads > loadsBefore);
    }

    [Fact]
    public async Task TheCuratedList_WhenAManualSaveArrives_ShowsTheNewNameWithoutAReload()
    {
        var cut = RenderCurated();
        var loadsBefore = _catalogLoads;
        _nameOnTheEngine = "Friday Night";

        await Arrive("user_manual");

        cut.WaitForAssertion(() => Assert.Contains("Friday Night", cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Weekend Picks", cut.Markup, StringComparison.Ordinal);
        Assert.True(_catalogLoads > loadsBefore);
    }

    [Fact]
    public async Task TheCuratedList_WhileTheNewListLoads_KeepsTheTilesOnScreenAndShowsNoLoadingState()
    {
        var cut = RenderCurated();
        _held = new TaskCompletionSource<List<CollectionManagementCatalogViewModel>>();
        var loadsBefore = _catalogLoads;

        await Arrive("user_manual");
        await WaitForCatalogLoadAsync(loadsBefore);

        // Draw the page again while the new list is still out: a reload that cleared the list or showed Loading would show here.
        cut.Render();
        Assert.Contains("Weekend Picks", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Loading collections", cut.Markup, StringComparison.Ordinal);

        await cut.InvokeAsync(() => _held.SetResult(Catalog("Friday Night")));
        cut.WaitForAssertion(() => Assert.Contains("Friday Night", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheCuratedList_WhenTheQuietReloadFails_KeepsShowingTheListWithNoErrorState()
    {
        var cut = RenderCurated();
        _catalogFails = true;
        var loadsBefore = _catalogLoads;

        await Arrive("user_manual");
        await WaitForCatalogLoadAsync(loadsBefore);
        await NothingHappens();
        cut.Render();

        Assert.Contains("Weekend Picks", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Collections failed to load", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Loading collections", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheCuratedList_WhenAManualSaveArrives_LeavesThePeopleListAlone()
    {
        var cut = RenderCurated();
        cut.WaitForAssertion(() => Assert.True(_peopleLoads > 0));
        var peopleBefore = _peopleLoads;
        var loadsBefore = _catalogLoads;
        _nameOnTheEngine = "Friday Night";

        await Arrive("user_manual");

        cut.WaitForAssertion(() => Assert.Contains("Friday Night", cut.Markup, StringComparison.Ordinal));
        Assert.True(_catalogLoads > loadsBefore);
        Assert.Equal(peopleBefore, _peopleLoads);
    }

    [Fact]
    public async Task TheCuratedList_WhenAnEditorOpensDuringTheWait_ReloadsOnlyAfterItCloses()
    {
        var cut = RenderCurated();
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var host = Services.GetRequiredService<EditorHost>();
        host.Mode.HasPermission = true;
        var loadsBefore = _catalogLoads;
        _nameOnTheEngine = "Friday Night";

        await Arrive("user_manual");
        Assert.True(await cut.InvokeAsync(() => host.Mode.EnterAsync()));
        await Task.Delay(900);

        Assert.Equal(loadsBefore, _catalogLoads);

        await cut.InvokeAsync(() => host.Mode.Leave());

        cut.WaitForAssertion(() => Assert.Contains("Friday Night", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheCuratedList_WhenEnrichmentArrives_DoesNotReload()
    {
        RenderCurated();
        var loadsBefore = _catalogLoads;

        await Arrive("tmdb");
        await NothingHappens();

        Assert.Equal(loadsBefore, _catalogLoads);
    }

    [Fact]
    public async Task TheCuratedListWhoseEditorIsOpen_WhenAManualSaveArrives_WaitsAndReloadsWhenTheEditorCloses()
    {
        var cut = RenderCurated();
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var host = Services.GetRequiredService<EditorHost>();
        host.Mode.HasPermission = true;
        Assert.True(await cut.InvokeAsync(() => host.Mode.EnterAsync()));
        var loadsBefore = _catalogLoads;
        _nameOnTheEngine = "Friday Night";

        await Arrive("user_manual");
        await NothingHappens();

        Assert.Equal(loadsBefore, _catalogLoads);
        Assert.DoesNotContain("Friday Night", cut.Markup, StringComparison.Ordinal);

        await cut.InvokeAsync(() => host.Mode.Leave());

        cut.WaitForAssertion(() => Assert.Contains("Friday Night", cut.Markup, StringComparison.Ordinal));
        Assert.True(_catalogLoads > loadsBefore);
    }

    [Fact]
    public async Task ACuratedListThatWasLeft_NoLongerReloadsForAManualSave()
    {
        RenderCurated();
        await DisposeComponentsAsync();
        var loadsBefore = _catalogLoads;

        await Arrive("user_manual");
        await NothingHappens();

        Assert.Equal(loadsBefore, _catalogLoads);
    }
}
