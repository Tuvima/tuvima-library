using Bunit;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Web.Components.Companion;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Artwork tool on a real detail page (universal editor spec D8, D9): the bar's Artwork tab opens the floating picker instead of
/// a panel, a picture chosen there is applied at once through the Engine's edit session while the page behind the window stays as it was
/// (it shows the new picture when the window closes, v7 D9), and a season picture never makes a temporary view on the page. The Engine is
/// a hand-written stub; nothing is written anywhere.
/// </summary>
public sealed class DetailArtworkPickerPageTests : AsyncBunitContext
{
    private static readonly Guid MovieId = EditingModeTestData.MovieId;
    private static readonly Guid Stored = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid Other = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private readonly DeviceContextService _device = new(EngineApiClientStub.CreateDefault());
    private readonly List<string> _writes = [];
    private MediaEditorContextDto _context = EditingModeTestData.MovieContext();

    public DetailArtworkPickerPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddNativeUiServices();
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.ReadLensAsync), args =>
            {
                var request = (LensRequest)args![1]!;
                var fact = new WorldLink(Stored, MovieId, "Holden", "Executive officer aboard", Other,
                    "Canterbury", "individual", "Leviathan Wakes", "2026-12-01");
                var inverse = fact with
                {
                    From = Other,
                    To = MovieId,
                    Name = "Canterbury",
                    Target = "Holden",
                    Forward = false,
                    Type = "spacecraft",
                    Label = "Crew"
                };
                LensView view = new("The Expanse", "strict", [fact, inverse], [MovieId],
                    request.Reveal == MovieId ? fact with { Id = MovieId, Name = "Naomi" } : null,
                    [new("World", "Distress signal", null), new("Personal", "My place", Stored),
                     new("Library", "Chapter one", null), new("Shared", "Try this scene", null)]);
                if (request.FollowDevice == "tv")
                {
                    view = view with
                    {
                        InitialGuide = Other,
                        Guides = [
                            new(Stored, "Alternate", MovieId, Other, "Film", "Alternate suggestion"),
                            new(Other, "Survival", MovieId, Stored, "Book", "Read this next")
                        ]
                    };
                }
                return Task.FromResult<LensView?>(view);
            });
            stub.SetHandler(nameof(IEngineApiClient.WorldDraftAsync), args =>
            {
                var command = (WorldDraftCommand)args![1]!;
                _draftCalls.Add(command);
                WorldDraftView result = command.Action switch
                {
                    "Read" => new("Ready", Routes: [], Default: "builtin"),
                    "Preview" => new("Preview", "quote", Default: "builtin", Routes: [], Route: new("LM Studio", "LM Studio", "Lan", "simulated-text"), Statements: ["Iria protects Ember."], Preview: "Synthetic claims", Ceiling: _ceiling, Remaining: 4_720_000),
                    "Send" when _draftFailure != null => new(_draftFailure == "Unknown" ? "Unknown" : "Failed", "attempt", Reason: _draftFailure),
                    "Send" => new("Review", "draft", Rows: [new(0, "Iria", "individual", "Protects", "Protects", "Ember", "dragon", "Scene one", null, false, [])]),
                    "Accept" => new("Saved", Receipt: Guid.NewGuid()),
                    _ => throw new InvalidOperationException()
                };
                return Task.FromResult<WorldDraftView?>(result);
            });
            stub.SetHandler(nameof(IEngineApiClient.BrowseWorldsAsync), _ => Task.FromResult<PrivateWorld?>(_world));
            stub.SetHandler(nameof(IEngineApiClient.ReadWorldAsync), _ => Task.FromResult<PrivateWorld?>(_world));
            stub.SetHandler(nameof(IEngineApiClient.SaveWorldAsync), args =>
            {
                var edit = (CrewEdit)args![1]!;
                _worldWrites.Add(edit);
                var person = Guid.NewGuid();
                var ship = Guid.NewGuid();
                _world = edit.Undo != null ? new("3", null, [], edit.Operation) :
                    new("2", Guid.NewGuid(), [
                        new(edit.Operation, person, edit.Name!, "executive officer aboard", ship, edit.Vessel!, "individual", edit.Reference!, "2026-12-01"),
                        new(edit.Operation, ship, edit.Vessel!, "Crew · executive officer", person, edit.Name!, edit.Type!, edit.Reference!, "2026-12-01", Forward: false)
                    ], edit.Operation, Rules: _world!.Rules, Joins: []);
                return Task.FromResult<PrivateWorld?>(_world);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetMediaEditorContextAsync), _ => Task.FromResult<MediaEditorContextDto?>(_context));
            stub.SetHandler(nameof(IEngineApiClient.GetEntityArtworkAsync), _ => Task.FromResult<ArtworkEntityWorkspaceDto?>(Workspace()));
            foreach (var write in new[]
            {
                nameof(IEngineApiClient.LinkArtworkAssetAsync),
                nameof(IEngineApiClient.AddArtworkFromUrlAsync),
                nameof(IEngineApiClient.UploadCanonicalArtworkAsync),
            })
            {
                var name = write;
                stub.SetHandler(name, _ =>
                {
                    _writes.Add(name);
                    return Task.FromResult<object?>(null);
                });
            }

            stub.SetHandler(nameof(IEngineApiClient.RunEditSessionAsync), args =>
            {
                var request = (EditSessionRequest)args![0]!;
                if (!request.PreviewOnly)
                {
                    _writes.Add(nameof(IEngineApiClient.RunEditSessionAsync));
                }

                return Task.FromResult(LibraryBatchEditOutcome<EditSessionResult>.Ok(new EditSessionResult
                {
                    PreviewOnly = request.PreviewOnly,
                    Valid = true,
                    DataSaved = !request.PreviewOnly,
                    Changes = request.Changes
                        .Select(change => new EditSessionChangeResult { Id = change.Id, Kind = change.Kind, EntityId = change.EntityId, Status = EditSessionChangeStatuses.Ok })
                        .ToList(),
                }));
            });
        });
        Services.AddSingleton<IEngineApiClient>(api);
        Services.AddSingleton<IDetailsOverlayHistory>(new NoHistory());
        Services.AddSingleton<TimeProvider>(TimeProvider.System);
        Services.AddScoped<DetailsOverlayState>();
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
        Services.AddSingleton(_ => new ProviderCatalogueService(api, new MemoryCache(new MemoryCacheOptions())));
        Render<AppPopoverHost>();
        _editor = Render<EditorPopover>();
    }

    private readonly IRenderedComponent<EditorPopover> _editor;

    private static ArtworkEntityWorkspaceDto Workspace() => new(MovieId, "Work",
    [
        Variant(Stored, "Background", "Background", true, "stored-backdrop"),
        Variant(Other, "Background", "Background", false, "preview-backdrop"),
        Variant(Stored, "SeasonPoster", "Primary", true, "stored-season"),
        Variant(Other, "SeasonPoster", "Primary", false, "preview-season"),
    ]);

    private static ArtworkEntityVariantDto Variant(Guid asset, string slot, string role, bool current, string name) =>
        new(Guid.NewGuid(), asset, role, null, slot, current, false, $"/art/{name}/large", $"/art/{name}/small", 1920, 1080, "Wide", "tmdb", null);

    private static DetailPageViewModel Model() => new()
    {
        Id = MovieId.ToString("D"),
        EntityType = DetailEntityType.Movie,
        Title = "Dune: Part One",
        Tabs = [new DetailTab { Key = "overview", Label = "Overview" }],
        OverflowActions = [new DetailAction { Key = "edit", Label = "Edit", Icon = "edit" }],
        Artwork = new ArtworkSet
        {
            BackdropUrl = "/art/stored-backdrop/large",
            HeroArtwork = new HeroArtworkViewModel
            {
                Url = "/art/stored-backdrop/large",
                HasImage = true,
                Mode = HeroArtworkMode.BackdropWithRenderedTitle,
            },
        },
    };

    private long _ceiling;
    private PrivateWorld? _world;
    private readonly List<CrewEdit> _worldWrites = [];

    private readonly List<WorldDraftCommand> _draftCalls = [];
    private string? _draftFailure;

    [Theory]
    [InlineData("Unsent", "Nothing was sent.")]
    [InlineData("Rejected", "The server declined")]
    [InlineData("Invalid", "incomplete or invalid")]
    [InlineData("Unknown", "Delivery is uncertain")]
    public async Task DraftRecoveryOffersOnlyTheSafeAction(string reason, string message)
    {
        _draftFailure = reason;
        _world = new("1", null, [], Sources: [new(Guid.NewGuid(), "Glass Vale", false)],
            Rules: [new("Crew", "Crew member of", ["individual"], ["spacecraft"])]);
        await StartEditingAsync();
        _editor.WaitForAssertion(() => Assert.Contains("Build world", _editor.Markup, StringComparison.Ordinal));
        var panel = _editor.FindComponent<PrivateWorldPanel>();
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Build world");
        Click("Draft missing details");
        Click("Approve simulation");
        Assert.Contains(message, Assert.Single(panel.FindAll(".draft-panel [role=status]")).TextContent, StringComparison.Ordinal);
        var actions = panel.FindAll(".draft-panel button").Select(x => x.TextContent.Trim()).ToArray();
        Assert.Equal(reason == "Unknown", actions.Contains("Close attempt"));
        Assert.Equal(reason != "Unknown", actions.Contains("New preview"));
        Assert.DoesNotContain("Approve simulation", actions);
        Assert.Single(_draftCalls, x => x.Action == "Send");
        Assert.Empty(_worldWrites);
    }

    [Fact]
    public async Task HistoryKeepsTheCitationAndProviderWithoutTheSourceKey()
    {
        var source = Guid.NewGuid();
        _world = new("1", Guid.NewGuid(), [
            new(Guid.NewGuid(), Guid.NewGuid(), "Holden", "aboard", Guid.NewGuid(), "Canterbury",
                "individual", "Chapter one", "2026-12-01", Origin: $"Simulated · OpenAI · model · Accepted · {source:D}/12")
        ], Sources: [new(Guid.NewGuid(), "Leviathan Wakes", true)]);
        await StartEditingAsync();
        var panel = _editor.FindComponent<PrivateWorldPanel>();
        panel.Find("button").Click();
        var history = panel.Find(".world-change");
        Assert.Contains("Chapter one", history.TextContent, StringComparison.Ordinal);
        Assert.Equal("Saved on 2026-12-01", history.QuerySelector("small")!.TextContent);
        Assert.Equal("Simulated · OpenAI · model · Accepted", history.QuerySelectorAll("small").Last().TextContent);
        Assert.DoesNotContain(source.ToString(), panel.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "No hosted charge")]
    [InlineData(6097, "Simulated cost under 1 US cent")]
    [InlineData(10000, "Simulated cost up to USD 0.01")]
    [InlineData(10001, "Simulated cost up to USD 0.02")]
    public async Task PersonalDraftRequiresBothApprovalAndReview(long ceiling, string summary)
    {
        _ceiling = ceiling;
        _world = new("1", null, [], Sources: [new(Guid.NewGuid(), "Glass Vale", false)],
            Rules: [new("Crew", "Crew member of", ["individual"], ["spacecraft"]), new("Protects", "Protects", ["individual"], ["dragon"])]);
        await StartEditingAsync();
        _editor.WaitForAssertion(() => Assert.Contains("Build world", _editor.Markup, StringComparison.Ordinal));
        var panel = _editor.FindComponent<PrivateWorldPanel>();
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Build world");
        Click("Draft missing details");
        Assert.Single(panel.FindAll("button[aria-label='Close world']"));
        var details = panel.Find(".draft-panel details");
        Assert.False(details.HasAttribute("open"));
        Assert.Contains("Synthetic claims", details.TextContent, StringComparison.Ordinal);
        Assert.Equal(ceiling > 0, details.TextContent.Contains("4.720000", StringComparison.Ordinal));
        var preview = panel.Find(".draft-summary").TextContent;
        Assert.Contains("Selected statements", preview, StringComparison.Ordinal);
        Assert.Contains("Iria protects Ember.", preview, StringComparison.Ordinal);
        Assert.Contains("Another computer on your local network", panel.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Synthetic claims", preview, StringComparison.Ordinal);
        Assert.Contains(summary, preview, StringComparison.Ordinal);
        Assert.DoesNotContain(_draftCalls, x => x.Action == "Send");
        Click("Approve simulation");
        Assert.Equal("quote", Assert.Single(_draftCalls, x => x.Action == "Send").Version);
        Click("Review changes");
        Assert.DoesNotContain(_draftCalls, x => x.Action == "Accept");
        Assert.True(panel.FindAll("button").Single(b => b.TextContent.Trim() == "Accept for me").HasAttribute("disabled"));
        var check = panel.FindComponents<AppCheckbox>().Last();
        await panel.InvokeAsync(() => check.Instance.ValueChanged.InvokeAsync(true));
        Click("Accept for me");
        var accepted = Assert.Single(_draftCalls, x => x.Action == "Accept");
        Assert.True(accepted.Confirmed);
        Assert.Equal("draft", accepted.Version);
        Assert.Empty(_worldWrites);
    }

    [Fact]
    public async Task PrivateWorldStartsInTheEditorAndOnlyWritesAfterReview()
    {
        _world = new("1", null, [], Rules: [new("Crew", "Crew member of", ["individual"], ["spacecraft", "sailboat"])]);
        var title = await StartEditingAsync();
        Assert.DoesNotContain("Explore world", title.Markup, StringComparison.Ordinal);
        _editor.WaitForAssertion(() => Assert.Contains("Build world", _editor.Markup, StringComparison.Ordinal));
        var panel = _editor.FindComponent<PrivateWorldPanel>();
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Build world");
        Snapshot("start", panel.Markup);
        var inputs = panel.FindComponents<AppTextField>();
        var selects = panel.FindComponents<AppSelect>();
        var checks = panel.FindComponents<AppCheckbox>();
        await panel.InvokeAsync(() => inputs[0].Instance.ValueChanged.InvokeAsync("James Holden"));
        await panel.InvokeAsync(() => inputs[1].Instance.ValueChanged.InvokeAsync("Canterbury"));
        await panel.InvokeAsync(() => selects[1].Instance.ValueChanged.InvokeAsync("spacecraft"));
        await panel.InvokeAsync(() => selects[2].Instance.ValueChanged.InvokeAsync("executive_officer"));
        await panel.InvokeAsync(() => inputs[2].Instance.ValueChanged.InvokeAsync("Chapter one"));
        foreach (var check in checks)
        {
            await panel.InvokeAsync(() => check.Instance.ValueChanged.InvokeAsync(true));
        }

        Snapshot("entries", panel.Markup);
        Click("Review changes");
        Assert.Empty(_worldWrites);
        Snapshot("review", panel.Markup);
        Click("Save for me");
        Assert.Equal("executive_officer", Assert.Single(_worldWrites).Role);
        Snapshot("history", panel.Markup);
        title.WaitForAssertion(() => Assert.Contains("Explore world", title.Markup, StringComparison.Ordinal));
        var reader = title.FindComponent<PrivateWorldPanel>();
        reader.Find("button").Click();
        reader.FindAll("button").Single(b => b.TextContent.Trim() == "Canterbury").Click();
        Assert.Contains("Crew · executive officer", reader.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Undo", reader.Markup, StringComparison.Ordinal);
        Snapshot("explore", reader.Markup);
        Click("Undo");
        Click("Confirm undo");
        Assert.Equal(_worldWrites[0].Operation, _worldWrites[1].Undo);
        Assert.Empty(_writes);
    }

    [Fact]
    public async Task FollowUsesLaunchGuideOnceAndHonoursExplicitChoicesOnRefresh()
    {
        var panel = Render<LocalLens>(p => p.Add(x => x.Profile, MovieId).Add(x => x.Asset, Other)
            .Add(x => x.FollowDevice, "tv").Add(x => x.Seconds, 40d).Add(x => x.Duration, 100d));
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Tuvima Lens");
        Assert.Contains("Read this next", panel.Markup, StringComparison.Ordinal);
        var select = panel.FindComponent<AppSelect>();
        await panel.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(Stored.ToString()));
        Click("Reveal this detail");
        Assert.Contains("Alternate suggestion", panel.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Read this next", panel.Markup, StringComparison.Ordinal);
        Click("Back to live");
        panel.Render(p => p.Add(x => x.Profile, MovieId).Add(x => x.Asset, Other)
            .Add(x => x.FollowDevice, "tv").Add(x => x.Seconds, 10d).Add(x => x.Duration, 100d));
        Assert.DoesNotContain("Read this next", panel.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Alternate suggestion", panel.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void LensSeparatesBookmarksAndClearsAnIndividualRevealOnRewind()
    {
        var panel = Render<LocalLens>(p => p.Add(x => x.Profile, MovieId).Add(x => x.Asset, Other)
            .Add(x => x.Seconds, 40d).Add(x => x.Duration, 100d));
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Tuvima Lens");
        Snapshot("quick", panel.Markup);
        Assert.DoesNotContain("Naomi", panel.Markup, StringComparison.Ordinal);
        Click("Explore this moment");
        Click("Reveal this detail");
        Assert.Contains("Naomi", panel.Markup, StringComparison.Ordinal);
        Snapshot("moment", panel.Markup);
        panel.FindAll("input[type=checkbox]").Last().Change(false);
        Assert.DoesNotContain("Distress signal", panel.Markup, StringComparison.Ordinal);
        Assert.Contains("My place", panel.Markup, StringComparison.Ordinal);
        Assert.Contains("Try this scene", panel.Markup, StringComparison.Ordinal);
        Assert.Contains("Chapter one", panel.Markup, StringComparison.Ordinal);
        panel.Render(p => p.Add(x => x.Profile, MovieId).Add(x => x.Asset, Other)
            .Add(x => x.Seconds, 10d).Add(x => x.Duration, 100d));
        Assert.DoesNotContain("Naomi", panel.Markup, StringComparison.Ordinal);
        Click("Explore the World");
        Click("Canterbury");
        Assert.Contains("Crew", panel.Markup, StringComparison.Ordinal);
        Snapshot("lens", panel.Markup);
    }

    [Fact]
    public void FamilyAndMapKeepTheSelectedPersonAndOnlyUseSupportedSteps()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var d = Guid.NewGuid();
        var parent = new WorldLink(Guid.NewGuid(), a, "Parent", "Parent of", b, "Child", "individual", "First", "2026-12-01", Relation: "Parent");
        var sibling = new WorldLink(Guid.NewGuid(), b, "Child", "Sibling", d, "Sibling", "individual", "Second", "2026-12-01", Relation: "Sibling");
        WorldLink Reverse(WorldLink link) => link with { From = link.To, To = link.From, Name = link.Target, Target = link.Name, Forward = false };
        WorldLink[] links = [parent, Reverse(parent), sibling, Reverse(sibling)];
        Assert.Equal([parent, sibling], WorldExplore.Shortest(links, a, d));
        Assert.Empty(WorldExplore.Shortest([parent], a, d));
        var panel = Render<WorldExplore>(p => p.Add(x => x.Links, links));
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Child");
        Click("Family tree");
        Assert.Contains("Parents", panel.Markup, StringComparison.Ordinal);
        Snapshot("family", panel.Markup);
        Click("Parent");
        Assert.Contains("Children", panel.Markup, StringComparison.Ordinal);
        Click("Back");
        Assert.Contains("Parents", panel.Markup, StringComparison.Ordinal);
        Click("World map");
        Assert.Contains("Child", panel.Find(".identity").TextContent, StringComparison.Ordinal);
        Snapshot("map", panel.Markup);
    }

    [Fact]
    public async Task WorldsShelfGroupsCopiesAndSearchesBeyondThePreview()
    {
        _world = new("1", null, [], Sources: [
            new(Guid.NewGuid(), "A", true), new(Guid.NewGuid(), "B", true), new(Guid.NewGuid(), "C", true),
            new(Guid.NewGuid(), "Leviathan Wakes", true, Work: MovieId),
            new(Guid.NewGuid(), "Leviathan Wakes", true, Work: MovieId)]);
        var shelf = Render<PrivateWorldShelf>();
        Assert.Equal(3, shelf.FindComponents<PrivateWorldPanel>().Count(x => !x.Instance.Author));
        shelf.FindAll("button").Single(x => x.TextContent.Trim() == "See all").Click();
        var search = shelf.FindComponent<AppTextField>();
        await shelf.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("wakes"));
        Assert.Equal(MovieId, Assert.Single(shelf.FindComponents<PrivateWorldPanel>(), x => !x.Instance.Author).Instance.TitleId);
    }

    [Fact]
    public async Task CollectionMemberOpensItsWorldAndFindsHoldenByAlias()
    {
        var person = Guid.NewGuid();
        var ship = Guid.NewGuid();
        var article = new WorldArticle(Guid.NewGuid(), "Officer on the Canterbury.", "Jim", "Opening", null, "2026-12-01");
        var link = new WorldLink(Guid.NewGuid(), person, "James Holden", "Aboard", ship, "Canterbury",
            "individual", "Opening", "2026-12-01", Reveal: 35, Article: article);
        _world = new("1", Guid.NewGuid(), [link, link with { From = ship, To = person, Name = "Canterbury",
            Target = "James Holden", Type = "spacecraft", Forward = false, Article = null }],
            Sources: [new(Other, "Leviathan Wakes", true, new string('A', 64))]);
        var collection = Render<MediaEngine.Web.Components.Collections.CollectionWorlds>(p =>
            p.Add(x => x.Members, new CollectionEditorSeedItem[] { new(MovieId, "Leviathan Wakes") }));
        var select = collection.FindComponent<AppSelect>();
        await collection.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(MovieId.ToString()));
        var panel = collection.FindComponents<PrivateWorldPanel>().Single(x => x.Instance.Author);
        void Click(string label) => panel.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Build world");
        Assert.Equal(6, panel.FindAll(".world-sections button").Count);
        var search = panel.FindComponent<WorldExplore>().FindComponent<AppTextField>();
        await panel.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("Jim"));
        Click("James Holden");
        Assert.Contains(article.Introduction, panel.Markup, StringComparison.Ordinal);
        var pick = panel.FindComponent<WorldBiography>().FindComponent<AppSelect>();
        await panel.InvokeAsync(() => pick.Instance.ValueChanged.InvokeAsync(person.ToString()));
        Snapshot("biography", panel.Markup);
        Click("Stories");
        panel.Find("input[type=checkbox]").Change(true);
        var href = panel.Find("a[download]").GetAttribute("href")!;
        var file = System.Text.Json.JsonSerializer.Deserialize<WorldFileExchange>(Convert.FromBase64String(href.Split(',')[1]))!;
        Assert.Equal(2, file.Format);
        Assert.Equal(35, Assert.Single(file.Facts).Reveal);
        Assert.DoesNotContain(person.ToString(), System.Text.Json.JsonSerializer.Serialize(file), StringComparison.Ordinal);
        Snapshot("story", panel.Markup);
        Click("Media");
        Assert.Contains("Leviathan Wakes", panel.Markup, StringComparison.Ordinal);
        Click("Sources");
        Assert.Contains("Opening", panel.Markup, StringComparison.Ordinal);
        Click("Overview");
        Assert.Contains("Canterbury", panel.Markup, StringComparison.Ordinal);
        Assert.Empty(_worldWrites);
        Assert.All(_draftCalls, command => Assert.Equal("Read", command.Action));
    }

    private static void Snapshot(string name, string markup)
    {
        if (Environment.GetEnvironmentVariable("TUVIMA_WORLD_FIXTURES") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name + ".html"), markup);
        }
    }

    private async Task<IRenderedComponent<DetailPage>> StartEditingAsync()
    {
        await _device.InitialiseAsync(new DeviceContextSnapshot("web", "desktop", false, FinePointer: true, Hover: true));
        var cut = Render<DetailPage>(parameters => parameters.Add(page => page.Model, Model()));
        cut.Find("button[aria-label='More actions']").Click();
        cut.FindAll("[role='menuitem']").Single(item => item.TextContent.Trim() == "Edit").Click();
        _editor.WaitForAssertion(() => Assert.NotEmpty(_editor.FindAll(".tl-editor-window__tabs [role='tab']")));
        return cut;
    }

    private void OpenArtworkTool(IRenderedComponent<DetailPage> cut)
    {
        _editor.FindAll(".tl-editor-window__tabs [role='tab']").Single(tool => tool.TextContent.Trim() == "Artwork").Click();
        _editor.WaitForAssertion(() => Assert.NotEmpty(_editor.FindAll(".tl-art-picker__body")));
    }

    [Fact]
    public async Task TheArtworkTab_OpensThePickerDockedInTheEditorWindow()
    {
        var cut = await StartEditingAsync();

        OpenArtworkTool(cut);

        Assert.Single(_editor.FindAll(".tl-editor-window .tl-art-picker"));
        Assert.Equal("true", _editor.Find(".tl-editor-window__tabs [role='tab'][aria-selected='true']").GetAttribute("aria-selected"));
    }

    [Fact]
    public async Task AClickedBackgroundVersion_IsAppliedAtOnce_ButTheWindowOpenNeverChangesThePageBehindIt()
    {
        var cut = await StartEditingAsync();
        OpenArtworkTool(cut);
        Assert.Contains("stored-backdrop", cut.Find(".tl-detail-hero").InnerHtml);

        _editor.FindAll(".tl-art-picker__role").Single(card => card.QuerySelector("strong")!.TextContent.Trim() == "Background").Click();
        _editor.WaitForAssertion(() => Assert.NotEmpty(_editor.FindAll(".tl-art-picker__version:not(.tl-art-picker__add-version)")));
        _editor.FindAll(".tl-art-picker__version:not(.tl-art-picker__add-version)").Last().Click();

        // The Engine is asked at once (one write), and the page behind the window stays as it was.
        _editor.WaitForAssertion(() => Assert.Equal([nameof(IEngineApiClient.RunEditSessionAsync)], _writes));
        Assert.Contains("stored-backdrop", cut.Find(".tl-detail-hero").InnerHtml);
        Assert.DoesNotContain("preview-backdrop", cut.Find(".tl-detail-hero").InnerHtml);
    }

    [Fact]
    public async Task AChosenBackground_LeavesNothingToSave_SoSaveChangesStaysOff()
    {
        var cut = await StartEditingAsync();
        OpenArtworkTool(cut);
        _editor.FindAll(".tl-art-picker__role").Single(card => card.QuerySelector("strong")!.TextContent.Trim() == "Background").Click();
        _editor.WaitForAssertion(() => Assert.NotEmpty(_editor.FindAll(".tl-art-picker__version:not(.tl-art-picker__add-version)")));
        _editor.FindAll(".tl-art-picker__version:not(.tl-art-picker__add-version)").Last().Click();

        _editor.WaitForAssertion(() => Assert.Equal([nameof(IEngineApiClient.RunEditSessionAsync)], _writes));
        Assert.True(_editor.Find("button.tl-editor-window__save").HasAttribute("disabled"));
        Assert.Contains("stored-backdrop", cut.Find(".tl-detail-hero").InnerHtml);
    }

    [Fact]
    public async Task ASeasonPoster_NeverPutsATemporaryViewOnThePage()
    {
        _context = SeasonContext();
        var cut = await StartEditingAsync();

        OpenArtworkTool(cut);

        Assert.Empty(cut.FindAll(".tl-temporary-view"));
        Assert.DoesNotContain("tl-detail-stage--temporary", cut.Find(".tl-detail-stage").ClassName);
        Assert.Single(_editor.FindAll(".tl-art-picker"));
        Assert.Empty(_writes);
    }

    private static MediaEditorContextDto SeasonContext()
    {
        var context = EditingModeTestData.MovieContext();
        context.Scopes[0].ArtworkSlots = ["SeasonPoster", "SeasonThumb"];
        return context;
    }

    private sealed class NoHistory : IDetailsOverlayHistory
    {
        public ValueTask<bool> GoBackAsync(int steps) => ValueTask.FromResult(true);
    }
}
