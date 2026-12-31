using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Editor;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class EditorAdaptationReviewTests : AsyncBunitContext
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task PrivateReviewStartsWithoutSpeechAndStaleChangesRequireReload(bool phone, bool assisted)
    {
        var profile = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var book = Guid.NewGuid();
        var session = new DashboardSessionAccessor();
        session.Set("token", Guid.NewGuid(), profile, Guid.NewGuid(),
            new DashboardAuthorityResponse(profile, profile, true, true, 1, 1, true, true, null, 1, [], [], []));
        var source = new EditionPosition(PlacementKind.Passage, 0, 20, 1, 12);
        var next = new EditionPosition(PlacementKind.Passage, 0, 12, 2, 19);
        var scene = new AdaptationCandidate(0, new(PlacementKind.Time, 124000, 126000), source,
            AlignmentEvidence.Phrase, 7, 7, .45);
        AdaptationReview? sent = null;
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.FindAdaptationBooksAsync), _ =>
                Task.FromResult<AdaptationBook[]?>([new(book, "Rescue", "Sky", "2024")]));
            stub.SetHandler(nameof(IEngineApiClient.CompareAdaptationAsync), args =>
            {
                Assert.Equal(new AdaptationRequest(profile, book, UseLocalAi: assisted), args![1]);
                return Task.FromResult<AdaptationResult?>(new(screen, book, null, "revision", false, 3, [scene]));
            });
            stub.SetHandler(nameof(IEngineApiClient.PreviewSceneAsync), args =>
            {
                Assert.Equal(screen, args![0]);
                Assert.Equal(new PassageRequest(new(profile, book, UseLocalAi: assisted), "revision", 0), args[1]);
                return Task.FromResult<byte[]?>(null);
            });
            stub.SetHandler(nameof(IEngineApiClient.PreviewAdaptationAsync), args =>
            {
                var request = Assert.IsType<PassageRequest>(args![1]);
                var position = request.Position ?? source;
                return Task.FromResult<PassagePreview?>(new("A boat", position == source ? "A storm" : "A harbour",
                    position, null, next, "The coast"));
            });
            stub.SetHandler(nameof(IEngineApiClient.ReviewAdaptationAsync), args =>
            {
                sent = Assert.IsType<AdaptationReview>(args![1]);
                return Task.FromResult(false);
            });
        });
        Services.AddLogging();
        Services.AddSingleton(api);
        Services.AddSingleton(session);
        Services.AddSingleton(new DeviceContextService(api));
        JSInterop.Mode = JSRuntimeMode.Loose;
        var cut = Render<EditorAdaptationReview>(p => p.Add(x => x.Screen, screen).Add(x => x.Phone, phone));
        void Click(string label) => cut.FindAll("button").Single(b => b.TextContent.Trim() == label).Click();
        Click("Compare with a book");
        cut.Find("input:not([type=checkbox])").Input("Rescue");
        var ai = cut.FindAll("input[type=checkbox]").Last();
        Assert.False(ai.HasAttribute("checked"));
        if (assisted)
        {
            ai.Change(true);
        }
        Click("Find books");
        Click("Rescue");
        Assert.Contains("00:02:04", cut.Markup);
        Assert.Contains("A storm", cut.Markup);
        Assert.True(cut.Find("video").HasAttribute("playsinline"));
        Click("Mark passage as omitted");
        Assert.Null(sent);
        Assert.Contains("this entire passage", cut.Markup);
        Click("Cancel");
        if (assisted && phone)
        {
            Click("Mark passage as omitted");
            Click("Confirm absence");
            Assert.Equal(new AdaptationReview(profile, book, "revision", 0, AlignmentDecision.PassageOmitted,
                3, UseLocalAi: true), sent);
            Assert.Contains("Reload before trying again", cut.Markup);
            return;
        }
        Click("Play scene");
        Assert.Contains("Could not prepare", cut.Markup);
        Assert.Null(sent);
        Click("Later passage");
        Assert.Contains("A harbour", cut.Markup);
        Assert.Null(sent);
        Click("Keep corrected match");
        Assert.Equal(new AdaptationReview(profile, book, "revision", 0, AlignmentDecision.Keep, 3, next, UseLocalAi: assisted), sent);
        Assert.Contains("Reload before trying again", cut.Markup);
        Assert.All(cut.FindAll(".decisions button"), b => Assert.True(b.HasAttribute("disabled")));
        Click("Reload comparison");
        Assert.Contains("A storm", cut.Markup);
        await cut.InvokeAsync(() => session.Set(null, null, null, null, null));
        Assert.DoesNotContain("A storm", cut.Markup);
    }
}
