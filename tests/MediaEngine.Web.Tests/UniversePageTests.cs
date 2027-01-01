using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Plugins;
using MediaEngine.Contracts.Universe;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Components.Universe;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Universe page (<c>/universe/{qid}</c>): what it shows at each width, for each kind of person, and in each state.
/// The Engine is a hand-written stub that answers the one overview read.
/// </summary>
public sealed class UniversePageTests : AsyncBunitContext
{
    // Edit is in the "..." menu of the hero (universal editor v4): open the menu, then choose Edit.
    private static void OpenEditFromMenu(IRenderedComponent<UniversePage> cut)
    {
        cut.Find(".universe-hero__more button[aria-haspopup='menu']").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[role='menuitem']")));
        cut.Find("[role='menuitem']").Click();
    }

    private const string Qid = "Q4242";

    private readonly IEngineApiClient _api;
    private readonly DeviceContextService _device;
    private readonly DashboardSessionAccessor _session = new();
    private readonly AdministratorAccessSpy _access = new();
    private readonly List<string> _calls = [];
    private Func<UniversePageLoadResult> _overview = () => UniversePageLoadResult.Loaded(Overview());
    private TaskCompletionSource<UniversePageLoadResult>? _gate;
    private EditorSubjectDto? _subject = DuneSubject();
    private readonly List<EditSessionRequest> _sessions = [];
    private IReadOnlyList<PluginSummaryResponse> _plugins = [];

