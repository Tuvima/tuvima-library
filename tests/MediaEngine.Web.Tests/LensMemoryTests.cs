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
