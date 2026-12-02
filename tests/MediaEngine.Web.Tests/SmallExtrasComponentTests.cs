using Bunit;
using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Components.SmallExtras;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The small extras (spec small-extras): the household message and weekly digest cards on Home, the message composer, a person's two
/// switches and the theme music speaker.
/// </summary>
public sealed class SmallExtrasComponentTests : AsyncBunitContext
{
    private static readonly Guid MessageId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid DigestId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ProfileId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly List<Guid> _dismissedMessages = [];
    private readonly List<Guid> _dismissedDigests = [];
    private readonly List<SendHouseholdMessageRequest> _sent = [];
    private readonly List<SaveProfileExtrasSettingsRequest> _saved = [];
    private HouseholdMessageListResponse? _messages = new();
    private WeeklyDigestListResponse? _digests = new();
    private ProfileExtrasSettingsDto? _extras = new();
    private ThemeMusicDto? _theme;
    private (bool Sent, string? Problem) _sendOutcome = (true, null);
    private bool _saveFails;

    public SmallExtrasComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddLocalization();
        Services.AddSingleton(_ => new PlaybackSessionController(null!, null!));
        Services.AddSingleton(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetHouseholdMessagesAsync), _ => Task.FromResult(_messages));
            stub.SetHandler(nameof(IEngineApiClient.GetWeeklyDigestsAsync), _ => Task.FromResult(_digests));
            stub.SetHandler(nameof(IEngineApiClient.DismissHouseholdMessageAsync), args =>
            {
                _dismissedMessages.Add((Guid)args![0]!);
                return Task.FromResult(true);
            });
            stub.SetHandler(nameof(IEngineApiClient.DismissWeeklyDigestAsync), args =>
            {
                _dismissedDigests.Add((Guid)args![0]!);
                return Task.FromResult(true);
            });
            stub.SetHandler(nameof(IEngineApiClient.SendHouseholdMessageAsync), args =>
            {
                _sent.Add((SendHouseholdMessageRequest)args![0]!);
                return Task.FromResult(_sendOutcome);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetProfileExtrasSettingsAsync), _ => Task.FromResult(_extras));
            stub.SetHandler(nameof(IEngineApiClient.SaveProfileExtrasSettingsAsync), args =>
            {
                var request = (SaveProfileExtrasSettingsRequest)args![1]!;
                _saved.Add(request);
                if (_saveFails)
                {
                    return Task.FromResult<ProfileExtrasSettingsDto?>(null);
                }

                _extras = new ProfileExtrasSettingsDto
                {
                    ThemeMusicEnabled = request.ThemeMusicEnabled,
                    DigestEnabled = request.DigestEnabled,
                    DigestCopyToProfileId = request.DigestCopyToProfileId,
                    IsKidsProfile = _extras!.IsKidsProfile,
                    ParentChoices = _extras.ParentChoices,
                };
                return Task.FromResult<ProfileExtrasSettingsDto?>(_extras);
            });
            stub.SetHandler(nameof(IEngineApiClient.GetThemeMusicAsync), _ => Task.FromResult(_theme));
        }));
    }

    [Fact]
    public void Home_DrawsNothing_WhenThereIsNoMessageAndNoDigest()
    {
        var cut = Render<HomeHouseholdCards>();

        Assert.Empty(cut.FindAll("[data-testid='home-extras']"));
    }

    [Fact]
    public void Home_DrawsNothing_WhenTheEngineCannotBeReached()
    {
        _messages = null;
        _digests = null;

        var cut = Render<HomeHouseholdCards>();

        Assert.Empty(cut.FindAll("[data-testid='home-extras']"));
    }

    [Fact]
    public void AMessage_ShowsItsTextAndClosingItDismissesItForThisProfile()
    {
        _messages = new HouseholdMessageListResponse { Messages = [new HouseholdMessageDto { Id = MessageId, Body = "Server restarts at 9", SentAt = DateTimeOffset.UtcNow }] };
        var cut = Render<HomeHouseholdCards>();

        var card = cut.Find($"[data-household-message='{MessageId}']");
        Assert.Contains("Server restarts at 9", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("Message from your household", card.TextContent, StringComparison.Ordinal);

        card.QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-household-message]")));
        Assert.Equal([MessageId], _dismissedMessages);
    }

    [Fact]
    public void ADigest_ListsOnlyTheKindsOfThingTheWeekHad_AndTheAddedCountWithAPlusWhenCapped()
    {
        _digests = new WeeklyDigestListResponse
        {
            Digests =
            [
                new WeeklyDigestDto
                {
                    Id = DigestId, ProfileName = "Sam", IsOwn = true, WeekStart = "2026-11-23", WeekEnd = "2026-11-29",
                    WatchedTitles = 3, WatchedMinutes = 125, ReadTitles = 1, ReadMinutes = 45, FinishedTitles = 1, AddedTitles = 100, AddedCapped = true,
                },
            ],
        };

        var cut = Render<HomeHouseholdCards>();

        var card = cut.Find($"[data-weekly-digest='{DigestId}']");
        Assert.Contains("Your week", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("Watched 3 titles (2 h 5 min)", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("Read 1 title (45 min)", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("Finished 1 title", card.TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Listened", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("100+ new titles added to your Library", card.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void ADigestForAQuietWeek_SaysSo_AndAKidsCopyNamesTheChild()
    {
        _digests = new WeeklyDigestListResponse
        {
            Digests = [new WeeklyDigestDto { Id = DigestId, ProfileName = "Robin", IsOwn = false, WeekStart = "2026-11-23", WeekEnd = "2026-11-29" }],
        };

        var cut = Render<HomeHouseholdCards>();

        var card = cut.Find($"[data-weekly-digest='{DigestId}']");
        Assert.Contains("Robin's week", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("A quiet week", card.TextContent, StringComparison.Ordinal);
        Assert.Empty(card.QuerySelectorAll("li"));
    }

    [Fact]
    public void ClosingADigest_DismissesItForThisProfile()
    {
        _digests = new WeeklyDigestListResponse
        {
            Digests = [new WeeklyDigestDto { Id = DigestId, IsOwn = true, WeekStart = "2026-11-23", WeekEnd = "2026-11-29", WatchedTitles = 1, WatchedMinutes = 30 }],
        };
        var cut = Render<HomeHouseholdCards>();

        cut.Find($"[data-weekly-digest='{DigestId}'] button").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-weekly-digest]")));
        Assert.Equal([DigestId], _dismissedDigests);
    }

    [Fact]
    public void TheComposer_CannotSendAnEmptyMessage()
    {
        var cut = Render<HouseholdMessageComposer>();

        Assert.True(cut.Find("[data-testid='household-message-send']").HasAttribute("disabled"));
    }

    [Fact]
    public void TheComposer_SendsToEveryoneByDefault_ThenClearsTheBoxAndSaysSent()
    {
        var cut = Render<HouseholdMessageComposer>();
        cut.Find("textarea").Input("  Server restarts at 9  ");

        cut.Find("[data-testid='household-message-send']").Click();

        cut.WaitForAssertion(() => Assert.Contains("Sent.", cut.Find("[data-household-message-result]").TextContent, StringComparison.Ordinal));
        var request = Assert.Single(_sent);
        Assert.Equal("Server restarts at 9", request.Body);
        Assert.True(request.Everyone);
        Assert.Empty(request.ProfileIds);
        Assert.Equal(string.Empty, cut.Find("textarea").GetAttribute("value") ?? cut.Find("textarea").TextContent);
    }

    [Fact]
    public void TheComposer_SendsToChosenPeopleOnly_AndNeedsAtLeastOne()
    {
        var cut = Render<HouseholdMessageComposer>();
        cut.Find("textarea").Input("Dinner is ready");
        cut.FindAll(".app-segmented-control__item").Single(button => button.TextContent.Contains("Choose", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => cut.Find("[data-testid='household-message-people']"));
        Assert.True(cut.Find("[data-testid='household-message-send']").HasAttribute("disabled"));

        cut.Find("[data-testid='household-message-people'] input[type='checkbox']").Change(true);
        Assert.False(cut.Find("[data-testid='household-message-send']").HasAttribute("disabled"));
        cut.Find("[data-testid='household-message-send']").Click();

        cut.WaitForAssertion(() => Assert.Single(_sent));
        Assert.False(_sent[0].Everyone);
        Assert.Equal([ProfileId], _sent[0].ProfileIds);
    }

    [Fact]
    public void TheComposer_ShowsTheEnginesSentence_WhenTheMessageWasRefused()
    {
        _sendOutcome = (false, "Only an administrator can send a message.");
        var cut = Render<HouseholdMessageComposer>();
        cut.Find("textarea").Input("Hello");

        cut.Find("[data-testid='household-message-send']").Click();

        cut.WaitForAssertion(() => Assert.Contains("Only an administrator can send a message.", cut.Find("[data-household-message-result]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void TheSwitches_SaveAtOnce_AndKeepTheOtherSwitchAsItWas()
    {
        _extras = new ProfileExtrasSettingsDto { ThemeMusicEnabled = false, DigestEnabled = true };
        var cut = Render<ProfileExtrasSettings>(parameters => parameters.Add(p => p.ProfileId, ProfileId));

        cut.FindAll("input[role='switch']")[0].Change(true);

        cut.WaitForAssertion(() => Assert.Single(_saved));
        Assert.True(_saved[0].ThemeMusicEnabled);
        Assert.True(_saved[0].DigestEnabled);
    }

    [Fact]
    public void TheSwitches_SayWhenAChangeCouldNotBeSaved()
    {
        _extras = new ProfileExtrasSettingsDto();
        _saveFails = true;
        var cut = Render<ProfileExtrasSettings>(parameters => parameters.Add(p => p.ProfileId, ProfileId));

        cut.FindAll("input[role='switch']")[1].Change(true);

        cut.WaitForAssertion(() => Assert.Contains("could not be saved", cut.Find("[data-testid='profile-extras']").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void TheParentChoice_ShowsOnlyForAKidsProfileWithTheDigestOn()
    {
        var parent = Guid.NewGuid();
        _extras = new ProfileExtrasSettingsDto
        {
            DigestEnabled = true,
            IsKidsProfile = true,
            ParentChoices = [new ProfileExtrasParentChoiceDto { ProfileId = parent, DisplayName = "Alex" }],
        };
        var cut = Render<ProfileExtrasSettings>(parameters => parameters.Add(p => p.ProfileId, ProfileId));

        Assert.NotEmpty(cut.FindAll("[data-testid='profile-extras-parent']"));

        _extras = new ProfileExtrasSettingsDto { DigestEnabled = true, IsKidsProfile = false };
        var adult = Render<ProfileExtrasSettings>(parameters => parameters.Add(p => p.ProfileId, ProfileId));

        Assert.Empty(adult.FindAll("[data-testid='profile-extras-parent']"));
    }

    [Fact]
    public void ThemeMusic_DrawsNothing_WhenTheProfileHasItOffOrTheTitleHasNoTune()
    {
        var module = JSInterop.SetupModule("./js/theme-music.js");
        module.Mode = JSRuntimeMode.Loose;
        _theme = new ThemeMusicDto { Enabled = false, Available = true, Volume = 0.2 };

        var off = Render<ThemeMusicSpeaker>(parameters => parameters.Add(p => p.TitleId, "title-1"));
        Assert.Empty(off.FindAll("[data-testid='theme-music']"));

        _theme = new ThemeMusicDto { Enabled = true, Available = false, Volume = 0.2 };
        var none = Render<ThemeMusicSpeaker>(parameters => parameters.Add(p => p.TitleId, "title-2"));
        Assert.Empty(none.FindAll("[data-testid='theme-music']"));
        Assert.DoesNotContain("start", module.Invocations.Select(invocation => invocation.Identifier));
    }

    [Fact]
    public void ThemeMusic_StartsFromTheDashboardRouteAtTheEnginesVolume_AndTheSpeakerMutes()
    {
        var module = JSInterop.SetupModule("./js/theme-music.js");
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<string>("start", _ => true).SetResult("playing");
        module.Setup<bool>("setMuted", _ => true).SetResult(true);
        _theme = new ThemeMusicDto { Enabled = true, Available = true, Volume = 0.25 };

        var cut = Render<ThemeMusicSpeaker>(parameters => parameters.Add(p => p.TitleId, "title-1"));

        cut.WaitForAssertion(() => cut.Find("[data-testid='theme-music']"));
        var start = Assert.Single(module.Invocations["start"]);
        Assert.Equal("/engine-theme-music/title-1", start.Arguments[0]);
        Assert.Equal(0.25, start.Arguments[1]);
        Assert.Equal("false", cut.Find("[data-testid='theme-music'] button").GetAttribute("aria-pressed"));

        cut.Find("[data-testid='theme-music'] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid='theme-music'] button").GetAttribute("aria-pressed")));
    }

    [Fact]
    public void ThemeMusic_IsOfferedMuted_WhenTheBrowserWantsATouchFirst()
    {
        var module = JSInterop.SetupModule("./js/theme-music.js");
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<string>("start", _ => true).SetResult("blocked");
        _theme = new ThemeMusicDto { Enabled = true, Available = true, Volume = 0.25 };

        var cut = Render<ThemeMusicSpeaker>(parameters => parameters.Add(p => p.TitleId, "title-1"));

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-testid='theme-music'] button").GetAttribute("aria-pressed")));
    }
}