    public UniversePageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddLogging();
        Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        _api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetUniversePageAsync), _ =>
            {
                _calls.Add("overview");
                return _gate is { } gate ? gate.Task : Task.FromResult(_overview());
            });
            stub.SetHandler(nameof(IEngineApiClient.GetUniverseEditorSubjectAsync), _ =>
            {
                _calls.Add("subject");
                return Task.FromResult(_subject);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetEditorUniverseThingsAsync), args =>
            {
                var kind = (string?)args![1];
                return Task.FromResult<EditorUniverseThingsDto?>(new EditorUniverseThingsDto
                {
                    UniverseId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),
                    UniverseQid = Qid,
                    UniverseName = "Dune",
                    Kinds =
                    [
                        new EditorUniverseKindDto { Key = "characters", Label = "Characters", Singular = "Character", Count = 2, Available = true },
                        new EditorUniverseKindDto { Key = "factions", Label = "Factions", Singular = "Faction", Count = 1, Available = true },
                    ],
                    KindKey = kind,
                    Total = kind is null ? 0 : 1,
                    Things = kind is null ? [] : [new EditorUniverseThingDto { Id = Guid.NewGuid(), Label = "Paul Atreides", KindKey = kind }],
                });
            });
            stub.SetHandler(nameof(IEngineApiClient.RunEditSessionAsync), args =>
            {
                var request = (EditSessionRequest)args![0]!;
                _sessions.Add(request);
                return Task.FromResult(LibraryBatchEditOutcome<EditSessionResult>.Ok(new EditSessionResult { PreviewOnly = request.PreviewOnly, Valid = true }));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetPluginsAsync), _ =>
            {
                _calls.Add("plugins");
                return Task.FromResult(_plugins);
            });
        });
        _device = new DeviceContextService(_api);
        Services.AddSingleton(_api);
        Services.AddSingleton(_device);
        Services.AddSingleton(_session);
        // The page confirms administrator status with the Engine when the session does not already say so; this Engine
        // stand-in answers that check with "not signed in", so the session's own authority decides.
        Services.AddSingleton<IHttpClientFactory>(new SignedOutEngineClients());
        Services.AddScoped<DashboardIdentityClient>();
        Services.AddScoped<UniverseStateContainer>();
        Services.AddSingleton<IAdministratorSurfaceAccessService>(_access);
        // What the editor shell inside the section slot needs, as the slot's own tests provide it.
        Services.AddSingleton(serviceProvider => new UIOrchestratorService(
            _api,
            new UniverseStateContainer(),
            new ActiveProfileSessionService(serviceProvider.GetRequiredService<Microsoft.JSInterop.IJSRuntime>(), _api),
            new ConfigurationBuilder().Build(),
            serviceProvider.GetRequiredService<ILogger<UIOrchestratorService>>()));
        Services.AddSingleton(_ => new ProviderCatalogueService(_api, new MemoryCache(new MemoryCacheOptions())));
    }

    // The hero and its totals ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("pending", "Continues when idle")]
    [InlineData("paused", "Paused")]
    [InlineData("off", "Speech analysis off")]
    public async Task NarrationShowsAudioCoverageEvenBeforeCharactersAreUnlocked(string state, string label)
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(narration: new(900, 3600, state)));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();
        cut.WaitForAssertion(() =>
        {
            var coverage = cut.Find("[data-narration-coverage]");
            Assert.Contains("0h 15m of 1h 00m", coverage.TextContent);
            Assert.Contains(label, coverage.TextContent);
            Assert.Equal("25", coverage.QuerySelector("[role=progressbar]")?.GetAttribute("aria-valuenow"));
        });
    }

    [Fact]
    public async Task TheHero_NamesTheUniverse_AndCountsItsSeriesWorksAndFormats()
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(seriesCount: 3, itemCount: 14, mediaTypes: ["Book", "Movie"]));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Dune", cut.Find(".universe-hero__title").TextContent);
            Assert.Equal("3 Series · 14 Works · 2 formats", cut.Find(".universe-hero__totals").TextContent);
        });
    }

    [Theory]
    [InlineData(1, 1, 1, "1 Series · 1 Work · 1 format")]
    [InlineData(2, 7, 1, "2 Series · 7 Works · 1 format")]
    public void TheTotalsLine_UsesSingularAndPluralWording(int series, int works, int formats, string expected)
    {
        var detail = Overview(seriesCount: series, itemCount: works, mediaTypes: Enumerable.Range(0, formats).Select(i => $"Kind{i}").ToList()).Detail;

        Assert.Equal(expected, MediaEngine.Web.Components.Universe.UniversePageText.TotalsLine(detail));
    }

    [Fact]
    public void TheTotalsLine_SaysShows_OnlyWhenEveryLineIsATvShow()
    {
        var shows = Overview(seriesCount: 2, itemCount: 20, mediaTypes: ["TV"], shelves: [AsShow(Shelf("A", "TV", "One")), AsShow(Shelf("B", "TV", "Two"))]).Detail;
        var mixed = Overview(seriesCount: 2, itemCount: 20, mediaTypes: ["TV", "Book"], shelves: [AsShow(Shelf("A", "TV", "One")), Shelf("B", "Book", "Two")]).Detail;

        Assert.Equal("2 shows · 20 Works · 1 format", MediaEngine.Web.Components.Universe.UniversePageText.TotalsLine(shows));
        Assert.StartsWith("2 Series", MediaEngine.Web.Components.Universe.UniversePageText.TotalsLine(mixed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachSeries_IsItsOwnShelf_InTheOrderTheEngineGave()
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(shelves:
        [
            Shelf("The Novels", "Book", "Dune", "Messiah"),
            Shelf("The Films", "Movie", "Part One"),
        ]));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["The Novels", "The Films"], cut.FindAll(".universe-series__title").Select(title => title.TextContent).ToArray());
            Assert.Contains("Messiah", cut.Markup);
        });
    }

    [Fact]
    public async Task TheStandaloneWorks_AreOneShelfCalledStandalone()
    {
        var page = Overview(shelves: [Shelf("The Novels", "Book", "Dune")], standalone: new DisplayShelfDto("standalone", "Standalone", "1 item", [Card("A Lone Film", "Movie")], null));
        _overview = () => UniversePageLoadResult.Loaded(page);
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("A Lone Film", cut.Markup);
            Assert.Contains("Standalone", cut.FindAll("h2").Select(heading => heading.TextContent));
        });
    }

    // Connections ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("running")]
    [InlineData("not_started")]
    public async Task WithNothingRecordedYetAndEnrichmentNotFinished_ConnectionsSaysItIsStillLearning(string state)
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(enrichment: new UniverseEnrichmentStateDto { State = state, EnrichedWorkCount = 6, WorkCount = 14 }));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Still learning about this Universe", cut.Markup);
            Assert.Contains("Details found for 6 of 14 works", cut.Markup);
            Assert.DoesNotContain("recorded for this Universe yet", cut.Markup);
            Assert.Empty(cut.FindAll(".universe-cast"));
        });
    }

    [Fact]
    public async Task WithNothingRecordedAndEnrichmentFinished_ConnectionsSaysSoPlainly()
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(enrichment: new UniverseEnrichmentStateDto { State = "ready", EnrichedWorkCount = 14, WorkCount = 14 }));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("No cast or adaptations recorded for this Universe yet.", cut.Markup);
            Assert.DoesNotContain("Still learning", cut.Markup);
        });
    }

    [Fact]
    public async Task ACastRow_OpensAlsoAppearsIn_ForThatPersonAndTheirCharacters()
    {
        var person = Guid.NewGuid();
        _overview = () => UniversePageLoadResult.Loaded(Overview(
            cast: [Cast(person, "Timothee C", ("Q1", "Paul"))]));
        await UseDeviceAsync("web", "desktop");
        var dialogs = Services.GetRequiredService<IAppDialogService>();

        var cut = RenderPage();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("button.universe-cast__row")));
        cut.Find("button.universe-cast__row").Click();

        var dialog = Assert.Single(((AppDialogService)dialogs).Dialogs);
        Assert.Equal(typeof(AlsoAppearsInPanel), dialog.ComponentType);
    }

    [Fact]
    public async Task Connections_ListsTheCastAsCharacters_AndAdaptationsWithACapitalisedRelationship()
    {
        var person = Guid.NewGuid();
        _overview = () => UniversePageLoadResult.Loaded(Overview(
            cast: [Cast(person, "Timothee C", ("Q1", "Paul"), ("Q2", "Muad'Dib"))],
            adaptations: [Adaptation("Dune: Part One", "based on", "Dune")]));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Timothee C", cut.Find(".universe-cast__name").TextContent);
            Assert.Equal("as Paul, Muad'Dib", cut.Find(".universe-cast__characters").TextContent);
            Assert.Equal("Dune: Part One — Based on Dune", cut.Find(".universe-adaptations__line").TextContent);
            Assert.DoesNotContain("Still learning", cut.Markup);
        });
    }

    [Fact]
    public async Task Connections_ShowTheSourceOnEveryCastAndAdaptationRow()
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(
            cast: [Cast(Guid.NewGuid(), "Ann", [Wikidata, new UniverseSourceDto { Kind = UniverseSourceDto.LorePlugin, Label = "Dune Wiki" }], ("Q1", "Hero"))],
            adaptations: [Adaptation("Dune: Part One", "based on", "Dune")]));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Sources: Wikidata, Dune Wiki", cut.Find(".universe-cast__source").TextContent);
            Assert.Equal("Source: Wikidata", cut.Find(".universe-adaptations__source").TextContent);
        });
    }

    [Fact]
    public async Task Connections_ListCastThenAdaptations_AndLeaveCharactersToTheirOwnRail()
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(
            cast: [Cast(Guid.NewGuid(), "Ann", ("Q1", "Hero"))],
            adaptations: [Adaptation("Dune: Part One", "based on", "Dune")],
            characters: [Character("Q10", "Paul", 3), Character("Q11", "Chani", 1), Character("Q12", "Jessica", 0)]));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(["Cast", "Adaptations"], cut.FindAll(".universe-connections__subtitle").Select(h => h.TextContent).ToArray());
            Assert.Empty(cut.FindAll(".universe-characters__name"));
            Assert.DoesNotContain("Still learning", cut.Markup);
        });
    }

    [Theory]
    [InlineData("web", "desktop", true)]
    [InlineData("web", "tablet", false)]
    [InlineData("mobile", "phone", false)]
    [InlineData("television", "tv", false)]
    public async Task TheExplorerLink_IsOnlyOnDesktop(string deviceClass, string formFactor, bool expected)
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(cast: [Cast(Guid.NewGuid(), "Ann", ("Q1", "Hero"))]));
        await UseDeviceAsync(deviceClass, formFactor);

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-connections")));
        var links = cut.FindAll("a.universe-connections__explorer");
        Assert.Equal(expected, links.Count == 1);
        if (expected)
        {
            Assert.Equal($"/universe/{Qid}/explore", links[0].GetAttribute("href"));
            Assert.Equal("Open the explorer", links[0].TextContent);
        }
    }

    // Editing -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("web", "desktop", true, true)]
    [InlineData("web", "desktop", false, false)]
    [InlineData("web", "tablet", true, true)]
    [InlineData("mobile", "phone", true, true)]
    [InlineData("television", "tv", true, false)]
    public async Task TheEditButton_IsOnlyForAdministratorsOnADesktopTabletOrPhone(
        string deviceClass, string formFactor, bool administrator, bool expected)
    {
        await UseDeviceAsync(deviceClass, formFactor);
        SignIn(administrator);

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-hero")));
        cut.WaitForAssertion(() => Assert.Equal(expected, cut.FindAll(".universe-hero__more").Count == 1));
    }

    [Fact]
    public async Task TheEditButton_Appears_WhenTheDeviceIsOnlyKnownAfterThePageHasLoaded()
    {
        // A fresh load can render before the browser has reported its device; unknown means "can't edit" until it does.
        SignIn(administrator: true);

        var cut = RenderPage();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-hero")));
        Assert.Empty(cut.FindAll(".universe-hero__more"));

        await cut.InvokeAsync(() => UseDeviceAsync("web", "desktop"));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".universe-hero__more")));
    }

    [Fact]
    public async Task ChoosingEdit_AsksForTheAdministratorUnlockFirst_AndDoesNothingElseWhenItIsRefused()
    {
        await UseDeviceAsync("web", "desktop");
        SignIn(administrator: true);
        _access.Unlocked = false;

        var cut = RenderPage();
        var editor = Render<EditorPopover>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".universe-hero__more")));
        OpenEditFromMenu(cut);

        cut.WaitForAssertion(() => Assert.Equal(1, _access.Requests));
        Assert.Empty(cut.FindAll(".tl-editing-bar"));
        Assert.Empty(editor.FindAll(".tl-editor-panel"));
        Assert.DoesNotContain("subject", _calls);
    }

    [Fact]
    public async Task WhenTheEditorCannotBeOpened_ThePageSaysSoInPlaceAtTheTopAndNoPopUpAppears()
    {
        await UseDeviceAsync("web", "desktop");
        SignIn(administrator: true);
        _access.Fails = true;

        var cut = RenderPage();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".universe-hero__more")));
        OpenEditFromMenu(cut);

        cut.WaitForAssertion(() => Assert.Contains("unavailable", cut.Find("[data-universe-edit-notice]").TextContent, StringComparison.OrdinalIgnoreCase));

        // Dismissing the alert takes it away.
        cut.Find("[data-universe-edit-notice] button").Click();
        Assert.Empty(cut.FindAll("[data-universe-edit-notice]"));
    }

    [Fact]
    public async Task ChoosingEdit_AfterTheUnlock_OpensTheSharedPopOver_WithDetailsPicturesMatchAndHistory()
    {
        var cut = await StartEditingAsync();

        _editor.WaitForAssertion(() =>
        {
            Assert.Equal(1, _access.Requests);
            Assert.Single(_editor.FindAll(".tl-editor-window"));
            Assert.Single(_editor.FindAll(".tl-editor-panel[data-tool='details']"));
        });
        // The Universe edits through the same pop-over as every other page, and the page behind never gets a bar, banner, slot, drawer or pencil.
        Assert.Empty(cut.FindAll(".tl-editing-bar"));
        Assert.Empty(cut.FindAll(".tl-editing-banner"));
        Assert.Empty(cut.FindAll(".tl-editing-slot"));
        Assert.Empty(cut.FindAll(".tl-dialog"));
        Assert.DoesNotContain("tl-editing-drawer", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(["Details", "Pictures", "Match", "History"], _editor.FindAll(".tl-editor-window__tabs [role='tab']").Select(button => button.TextContent.Trim()));
        // A Universe draws its own rail of kinds, never the family rail of a show or an album.
        _editor.WaitForAssertion(() => Assert.Single(_editor.FindAll(".tl-urail")));
        Assert.Empty(_editor.FindAll(".tl-hnav"));
        Assert.Contains("Dune", _editor.Find(".tl-editor-header__title").TextContent);
    }

    [Fact]
    public async Task TheUniverseRail_ListsTheKindsWithTheirCounts_AndOpeningOneListsItsThings()
    {
        await StartEditingAsync();

        _editor.WaitForAssertion(() => Assert.Equal(["Characters", "Factions"], _editor.FindAll(".tl-urail button[data-level]").Select(button => button.GetAttribute("data-level")).Where(level => level != "Universe")));
        _editor.Find(".tl-urail button[data-level='Characters']").Click();

        _editor.WaitForAssertion(() => Assert.Contains("Paul Atreides", _editor.Find(".tl-urail__panel").TextContent, StringComparison.Ordinal));
        Assert.Contains("Add character", _editor.Find(".tl-urail__panel").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDetailsPanel_ListsTheLocalNameAndDescription_AndTheSeriesReadOnly()
    {
        await StartEditingAsync();

        _editor.WaitForElement(".tl-editor-field[data-field-key='title'] input");
        Assert.Single(_editor.FindAll(".tl-editor-field[data-field-key='description'] textarea"));
        var series = _editor.Find(".tl-editor-details__group[aria-label='Series in this Universe']");
        Assert.Contains("The Novels", series.TextContent);
        Assert.Empty(series.QuerySelectorAll("input, textarea, button"));
    }

    [Fact]
    public async Task ARenamedUniverse_LeavesTheHeroAlone_AndSavesNothingUntilSaveChanges()
    {
        var cut = await StartEditingAsync();

        _editor.UnlockField("title");
        _editor.Find(".tl-editor-field[data-field-key='title'] input").Input("Arrakis");

        _editor.WaitForAssertion(() =>
        {
            Assert.NotEqual("Arrakis", cut.Find(".universe-hero__title").TextContent.Trim());
            Assert.Contains("Save changes", _editor.Find("button.tl-editor-window__save").TextContent);
        });
        Assert.Empty(_sessions);
    }

    [Fact]
    public async Task AFieldWithALocalOverride_OffersResetToTheCanonicalValue()
    {
        _subject = DuneSubject(overridden: true);
        await StartEditingAsync();

        var title = _editor.WaitForElement(".tl-editor-field[data-field-key='title']");

        Assert.Equal("yours", _editor.LockStateOf("title"));
        Assert.Contains(title.QuerySelectorAll("button"), button => button.GetAttribute("aria-label") == "Reset to canonical value");
    }

    [Fact]
    public async Task Cancel_EndsEditing_AndTakesThePopOverAway()
    {
        var cut = await StartEditingAsync();
        _editor.WaitForElement(".tl-editor-panel");

        _editor.Find("button.tl-editor-window__cancel").Click();

        _editor.WaitForAssertion(() =>
        {
            Assert.Empty(_editor.FindAll(".tl-editor-window"));
            Assert.Empty(_editor.FindAll(".tl-editor-panel"));
        });
        Assert.NotEmpty(cut.FindAll(".universe-hero"));
    }

    [Fact]
    public async Task AUniverseTheEngineWillNotOpen_ShowsTheReasonInThePopOver()
    {
        _subject = null;
        await StartEditingAsync(expectPanel: false);

        _editor.WaitForAssertion(() => Assert.Contains("Editing is not ready", _editor.Find(".tl-editor-window [role='alert']").TextContent));
    }

    private async Task<IRenderedComponent<UniversePage>> StartEditingAsync(bool expectPanel = true)
    {
        await UseDeviceAsync("web", "desktop");
        SignIn(administrator: true);
        _access.Unlocked = true;

        var cut = RenderPage();
        _editor = Render<EditorPopover>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".universe-hero__more")));
        OpenEditFromMenu(cut);
        _editor.WaitForAssertion(() => Assert.Single(_editor.FindAll(".tl-editor-window")));
        if (expectPanel)
        {
            _editor.WaitForElement(".tl-editor-panel");
        }

        return cut;
    }

    private IRenderedComponent<EditorPopover> _editor = default!;

    private static EditorSubjectDto DuneSubject(bool overridden = false) => new()
    {
        Id = Guid.Parse("00000000-0000-0000-0000-0000000000d1"),
        Kind = EditorSubjectKinds.Universe,
        Title = "Dune",
        ArtworkEntityKind = "Collection",
        ArtworkSlots = ["CoverArt", "Background"],
        Fields =
        [
            new EditorSubjectFieldDto { Key = "title", Label = "Name", Value = overridden ? "Arrakis" : "Dune", CanonicalValue = "Dune", IsOverridden = overridden, SourceLabel = "Wikidata" },
            new EditorSubjectFieldDto { Key = "description", Label = "Description", InputKind = EditorSubjectInputKinds.TextArea, Value = "A desert world.", CanonicalValue = "A desert world.", SourceLabel = "Wikidata" },
        ],
    };

    [Fact]
    public async Task TheAdministratorExtras_Appear_WhenTheSignInArrivesAfterThePageHasLoaded()
    {
        // A fresh load can render before the sign-in details reach the screen; when they arrive the page checks again.
        await UseDeviceAsync("web", "desktop");
        _plugins = [new PluginSummaryResponse { Id = "tuvima.fandom-lore", Name = "Fandom lore", Enabled = false }];

        var cut = RenderPage();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-connections")));
        Assert.Empty(cut.FindAll(".universe-hero__more"));
        Assert.Empty(cut.FindAll(".universe-connections__fandom a"));

        await cut.InvokeAsync(() => SignIn(administrator: true));

        cut.WaitForAssertion(() =>
        {
            Assert.Single(cut.FindAll(".universe-hero__more"));
            Assert.Single(cut.FindAll(".universe-connections__fandom a"));
        });
    }

    // The lore plugin -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task TheFandomLine_IsOnlyForAdministrators_WhenThePluginIsOff(bool administrator, bool pluginEnabled, bool expected)
    {
        await UseDeviceAsync("web", "desktop");
        SignIn(administrator);
        _plugins =
        [
            new PluginSummaryResponse { Id = "tuvima.fandom-lore", Name = "Fandom lore", Enabled = pluginEnabled },
            new PluginSummaryResponse { Id = "tuvima.other", Name = "Other", Enabled = true },
        ];

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-connections")));
        cut.WaitForAssertion(() =>
        {
            var links = cut.FindAll(".universe-connections__fandom a");
            Assert.Equal(expected, links.Count == 1);
            if (expected)
            {
                Assert.Equal("/settings/plugins?plugin=tuvima.fandom-lore", links[0].GetAttribute("href"));
                Assert.Equal("Add Fandom details", links[0].TextContent);
            }
        });
        // The plugin list is an administrator's action: other people never trigger the call.
        Assert.Equal(administrator, _calls.Contains("plugins"));
    }

    [Fact]
    public async Task AnUnreadablePluginList_HidesTheFandomLine()
    {
        await UseDeviceAsync("web", "desktop");
        SignIn(administrator: true);
        _plugins = [];

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-connections")));
        Assert.Empty(cut.FindAll(".universe-connections__fandom"));
    }

    // States --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileTheEngineAnswers_ThePageShowsALoadingSkeleton()
    {
        var gate = _gate = new TaskCompletionSource<UniversePageLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        Assert.NotEmpty(cut.FindAll(".universe-page__loading .app-skeleton"));
        Assert.Empty(cut.FindAll(".universe-hero"));
        await cut.InvokeAsync(() => gate.SetResult(UniversePageLoadResult.Loaded(Overview())));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-hero")));
    }

    [Fact]
    public async Task WhenTheEngineCannotBeReached_ThePageSaysSo_AndRetryLoadsIt()
    {
        var answers = new Queue<UniversePageLoadResult>([UniversePageLoadResult.Unavailable, UniversePageLoadResult.Loaded(Overview())]);
        _overview = () => answers.Dequeue();
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Can't reach the Engine", cut.Markup);
            Assert.Empty(cut.FindAll(".universe-hero"));
        });
        cut.Find("button.app-error-state__retry").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll(".universe-hero"));
            Assert.DoesNotContain("Can't reach the Engine", cut.Markup);
        });
    }

    [Fact]
    public async Task AUniverseThatIsNotAvailable_SaysSo_WithoutBlamingTheEngine()
    {
        _overview = () => UniversePageLoadResult.NotFound;
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.Contains("This Universe isn't available.", cut.Markup));
        Assert.DoesNotContain("Can't reach the Engine", cut.Markup);
        Assert.Empty(cut.FindAll(".universe-hero"));
    }

    [Fact]
    public async Task WhileEnrichmentIsRunning_ThePageShowsTheRunningIndicator()
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(enrichment: new UniverseEnrichmentStateDto { State = "running", EnrichedWorkCount = 1, WorkCount = 4 }));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.Equal("Enrichment running", cut.Find(".universe-hero__working").TextContent.Trim()));
    }

    [Fact]
    public async Task AUniverseWithOnlyStandaloneWorks_ShowsThePage_NotNotFound()
    {
        var page = Overview(
            seriesCount: 0,
            itemCount: 1,
            mediaTypes: ["Movie"],
            shelves: [],
            standalone: new DisplayShelfDto("standalone", "Standalone", "1 item", [Card("Only Film", "Movie")], null));
        _overview = () => UniversePageLoadResult.Loaded(page);
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("1 Work \u00B7 1 format", cut.Find(".universe-hero__totals").TextContent);
            Assert.Contains("Only Film", cut.Markup);
            Assert.Empty(cut.FindAll(".universe-series"));
            Assert.DoesNotContain("This Universe isn't available.", cut.Markup);
            // The standalone work's cover is what the hero stack is made of.
            Assert.NotEmpty(cut.FindAll(".universe-hero .artwork-stack__item"));
        });
    }

    [Fact]
    public async Task AnEnrichmentEventFromTheEngineThread_IsHandledOnTheComponentsOwnContext()
    {
        await UseDeviceAsync("web", "desktop");
        var cut = RenderPage();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-hero")));
        var container = Services.GetRequiredService<UniverseStateContainer>();

        // SignalR raises these on a pool thread; handling one off the renderer must neither throw nor read twice.
        await Task.Run(() => container.PushUniverseEnrichmentProgress(new UniverseEnrichmentProgressEvent("Q1", "A work", 1, 5, "Reading")));
        await Task.Delay(700);

        Assert.Equal(1, _calls.Count(call => call == "overview"));
        Assert.NotEmpty(cut.FindAll(".universe-hero"));
    }

    [Fact]
    public async Task AnEnrichmentEvent_DoesNotReadTheOverviewAgainStraightAfterAnotherRead()
    {
        await UseDeviceAsync("web", "desktop");
        var cut = RenderPage();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-hero")));
        var container = Services.GetRequiredService<UniverseStateContainer>();

        // The event names no Universe, so the page asks its own question, but never more than once per ten seconds.
        await cut.InvokeAsync(() => container.PushUniverseEnrichmentProgress(new UniverseEnrichmentProgressEvent("Q1", "A work", 1, 5, "Reading")));
        await Task.Delay(700);

        Assert.Equal(1, _calls.Count(call => call == "overview"));
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("not_started")]
    public async Task OtherwiseThereIsNoRunningIndicator(string state)
    {
        _overview = () => UniversePageLoadResult.Loaded(Overview(enrichment: new UniverseEnrichmentStateDto { State = state, WorkCount = 4 }));
        await UseDeviceAsync("web", "desktop");

        var cut = RenderPage();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".universe-hero")));
        Assert.Empty(cut.FindAll(".universe-hero__working"));
    }

    // Helpers -------------------------------------------------------------------------------------------------------

    private IRenderedComponent<UniversePage> RenderPage() => Render<UniversePage>(parameters => parameters.Add(page => page.Qid, Qid));

    private async Task UseDeviceAsync(string deviceClass, string formFactor) =>
        await _device.InitialiseAsync(new DeviceContextSnapshot(
            deviceClass,
            formFactor,
            Touch: formFactor != "desktop",
            FinePointer: formFactor == "desktop",
            Hover: formFactor == "desktop"));

    private void SignIn(bool administrator) =>
        _session.Set(
            "token",
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new DashboardAuthorityResponse(
                Guid.NewGuid(), Guid.NewGuid(), true, true, 1, 1, administrator, administrator, null, 1, [], [], []));

    private static readonly UniverseSourceDto Wikidata = new() { Kind = UniverseSourceDto.Wikidata, Label = "Wikidata" };

    private static UniverseSourcedCastMemberDto Cast(Guid person, string name, params (string Qid, string Label)[] characters) =>
        Cast(person, name, [Wikidata], characters);

    private static UniverseSourcedCastMemberDto Cast(Guid person, string name, IReadOnlyList<UniverseSourceDto> sources, params (string Qid, string Label)[] characters) => new()
    {
        Member = new UniverseClientCastMemberDto
        {
            PersonId = person,
            Name = name,
            Characters = characters.Select(character => new UniverseClientCastCharacterDto { Qid = character.Qid, Label = character.Label }).ToList(),
            WorkCount = 1,
        },
        Sources = sources,
    };

    private static UniverseSourcedAdaptationDto Adaptation(string label, string relationship, string sourceLabel) => new()
    {
        Adaptation = new UniverseClientAdaptationDto { Qid = $"{relationship}:{label}", Label = label, Relationship = relationship, SourceQid = "Q9", SourceLabel = sourceLabel },
        Sources = [Wikidata],
    };

    private static UniverseCharacterDto Character(string qid, string label, int workCount, bool noPlotDetails = false) => new()
    {
        Qid = qid,
        Label = label,
        WorkCount = workCount,
        NoPlotDetails = noPlotDetails,
        Sources = [Wikidata],
    };

    private static UniversePageDto Overview(
        int seriesCount = 1,
        int itemCount = 3,
        IReadOnlyList<string>? mediaTypes = null,
        IReadOnlyList<UniverseMemberShelfDto>? shelves = null,
        DisplayShelfDto? standalone = null,
        IReadOnlyList<UniverseSourcedCastMemberDto>? cast = null,
        IReadOnlyList<UniverseSourcedAdaptationDto>? adaptations = null,
        IReadOnlyList<UniverseCharacterDto>? characters = null,
        UniverseEnrichmentStateDto? enrichment = null,
        NarrationCoverageDto? narration = null) => new()
        {
            Contents = narration is null ? null : new UniverseContentsDto { Narration = narration },
            Detail = new UniverseClientDetailDto
            {
                Qid = Qid,
                Name = "Dune",
                ItemCount = itemCount,
                SeriesCount = seriesCount,
                MediaTypes = mediaTypes ?? ["Book"],
                Shelves = shelves ?? [Shelf("The Novels", "Book", "Dune")],
            },
            Connections = new UniverseConnectionsDto
            {
                Characters = characters ?? [],
                CharacterCount = characters?.Count ?? 0,
                Cast = cast ?? [],
                Adaptations = adaptations ?? [],
            },
            Standalone = standalone,
            Enrichment = enrichment ?? new UniverseEnrichmentStateDto { State = "not_started", WorkCount = 3 },
            GraphEntityCount = cast is { Count: > 0 } || characters is { Count: > 0 } ? 4 : 0,
        };

    private static UniverseMemberShelfDto AsShow(UniverseMemberShelfDto shelf) => new()
    {
        CollectionId = shelf.CollectionId,
        GroupType = "show",
        ItemCount = shelf.ItemCount,
        Shelf = shelf.Shelf,
    };

    private static UniverseMemberShelfDto Shelf(string title, string mediaType, params string[] cardTitles) => new()
    {
        CollectionId = Guid.NewGuid(),
        GroupType = "series",
        ItemCount = cardTitles.Length,
        Shelf = new DisplayShelfDto(Guid.NewGuid().ToString("D"), title, null, cardTitles.Select(cardTitle => Card(cardTitle, mediaType)).ToList(), null),
    };

    [Fact]
    public void NumberedRunKeepsFractionalAndUnmatchedEditionsAccessible()
    {
        var audio = Card("One", "Audiobook");
        var novel = Card("One", "Book") with
        {
            Badges = [new("series-position", "1")],
            Actions = [new("audio-edition", "Audiobook", audio.WorkId)],
        };
        var story = Card("Before", "Book") with { Badges = [new("series-position", "0.5")] };
        var shelf = new UniverseMemberShelfDto
        {
            CollectionId = Guid.NewGuid(),
            GroupType = "series",
            ItemCount = 4,
            Shelf = new DisplayShelfDto("run", "Run", null, [story, novel, audio, Card("Other", "Audiobook")], null),
        };

        var series = Assert.IsType<UniverseBookSeries>(UniverseBookSeries.From(Overview(shelves: [shelf])));
        Assert.Equal("One", series.First.Title);
        Assert.Equal(audio.WorkId, Assert.Single(series.Groups[0].Items).AudioId);
        Assert.Equal("Before", Assert.Single(series.Groups[1].Items).Card.Title);
        Assert.Equal("Other", Assert.Single(series.Groups[2].Items).Card.Title);
    }

    internal static DisplayCardDto Card(string title, string mediaType)
    {
        var asset = Guid.NewGuid();
        var fields = typeof(DisplayArtworkDto).GetProperties()
            .Where(property => property.Name.EndsWith("Url", StringComparison.Ordinal))
            .ToDictionary(property => property.Name, property => $"/stream/artwork/{asset:D}?variant={property.Name}");
        var artwork = System.Text.Json.JsonSerializer.Deserialize<DisplayArtworkDto>(System.Text.Json.JsonSerializer.Serialize(fields))!;
        return new DisplayCardDto(asset, asset, asset, null, mediaType, "work", title, null, [], artwork, "portrait", "default", "caption", "bottom", null, [], new(false, true, false, false), DateTimeOffset.UtcNow);
    }

    private sealed class AdministratorAccessSpy : IAdministratorSurfaceAccessService
    {
        public bool Unlocked { get; set; } = true;

        public bool Fails { get; set; }

        public int Requests { get; private set; }

        public Task<bool> EnsureUnlockedAsync(CancellationToken ct = default)
        {
            Requests++;
            if (Fails)
            {
                throw new InvalidOperationException("The unlock check failed.");
            }

            return Task.FromResult(Unlocked);
        }
    }

    private sealed class SignedOutEngineClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new SignedOutHandler(), true) { BaseAddress = new Uri("http://engine.test") };
    }

    private sealed class SignedOutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
    }
}
