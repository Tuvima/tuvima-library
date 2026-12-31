using Bunit;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Companion;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

public sealed class StoryBookmarkTests : AsyncBunitContext
{
    [Theory]
    [InlineData("a red", "the blue")]
    [InlineData("a red", null)]
    [InlineData(null, "two")]
    public void WordingChangesNeedUniqueContextOnBothSides(string? book, string? screen)
    {
        static string Line(string? words) => $"At the shore {words} ships arrived safely.";
        var change = Assert.Single(AdaptationWording.Find(Line(book), Line(screen)));
        Assert.Equal(book, change.Original);
        Assert.Equal(screen, change.Adapted);
        Assert.Empty(AdaptationWording.Find(Line(book), "At the shore"));
        Assert.Empty(AdaptationWording.Find(Line(book) + " At the shore", Line(screen)));
        Assert.Empty(AdaptationWording.Find(Line(book), Line(book).ToUpperInvariant()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConfirmedAbsenceHasNoDestination(bool reading)
    {
        Services.AddScoped<ReadingSyncTransfer>();
        var book = Guid.NewGuid();
        var text = new VersionSide("text", "At sea", 2, Text: "The crew watched a ship appear in the harbour.");
        var scene = new VersionSide("screen", "The crossing", AtMs: 10000, Text: "A ship on the horizon.");
        var match = reading
            ? new VersionComparison(text, new("omitted", scene.Title), Passage: new(PlacementKind.Passage, 0, 8, 1, 53), BookAsset: book)
            : new VersionComparison(scene, new("screenOnly", text.Title));
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetStoryMomentsAsync), _ =>
                Task.FromResult(new StoryMoments([], [], null, [], Comparison: match)))));
        var view = Render<LensVersions>(p => p.Add(x => x.Profile, Guid.NewGuid()).Add(x => x.Work, Guid.NewGuid())
            .Add(x => x.Asset, reading ? book : Guid.NewGuid()).Add(x => x.Seconds, reading ? 0d : 12d)
            .Add(x => x.LibraryNotebook, true).Add(x => x.Locator, "point")
            .Add(x => x.BookPoint, reading ? (_, _) => Task.FromResult<int[]?>([1, 4]) : null));
        view.Find("button").Click();
        Assert.Contains("You confirmed", view.Markup);
        Assert.Empty(view.FindAll("[data-lens-adaptation]"));
        Assert.Empty(view.FindAll("[data-lens-wording]"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public void AdaptationPreviewRequiresAnExplicitRecheckedJump(bool reading, bool automatic, bool possible = false)
    {
        Services.AddScoped<ReadingSyncTransfer>();
        var profile = Guid.NewGuid();
        var screen = Guid.NewGuid();
        var book = Guid.NewGuid();
        var work = Guid.NewGuid();
        var text = new VersionSide("text", "At sea", 2, Text: "The crew watched a ship appear in the harbour.");
        var scene = new VersionSide("screen", "At sea · The crossing", AtMs: 10000, Text: "The crew watched a boat appear in the harbour.");
        var passage = new EditionPosition(PlacementKind.Passage, 0, 8, 1, 53);
        var match = new VersionComparison(reading ? text : scene, reading ? scene : text,
            Passage: passage, BookAsset: book, ScreenAsset: screen, ScreenWork: work, Automatic: automatic);
        var review = new AdaptationReview(profile, book, "edition", 1, AlignmentDecision.Pending, 3);
        var pending = possible;
        var reads = 0;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.ReviewAdaptationAsync), args =>
            {
                Assert.Equal(screen, args![0]);
                Assert.Equal(review with { Decision = reading ? AlignmentDecision.Keep : AlignmentDecision.Reject }, args[1]);
                pending = false;
                return Task.FromResult(true);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetStoryMomentsAsync), args =>
            {
                var sent = Assert.IsType<StoryMomentRequest>(args![1]);
                Assert.Equal(reading ? 1 : (int?)null, sent.BookSpine);
                Assert.Equal(reading ? 4 : (int?)null, sent.BookWord);
                reads++;
                return Task.FromResult(new StoryMoments([], [], null, [], Comparison: pending ? match with
                {
                    Suggestion = review,
                    ScreenWork = null,
                    First = match.First with { Text = reading ? "Mara rescued the sailor at the lighthouse at sunrise." : "At dawn near the lighthouse Mara saved the sailor." },
                    Second = match.Second with { Text = reading ? "At dawn near the lighthouse Mara saved the sailor." : "Mara rescued the sailor at the lighthouse at sunrise." }
                } : match));
            });
        }));
        var view = Render<LensVersions>(p => p.Add(x => x.Profile, profile).Add(x => x.Work, reading ? Guid.NewGuid() : work)
            .Add(x => x.Asset, reading ? book : screen).Add(x => x.Seconds, reading ? 0d : 12d)
            .Add(x => x.LibraryNotebook, true).Add(x => x.Locator, "point")
            .Add(x => x.BookPoint, reading ? (_, _) => Task.FromResult<int[]?>([1, 4]) : null));
        var transfer = Services.GetRequiredService<ReadingSyncTransfer>();
        var target = reading ? work : book;
        view.Find("button").Click();
        if (possible)
        {
            Assert.Contains("Possible match", view.Markup);
            Assert.DoesNotContain("Wording changes", view.Markup);
            Assert.Empty(view.FindAll("[data-lens-adaptation]"));
            view.Find(reading ? "[data-lens-keep]" : "[data-lens-reject]").Click();
            Assert.False(pending);
            Assert.Null(transfer.TakeAdaptation(profile, target));
            if (!reading)
            {
                Assert.Empty(view.FindAll("article"));
                return;
            }
        }
        Assert.Contains("ship appear", view.Markup);
        Assert.Contains("boat", view.Markup);
        Assert.Contains("Wording changes", view.Markup);
        Assert.Contains(automatic ? "Matched automatically" : "scenes you kept", view.Markup);
        if (automatic && reading)
        {
            Assert.Contains("Matched scene", view.Markup);
            Assert.DoesNotContain("Reviewed scene", view.Markup);
        }
        Assert.Null(transfer.TakeAdaptation(profile, target));
        view.Find("[data-lens-adaptation]").Click();
        Assert.Equal(possible ? 3 : 2, reads);
        Assert.Equal(match, transfer.TakeAdaptation(profile, target));
        Assert.Null(transfer.TakeAdaptation(profile, target));
    }

    [Fact]
    public void ComparingDoesNotOfferHandoffAndRewindDropsThePassage()
    {
        Services.AddLocalization();
        Services.AddScoped<ReadingSyncTransfer>();
        var profile = Guid.NewGuid();
        var match = new ReadingSyncMatchDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new ReadingSyncAnchorDto(1, 6, 15, 10000, 16000, 10, 42) { IsSentence = true });
        StoryMomentRequest? sent = null;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetStoryMomentsAsync), args =>
            {
                Assert.Equal(match.AudioId, args![0]);
                sent = Assert.IsType<StoryMomentRequest>(args[1]);
                return Task.FromResult(new StoryMoments([], [], null, [], Comparison: new(
                    new("recording", "Narration", AtMs: 10000), new("text", "Book", 2, Text: "The verified line"), match)));
            })));
        var view = Render<LensVersions>(p => p.Add(x => x.Profile, profile).Add(x => x.Work, match.AudioWorkId)
            .Add(x => x.Asset, match.AudioId).Add(x => x.Seconds, 12d));
        Assert.Null(sent);
        view.Find("button").Click();
        Assert.Equal(new StoryMomentRequest(profile, match.AudioWorkId, 12, CompareVersions: true), sent);
        Assert.Contains("The verified line", view.Markup);
        Assert.Null(Services.GetRequiredService<ReadingSyncTransfer>().Take(profile, match.BookId));
        view.Render(p => p.Add(x => x.Seconds, 9d));
        Assert.DoesNotContain("The verified line", view.Markup);
    }

    [Theory]
    [InlineData(CompanionKinds.Film)]
    [InlineData(CompanionKinds.Episode)]
    public void KeptPassageIsAnExplicitReadAndDisappearsOnRewind(string kind)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddScoped<ReadingSyncTransfer>();
        var profile = Guid.NewGuid();
        var asset = Guid.NewGuid();
        var context = new CompanionContextDto { Kind = kind, WorkId = Guid.NewGuid(), Title = "At sea" };
        StoryMomentRequest? sent = null;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetStoryMomentsAsync), args =>
            {
                Assert.Equal(asset, args![0]);
                sent = Assert.IsType<StoryMomentRequest>(args[1]);
                return Task.FromResult(new StoryMoments([], [], null, [],
                    new("The island", 25000, "The harbour", "A boat appeared.")));
            })));
        var cut = Render<CompanionScreen>(p => p.Add(x => x.Context, context)
            .Add(x => x.Mode, CompanionModes.Follow).Add(x => x.Viewer, profile)
            .Add(x => x.FollowedAsset, asset).Add(x => x.Seconds, 30d));
        Assert.Empty(cut.FindComponents<KeptScene>());
        cut.Render(p => p.Add(x => x.CanReview, true));
        Assert.Null(sent);
        cut.FindComponent<KeptScene>().Find("button").Click();
        Assert.Equal(new StoryMomentRequest(profile, context.WorkId, 30, RevealKeptScene: true), sent);
        Assert.Contains("A boat appeared.", cut.Markup);
        cut.Render(p => p.Add(x => x.Seconds, 23d));
        Assert.DoesNotContain("A boat appeared.", cut.Markup);
        cut.Render(p => p.Add(x => x.Mode, CompanionModes.Manual));
        Assert.Empty(cut.FindComponents<KeptScene>());
    }

    [Fact]
    public void SuggestionsAreOptInAndOpeningOneHandsTheVerifiedSentenceToTheReader()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddScoped<ReadingSyncTransfer>();
        var profile = Guid.NewGuid();
        var context = new CompanionContextDto { Kind = CompanionKinds.Audiobook, WorkId = Guid.NewGuid() };
        var match = new ReadingSyncMatchDto(Guid.NewGuid(), Guid.NewGuid(), context.WorkId,
            new ReadingSyncAnchorDto(8, 12, 21, 3000, 6100, 10, 42) { IsSentence = true });
        StoryMomentRequest? sent = null;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetStoryMomentsAsync), args =>
            {
                sent = (StoryMomentRequest)args![1]!;
                return Task.FromResult(new StoryMoments([], [], null, [new("Canterbury", match)]));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetReadingSyncMatchesAsync), _ => Task.FromResult(new[] { match }));
        }));
        var cut = Render<StoryBookmarks>(p => p.Add(x => x.Context, context).Add(x => x.Profile, profile)
            .Add(x => x.Asset, match.AudioId).Add(x => x.Seconds, 10d));
        Assert.Null(sent);
        cut.FindAll("button").Single(b => b.TextContent.Contains("Suggest moments")).Click();
        Assert.True(sent!.Suggest);
        Assert.Equal(10d, sent.PositionSeconds);
        Assert.Contains("Canterbury", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent.Contains("Preview in ebook")).Click();
        Assert.Equal(match, Services.GetRequiredService<ReadingSyncTransfer>().Take(profile, match.BookId));
        Assert.EndsWith($"/read/{match.BookId:D}", Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri);
    }

    [Fact]
    public void FollowCapturesTheTapAndLinksTheChosenSceneOnlyOnRequest()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLocalization();
        Services.AddScoped<ReadingSyncTransfer>();
        var profile = Guid.NewGuid();
        var context = new CompanionContextDto { Kind = CompanionKinds.Audiobook, WorkId = Guid.NewGuid(), Title = "Leviathan Wakes" };
        var mark = new StoryMark(Guid.NewGuid(), Guid.NewGuid(), context.WorkId, context.Title, "Canterbury", 65);
        var scene = new StoryMark(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Episode one", "Ship", 33);
        CreateAudiobookBookmarkRequestDto? sent = null;
        StoryBookmarkLink? link = null;
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.CreateAudiobookBookmarkWithOutcomeAsync), args =>
            {
                sent = (CreateAudiobookBookmarkRequestDto)args![1]!;
                return Task.FromResult(new AudiobookBookmarkOperationResult<AudiobookBookmarkDto>(
                    AudiobookBookmarkOperationOutcome.Success, new() { Id = mark.Id }));
            });
            stub.SetHandler(nameof(IEngineApiClient.GetStoryMomentsAsync), args =>
            {
                var read = (StoryMomentRequest)args![1]!;
                return Task.FromResult(new StoryMoments([new(mark, link == null ? [] : [scene], null)],
                    read.IncludeChoices ? [scene] : [], null, []));
            });
            stub.SetHandler(nameof(IEngineApiClient.LinkStoryBookmarksAsync), args =>
            {
                link = (StoryBookmarkLink)args![0]!;
                return Task.FromResult(true);
            });
        }));
        var cut = Render<CompanionScreen>(p => p.Add(x => x.Context, context)
            .Add(x => x.Mode, CompanionModes.Follow).Add(x => x.Viewer, profile)
            .Add(x => x.FollowedAsset, mark.Asset).Add(x => x.Seconds, 65d));
        void Click(string label) => cut.FindAll(".story button").Single(b => b.TextContent.Contains(label)).Click();
        Click("Bookmark this moment");
        cut.Render(p => p.Add(x => x.Seconds, 70d));
        cut.Find(".story input").Input("Canterbury");
        Click("Save bookmark");
        Assert.Equal(65d, sent!.PositionSeconds);
        Assert.Equal(profile, sent.ProfileId);
        Assert.DoesNotContain(scene.Title, cut.Markup);
        Click("Link an episode bookmark");
        Assert.Null(link);
        Click(scene.Title);
        Assert.Equal(new StoryBookmarkLink(profile, scene.Id, mark.Id), link);
        Assert.Contains("Compare versions", cut.Markup);
        cut.Render(p => p.Add(x => x.Seconds, 12d).Add(x => x.Boundary, 1L));
        Assert.DoesNotContain(scene.Title, cut.Markup);
        cut.Render(p => p.Add(x => x.Viewer, (Guid?)null));
        Assert.Empty(cut.FindAll(".story"));
    }
}
