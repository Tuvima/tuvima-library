using Bunit;
using MediaEngine.Contracts.Details;
using MediaEngine.Web.Components.Companion;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class LensMemoryTests : AsyncBunitContext
{
    [Fact]
    public async Task LensShowsBothChaptersAndOpensTheFirstPoint()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/app-dialog.js").Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddNativeUiServices();
        var saved = new LensMoment("Passage", "A lantern in the harbour",
            new("text", 0, "epubcfi(/6,/2!/4/2/1:4,/4!/4/2/1:9)"), "Personal");
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.ReadLensAsync), _ =>
                Task.FromResult<LensView?>(new("Harbour", "strict", [], [], null, Memory: new([saved], [], []))))));
        string? jump = null;
        var cut = Render<LocalLens>(p => p.Add(x => x.Profile, Guid.NewGuid()).Add(x => x.Asset, Guid.NewGuid())
            .Add(x => x.Locator, "epubcfi(/6/4!/4/2/1:10)").Add(x => x.LibraryNotebook, true)
            .Add(x => x.GoCfi, (string value) => { jump = value; }));
        await cut.Find("button").ClickAsync(new());
        await cut.Find("[data-lens-recap]").ClickAsync(new());
        Assert.Equal("Chapter 1 – Chapter 2", cut.Find("[data-lens-jump]").TextContent.Trim());
        await cut.Find("[data-lens-jump]").ClickAsync(new());
        Assert.Equal("epubcfi(/6/2!/4/2/1:4)", jump);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task RecallRequestsPersonalPageAndTimeReferencesOnlyInLibrary(bool library, bool page)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/app-dialog.js").Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddNativeUiServices();
        var reads = new List<LensRequest>();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.ReadLensAsync), args =>
            {
                var request = (LensRequest)args![1]!;
                reads.Add(request);
                var saved = new LensMoment("Bookmark", "Harbour map", new(page ? "page" : "time", 5), "Personal");
                LensMemory? memory = request.IncludePassages ? new([saved], [], []) : null;
                return Task.FromResult<LensView?>(new("Harbour", "strict", [], [], null, Memory: memory));
            })));
        var positions = new List<double>();
        var cut = Render<LocalLens>(p =>
        {
            p.Add(x => x.Asset, Guid.NewGuid()).Add(x => x.Profile, Guid.NewGuid()).Add(x => x.LibraryNotebook, library);
            if (page)
            {
                p.Add(x => x.Page, 10).Add(x => x.GoPage, (int at) => positions.Add(at));
            }
            else
            {
                p.Add(x => x.Seconds, 10d).Add(x => x.Seek, (double at) => positions.Add(at));
            }
        });
        await cut.Find("button").ClickAsync(new());
        Assert.False(Assert.Single(reads).IncludePassages);
        await cut.Find("[data-lens-recap]").ClickAsync(new());
        Assert.Equal(library, reads.Last().IncludePassages);
        Assert.Equal(library, cut.Markup.Contains("Harbour map", StringComparison.Ordinal));
        Assert.Empty(positions);
        if (library)
        {
            await cut.Find("[data-lens-jump]").ClickAsync(new());
            Assert.Equal(5d, Assert.Single(positions));
        }
    }

    [Fact]
    public async Task DismissAndReviewDoNotSeekAndOnlyExplicitNavigationChangesPosition()
    {
        var profile = Guid.NewGuid();
        var asset = Guid.NewGuid();
        var reads = new List<LensRequest>();
        var seeks = new List<double>();
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.SetupModule("./js/app-dialog.js").Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddNativeUiServices();
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.ReadLensAsync), args =>
            {
                var request = (LensRequest)args![1]!;
                reads.Add(request);
                LensMemory? memory = request.Recall ? new(
                    [new("Bookmark", "My passage", new("time", 5), "Personal")],
                    [new("Mention", "Alice", new("time", 3), "Subtitle"),
                     new("Appearance", "Alice", new("time", 5), "World", "First arrival")], ["Alice"]) : null;
                return Task.FromResult<LensView?>(new("Book", "strict", [], [], null, Memory: memory, OfferRecap: true));
            })));

        var cut = Render<LocalLens>(p => p.Add(x => x.Asset, asset).Add(x => x.Profile, profile)
            .Add(x => x.Seconds, 10d).Add(x => x.Selection, "Alice").Add(x => x.Seek, (double at) => seeks.Add(at)));
        await cut.Find("button").ClickAsync(new());
        Assert.Equal("Alice", Assert.Single(reads).Selection);
        Assert.Contains("First arrival", cut.Markup);
        await cut.Find("[data-lens-dismiss]").ClickAsync(new());
        Assert.Empty(cut.FindAll("[data-lens-dismiss]"));
        await cut.Find("[data-lens-recap]").ClickAsync(new());
        Assert.Contains("My passage", cut.Markup);
        Assert.Empty(seeks);
        await cut.Find("[data-lens-jump]").ClickAsync(new());
        Assert.Equal(5d, Assert.Single(seeks));
        Assert.DoesNotContain("My passage", cut.Markup);
        await cut.Find("button").ClickAsync(new());
        cut.Render(p => p.Add(x => x.Asset, asset).Add(x => x.Profile, Guid.NewGuid()).Add(x => x.Seconds, 5d));
        Assert.DoesNotContain("First arrival", cut.Markup);
        Assert.DoesNotContain("Alice", cut.Markup);
    }
}
