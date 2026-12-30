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
