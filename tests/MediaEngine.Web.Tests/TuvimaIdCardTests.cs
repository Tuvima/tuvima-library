using Bunit;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Components.Settings;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Settings;
using MediaEngine.Web.Services.Theming;
using MediaEngine.Web.Services.Ui;
using MediaEngine.Web.Tests.Support;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>The Settings > Security card for Tuvima ID (spec tuvima-id-sign-in, ID-WP3): one quiet card per state, for server administrators only.</summary>
public sealed class TuvimaIdCardTests : AsyncBunitContext
{
    private const string Address = "https://id.example.test/link?code=KQ7M-4TXD";

    private readonly DashboardSessionAccessor _session = new();
    private readonly SpyDialogs _dialogs = new();
    private readonly SpyAccess _access;
    private Guid _account = Guid.NewGuid();
    private Guid _profile = Guid.NewGuid();
    private int _checks;
    private TuvimaIdStatusResponse? _status = new() { State = TuvimaIdLinkStates.NotLinked };
    private TuvimaIdStartLinkResponse? _start;
    private readonly Queue<TuvimaIdLinkPollResponse?> _polls = new();
    private TuvimaIdUnlinkResponse? _unlink = new() { Outcome = TuvimaIdUnlinkOutcomes.Unlinked };
    private TuvimaIdStatusResponse? _statusAfterUnlink = new() { State = TuvimaIdLinkStates.NotLinked };
    private TuvimaIdStatusResponse? _statusAfterLinked;
    private bool _holdPollsWhenQueueIsEmpty;
    private bool _linked;
    private bool _unlinked;
    private int _statusReads;

    public TuvimaIdCardTests()
    {
        _access = new SpyAccess(this);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddNativeUiServices();
        Services.AddSingleton<IAppDialogService>(_dialogs);
        Services.AddSingleton<IAdministratorSurfaceAccessService>(_access);
        Services.AddSingleton(_session);
        Services.AddSingleton<IEngineApiClient>(EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.GetTuvimaIdStatusAsync), _ =>
            {
                Interlocked.Increment(ref _statusReads);
                return Task.FromResult(_unlinked ? _statusAfterUnlink : _linked ? _statusAfterLinked : _status);
            });
            stub.SetHandler(nameof(IEngineApiClient.StartTuvimaIdLinkAsync), _ => Task.FromResult(_start));
            stub.SetHandler(nameof(IEngineApiClient.CheckTuvimaIdLinkAsync), _ =>
            {
                Interlocked.Increment(ref _checks);
                if (_polls.Count == 0 && _holdPollsWhenQueueIsEmpty)
                {
                    return new TaskCompletionSource<TuvimaIdLinkPollResponse?>().Task;
                }

                var answer = _polls.Count > 0 ? _polls.Dequeue() : new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.Pending };
                _linked |= answer?.Outcome == TuvimaIdPollOutcomes.Linked;
                return Task.FromResult(answer);
            });
            stub.SetHandler(nameof(IEngineApiClient.UnlinkTuvimaIdAsync), _ =>
            {
                _unlinked |= _unlink?.Outcome == TuvimaIdUnlinkOutcomes.Unlinked;
                return Task.FromResult(_unlink);
            });
        }));
        Services.AddSingleton(sp => new DeviceContextService(sp.GetRequiredService<IEngineApiClient>()));
        Services.AddSingleton(sp => new TuvimaIdLinkState(sp.GetRequiredService<IEngineApiClient>(), _session) { PollIntervalOverride = TimeSpan.FromMilliseconds(1) });
        SetAdministrator(true);
    }

    [Fact]
    public void ForSomeoneWhoIsNotAnAdministrator_NothingIsDrawnAndTheEngineIsNotAsked()
    {
        SetAdministrator(false);

        var cut = Render<TuvimaIdCard>();

        Assert.Equal(string.Empty, cut.Markup.Trim());
        Assert.DoesNotContain("Tuvima ID", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(0, _statusReads);
    }

    [Fact]
    public void TheCardDrawsItselfForAnAdministrator_AndNotForAnyoneElse()
    {
        var asAdministrator = Render<TuvimaIdCard>();
        asAdministrator.WaitForAssertion(() => Assert.NotEmpty(asAdministrator.FindAll("[data-tuvima-id-view='not-linked']")));

        SetAdministrator(false);
        var asMember = Render<TuvimaIdCard>();
        Assert.Empty(asMember.FindAll("[data-tuvima-id-view]"));
    }

    [Fact]
    public void WhileTheLinkIsBeingRead_ShowsTheStandardLoadingState()
    {
        var gate = new TaskCompletionSource<TuvimaIdStatusResponse?>();
        Services.AddSingleton<IEngineApiClient>(EngineApiClientStub.Create(stub =>
            stub.SetHandler(nameof(IEngineApiClient.GetTuvimaIdStatusAsync), _ => gate.Task)));

        var cut = Render<TuvimaIdCard>();

        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='loading'] .app-skeleton"));
        gate.SetResult(new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.NotLinked });
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='not-linked']")));
    }

    [Fact]
    public void WhenTheFeatureIsNotConfigured_ShowsOnlyAQuietComingSoonCard()
    {
        _status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.ComingSoon };

        var cut = RenderLoaded("coming-soon");

        Assert.Equal("Coming soon", cut.Find("[data-tuvima-id-status]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-tuvima-id-start]"));
        Assert.Empty(cut.FindAll("[data-tuvima-id-unlink]"));
    }

    [Fact]
    public void WhenNotLinked_ShowsTheConsentWording_ALearnMoreLink_AndTheLinkButton()
    {
        var cut = RenderLoaded("not-linked");

        Assert.Equal("Not linked", cut.Find("[data-tuvima-id-status]").TextContent.Trim());
        Assert.Equal(
            "This will tell Tuvima ID this server's name and a random installation code. It will not share your library, titles, files or photos.",
            cut.Find("[data-tuvima-id-consent]").TextContent.Trim());
        var learnMore = cut.Find("[data-tuvima-id-learn-more]");
        Assert.Equal(MediaEngine.Web.Services.Navigation.ProjectLinks.TuvimaIdGuide, learnMore.GetAttribute("href"));
        Assert.Equal("_blank", learnMore.GetAttribute("target"));
        Assert.Contains("Link with Tuvima ID", cut.Find("[data-tuvima-id-start]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTuvimaIdLetGoOfThisServer_SaysUnlinkedFromTuvimaIdAndOffersToLinkAgain()
    {
        _status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.NotLinked, Message = "Unlinked from Tuvima ID." };

        var cut = RenderLoaded("not-linked");

        Assert.Equal("Unlinked from Tuvima ID.", cut.Find("[data-tuvima-id-notice]").TextContent.Trim());
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-start]"));
    }

    [Fact]
    public void WhenTheEngineCannotBeAsked_SaysLibraryCouldNotCheck_AndCanTryAgain()
    {
        _status = null;

        var cut = RenderLoaded("unreachable");

        Assert.Equal("Library couldn't check this right now. Try again.", cut.Find("[data-tuvima-id-unreachable]").TextContent.Trim());
        Assert.DoesNotContain("Tuvima ID can't be reached", cut.Markup, StringComparison.Ordinal);
        _status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.NotLinked };
        cut.FindAll("button").Single(button => button.TextContent.Contains("Try again", StringComparison.Ordinal)).Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='not-linked']")));
    }

    [Fact]
    public async Task LinkWithTuvimaId_ShowsTheCode_AnOpenButtonInANewTab_AndAQrCode()
    {
        _start = Started();
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linking']")));
        Assert.Equal("KQ7M-4TXD", cut.Find("[data-tuvima-id-code]").TextContent.Trim());
        var open = cut.Find("[data-tuvima-id-open]");
        Assert.Equal(Address, open.GetAttribute("href"));
        Assert.Equal("_blank", open.GetAttribute("target"));
        Assert.Equal("noopener noreferrer", open.GetAttribute("rel"));
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-qr] svg"));
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-waiting]"));
    }

    [Fact]
    public async Task WhenTheOwnerApproves_TheCardShowsLinkedWithTheServerName()
    {
        _start = Started();
        _polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.Linked });
        _statusAfterLinked = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Shy's Library", HasKey = true, LinkedAt = DateTimeOffset.UtcNow };
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linked']")));
        Assert.Equal("Linked to Tuvima ID", cut.Find("[data-tuvima-id-status]").TextContent.Trim());
        Assert.Equal("Shy's Library", cut.Find("[data-tuvima-id-server-name]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-tuvima-id-code]"));
        Assert.DoesNotContain("tuvima.app", cut.Markup, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TuvimaIdPollOutcomes.Denied, "The link request was declined on Tuvima ID. Nothing was linked.")]
    [InlineData(TuvimaIdPollOutcomes.Expired, "That code ran out. Start again to get a new one.")]
    [InlineData(TuvimaIdPollOutcomes.Rejected, "Tuvima ID did not accept this server's details. Start again.")]
    public async Task WhenLinkingEndsWithoutALink_SaysWhyInPlainWords_AndOffersToTryAgain(string outcome, string sentence)
    {
        _start = Started();
        _polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = outcome });
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='problem']")));
        Assert.Equal(sentence, cut.Find("[data-tuvima-id-problem]").TextContent.Trim());
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-start]"));
    }

    [Fact]
    public async Task WhenAPlanIsNeeded_ExplainsIt_WithoutAPrice_AndOffersSubscribeInANewTab()
    {
        _start = Started();
        _polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.PlanRequired, SubscribeUrl = "https://id.example.test/subscribe" });
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-plan]")));
        Assert.Contains("part of a Tuvima Trove plan", cut.Find("[data-tuvima-id-plan]").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("$", cut.Markup, StringComparison.Ordinal);
        var subscribe = cut.Find("[data-tuvima-id-subscribe]");
        Assert.Equal("https://id.example.test/subscribe", subscribe.GetAttribute("href"));
        Assert.Equal("_blank", subscribe.GetAttribute("target"));
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReachedWhileLinking_TellsTheOwnerItWillKeepTrying_AndKeepsTheCode()
    {
        _start = Started();
        _polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.Unreachable });
        _holdPollsWhenQueueIsEmpty = true;
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-check-unreachable]")));
        Assert.Contains("keeps trying while the code lasts", cut.Find("[data-tuvima-id-check-unreachable]").TextContent, StringComparison.Ordinal);
        Assert.Equal("KQ7M-4TXD", cut.Find("[data-tuvima-id-code]").TextContent.Trim());
    }

    [Fact]
    public void WhenLinked_ShowsTheServerName_NoPeopleCountYet_AndAnUnlinkButton()
    {
        _status = Linked();

        var cut = RenderLoaded("linked");

        Assert.Equal("Linked to Tuvima ID", cut.Find("[data-tuvima-id-status]").TextContent.Trim());
        Assert.Equal("Home", cut.Find("[data-tuvima-id-server-name]").TextContent.Trim());
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-unlink]"));
        Assert.DoesNotContain("Nobody has joined", cut.Markup, StringComparison.Ordinal);
    }

    // ---- ID-WP6: the plan line, the amber line, and the people ----------------------------------------------------------------------

    private static string Day(DateTimeOffset value) => value.ToLocalTime().ToString("MMM d, yyyy", System.Globalization.CultureInfo.CurrentCulture);

    private static readonly DateTimeOffset PaidThrough = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private TuvimaIdStatusResponse LinkedWith(TuvimaIdPlanResponse plan)
    {
        var status = Linked();
        status.Plan = plan;
        return status;
    }

    [Fact]
    public void WhenLinkedAndThePlanIsActive_ShowsPremiumWithItsRenewalDate_AndNoAmberLine()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Active, PaidThrough = PaidThrough, IdSignInAvailable = true });

        var cut = RenderLoaded("linked");

        Assert.Equal($"Premium, renews {Day(PaidThrough)}", cut.Find("[data-tuvima-id-plan-line]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-tuvima-id-plan-notice]"));
    }

    [Fact]
    public void WhenThePlanIsInGrace_ShowsTheAmberLineWithBothDates()
    {
        var graceUntil = PaidThrough.AddDays(7);
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Grace, PaidThrough = PaidThrough, GraceUntil = graceUntil, IdSignInAvailable = true });

        var cut = RenderLoaded("linked");

        var notice = cut.Find("[data-tuvima-id-plan-notice='grace']");
        Assert.Equal($"Premium ended on {Day(PaidThrough)}. ID sign-in pauses on {Day(graceUntil)}.", notice.TextContent.Trim());
        Assert.Contains("tl-alert-warning", notice.ClassName, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenThePlanIsPaused_SaysSignInIsPaused_AndThatNothingWasDeleted()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Paused, PaidThrough = PaidThrough, IdSignInPaused = true });

        var cut = RenderLoaded("linked");

        var notice = cut.Find("[data-tuvima-id-plan-notice='paused']").TextContent;
        Assert.Contains("Tuvima ID sign-in is paused", notice, StringComparison.Ordinal);
        Assert.Contains("Nothing on this server was deleted", notice, StringComparison.Ordinal);
        Assert.Equal("Paused", cut.Find("[data-tuvima-id-plan-line]").TextContent.Trim());
    }

    [Fact]
    public void WhenTuvimaIdSuspendedTheServer_ShowsItsReasonInAmber()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Suspended, SuspendedReason = "Please contact Tuvima support.", IdSignInPaused = true });

        var cut = RenderLoaded("linked");

        var notice = cut.Find("[data-tuvima-id-plan-notice='suspended']").TextContent;
        Assert.Contains("Tuvima ID has suspended this server.", notice, StringComparison.Ordinal);
        Assert.Contains("Please contact Tuvima support.", notice, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenThePlanCannotBeChecked_SaysSo_WithoutAnAmberLine()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Unknown, UnknownReason = TuvimaIdPlanUnknownReasons.NotCheckedYet });

        var cut = RenderLoaded("linked");

        Assert.Equal("Can't check your plan right now", cut.Find("[data-tuvima-id-plan-line]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-tuvima-id-plan-notice]"));
    }

    [Fact]
    public void WhenNobodyHasJoinedWithTuvimaId_ShowsTheEmptyText()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Active, PeopleCount = 0 });

        var cut = RenderLoaded("linked");

        Assert.Equal("Nobody has joined with Tuvima ID yet. Add a person to send an invitation.", cut.Find("[data-tuvima-id-people]").TextContent.Trim());
    }

    [Theory]
    [InlineData(1, "1 person")]
    [InlineData(4, "4 people")]
    public void WhenPeopleHaveJoined_ShowsHowMany(int count, string expected)
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Active, PeopleCount = count });

        var cut = RenderLoaded("linked");

        Assert.Equal(expected, cut.Find("[data-tuvima-id-people]").TextContent.Trim());
        Assert.DoesNotContain("Nobody has joined", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void WhenThePlanIsEndingAndSomeoneHasOnlyTuvimaId_SaysTheyWillBeOfferedALocalPassword()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse
        {
            State = TuvimaIdPlanStates.Grace,
            PaidThrough = PaidThrough,
            GraceUntil = PaidThrough.AddDays(7),
            PeopleCount = 3,
            PeopleNeedingLocalPassword = 2,
        });

        var cut = RenderLoaded("linked");

        Assert.StartsWith("2 of them can only sign in with Tuvima ID", cut.Find("[data-tuvima-id-people-need-password]").TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void WhenThePlanIsActive_NoLocalPasswordNoteIsShown_EvenIfSomeoneHasOnlyTuvimaId()
    {
        _status = LinkedWith(new TuvimaIdPlanResponse { State = TuvimaIdPlanStates.Active, PeopleCount = 3, PeopleNeedingLocalPassword = 2 });

        var cut = RenderLoaded("linked");

        Assert.Empty(cut.FindAll("[data-tuvima-id-people-need-password]"));
    }

    [Fact]
    public void WhenLinkedAndTheClockIsOff_ShowsTheEnginesSentenceInAmber()
    {
        _status = Linked(message: "This computer's clock is off, so Tuvima ID can't check this server. Fix the date and time on this computer, then try again.");

        var cut = RenderLoaded("linked");

        Assert.StartsWith("This computer's clock is off", cut.Find("[data-tuvima-id-notice]").TextContent.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void WhenTheServerNeedsLinkingAgain_SaysSo_AndOffersToLinkAgain()
    {
        _status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.NeedsLinkAgain, ServerName = "Home", HasKey = false, Message = "This server needs to be linked again." };

        var cut = RenderLoaded("needs-link-again");

        Assert.Contains("This server needs to be linked again", cut.Find("[data-tuvima-id-notice]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Link again", cut.Find("[data-tuvima-id-start]").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-unlink]"));
    }

    [Fact]
    public void WhenLinkingWasStartedButTheCodeIsNotHere_OffersToStartAgain()
    {
        _status = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linking };

        var cut = RenderLoaded("linking-lost");

        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-linking-lost]"));
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-start]"));
    }

    [Fact]
    public async Task Unlink_AsksOnceInPlainWords_AndWhenConfirmedShowsNotLinked()
    {
        _status = Linked();
        _dialogs.Answer = true;
        var cut = RenderLoaded("linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlink]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='not-linked']")));
        Assert.Equal(1, _dialogs.Asked);
        Assert.Equal("Unlink from Tuvima ID?", _dialogs.LastTitle);
        Assert.Equal("This removes only the link to Tuvima ID. Local accounts keep working and nothing in your Library is deleted.", _dialogs.LastMessage);
    }

    [Fact]
    public async Task Unlink_WhenTheOwnerBacksOut_ChangesNothing()
    {
        _status = Linked();
        _dialogs.Answer = false;
        var cut = RenderLoaded("linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlink]").Click());

        Assert.Equal(1, _dialogs.Asked);
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linked']"));
        Assert.False(_unlinked);
    }

    [Fact]
    public async Task Unlink_WhenTuvimaIdCannotBeReached_KeepsTheLinkAndSaysNothingChanged()
    {
        _status = Linked();
        _dialogs.Answer = true;
        _unlink = new TuvimaIdUnlinkResponse { Outcome = TuvimaIdUnlinkOutcomes.Unreachable };
        var cut = RenderLoaded("linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlink]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-unlink-failed]")));
        Assert.Contains("nothing was changed", cut.Find("[data-tuvima-id-unlink-failed]").TextContent, StringComparison.Ordinal);
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linked']"));
    }

    [Fact]
    public async Task OnAPhone_UnlinkMovesToTheCardsMoreMenu_AndTheBodyHasNoUnlinkButton()
    {
        _status = Linked();
        var phone = Services.GetRequiredService<DeviceContextService>();
        await phone.InitialiseAsync(new DeviceContextSnapshot("mobile", "phone", true));

        var cut = RenderLoaded("linked");

        Assert.Empty(cut.FindAll("[data-tuvima-id-unlink]"));
        Assert.NotEmpty(cut.FindAll("button[aria-label='More actions for Tuvima ID']"));
    }

    [Fact]
    public void OnADesktop_ThereIsNoMoreMenu()
    {
        _status = Linked();

        var cut = RenderLoaded("linked");

        Assert.Empty(cut.FindAll("[aria-label='More actions for Tuvima ID']"));
    }

    [Fact]
    public void WhenSettingsAreLocked_ShowsAnUnlockPrompt_AsksTheEngineNothing_AndNeverSaysTuvimaIdCannotBeReached()
    {
        SetAdministrator(true, unlocked: false);

        var cut = Render<TuvimaIdCard>();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='locked']")));
        Assert.Equal("Unlock settings to manage Tuvima ID.", cut.Find("[data-tuvima-id-locked]").TextContent.Trim());
        Assert.NotEmpty(cut.FindAll("[data-tuvima-id-unlock]"));
        Assert.Empty(cut.FindAll("[data-tuvima-id-start]"));
        Assert.DoesNotContain("can't be reached", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(0, _statusReads);
    }

    [Fact]
    public async Task WhenSettingsAreLocked_UnlockingReadsTheLinkAndShowsTheCard()
    {
        SetAdministrator(true, unlocked: false);
        _access.PinIsRight = true;
        var cut = Render<TuvimaIdCard>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='locked']")));

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlock]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='not-linked']")));
        Assert.Equal(1, _access.Asked);
        Assert.Equal(1, _statusReads);
    }

    [Fact]
    public async Task LinkWithTuvimaId_WhenTheUnlockIsNotGiven_AsksNothingOfTheEngine()
    {
        _start = Started();
        var cut = RenderLoaded("not-linked");
        _session.ClearAdministratorActions();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='locked']")));
        _access.PinIsRight = false;

        // The card is locked, so the button is gone; the Engine is not asked either way.
        Assert.Empty(cut.FindAll("[data-tuvima-id-start]"));
        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlock]").Click());

        Assert.Equal(1, _access.Asked);
        Assert.Equal(0, _checks);
        Assert.Empty(cut.FindAll("[data-tuvima-id-code]"));
    }

    [Fact]
    public async Task WhenSettingsLockMidLink_TheCardPausesAndKeepsTheCode_ThenFinishesTheLinkAfterUnlock()
    {
        _start = Started();
        _statusAfterLinked = new TuvimaIdStatusResponse { State = TuvimaIdLinkStates.Linked, ServerName = "Home", HasKey = true, LinkedAt = DateTimeOffset.UtcNow };
        var cut = RenderLoaded("not-linked");
        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linking']")));

        SetAdministrator(true, unlocked: false);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='locked']")));
        Assert.Contains("your code is kept", cut.Find("[data-tuvima-id-locked]").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[data-tuvima-id-problem]"));
        await Task.Delay(30);
        var checksWhileLocked = _checks;
        await Task.Delay(30);
        Assert.Equal(checksWhileLocked, _checks);

        _polls.Enqueue(new TuvimaIdLinkPollResponse { Outcome = TuvimaIdPollOutcomes.Linked });
        SetAdministrator(true);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linked']")));
        Assert.Equal("Home", cut.Find("[data-tuvima-id-server-name]").TextContent.Trim());
    }

    [Fact]
    public async Task WhenSettingsLockMidLink_AndTheyAreUnlockedBeforeTheCodeRunsOut_TheSameCodeIsShownAgain()
    {
        _start = Started();
        _holdPollsWhenQueueIsEmpty = true;
        var cut = RenderLoaded("not-linked");
        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linking']")));

        SetAdministrator(true, unlocked: false);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='locked']")));
        SetAdministrator(true);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linking']")));
        Assert.Equal("KQ7M-4TXD", cut.Find("[data-tuvima-id-code]").TextContent.Trim());
    }

    [Fact]
    public async Task WhenAnotherAdministratorSignsIn_TheirCardDoesNotShowThePreviousCode_AndTheCheckStops()
    {
        _start = Started();
        _holdPollsWhenQueueIsEmpty = true;
        var cut = RenderLoaded("not-linked");
        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='linking']")));
        Assert.Equal(1, _statusReads);

        SetAdministrator(true, newPerson: true);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='not-linked']")));
        Assert.Empty(cut.FindAll("[data-tuvima-id-code]"));
        Assert.DoesNotContain("KQ7M-4TXD", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(2, _statusReads);
        var checksAtChange = _checks;
        await Task.Delay(30);
        Assert.Equal(checksAtChange, _checks);
    }

    [Fact]
    public async Task LinkWithTuvimaId_WhenTheEngineDoesNotAnswer_SaysLibraryCouldNotCheck_NotThatTuvimaIdIsUnreachable()
    {
        _start = null;
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='problem']")));
        Assert.Equal("Library couldn't check this right now. Try again.", cut.Find("[data-tuvima-id-problem]").TextContent.Trim());
    }

    [Fact]
    public async Task LinkWithTuvimaId_WhenTheEngineSaysTuvimaIdIsUnreachable_SaysTuvimaIdCannotBeReached()
    {
        _start = new TuvimaIdStartLinkResponse { Outcome = TuvimaIdStartOutcomes.Unreachable };
        var cut = RenderLoaded("not-linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-start]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='problem']")));
        Assert.Equal("Tuvima ID can't be reached right now. Your Library sign-in still works.", cut.Find("[data-tuvima-id-problem]").TextContent.Trim());
    }

    [Fact]
    public async Task Unlink_WhenTheReloadAfterwardsFails_SaysSoInsteadOfShowingLinked()
    {
        _status = Linked();
        _dialogs.Answer = true;
        _statusAfterUnlink = null;
        var cut = RenderLoaded("linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlink]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-view='unreachable']")));
        Assert.Empty(cut.FindAll("[data-tuvima-id-view='linked']"));
    }

    [Fact]
    public async Task Unlink_WhenTheEngineDoesNotAnswer_SaysLibraryCouldNotDoThat_NotThatTuvimaIdIsUnreachable()
    {
        _status = Linked();
        _dialogs.Answer = true;
        _unlink = null;
        var cut = RenderLoaded("linked");

        await cut.InvokeAsync(() => cut.Find("[data-tuvima-id-unlink]").Click());

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-tuvima-id-unlink-failed]")));
        Assert.StartsWith("Library couldn't do that right now", cut.Find("[data-tuvima-id-unlink-failed]").TextContent.Trim(), StringComparison.Ordinal);
    }

    private IRenderedComponent<TuvimaIdCard> RenderLoaded(string view)
    {
        var cut = Render<TuvimaIdCard>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll($"[data-tuvima-id-view='{view}']")));
        return cut;
    }

    private void SetAdministrator(bool administrator, bool unlocked = true, bool newPerson = false)
    {
        if (newPerson)
        {
            _account = Guid.NewGuid();
            _profile = Guid.NewGuid();
        }

        _session.Set("session", _account, _profile, _sessionId,
            new DashboardAuthorityResponse(_account, _profile, true, true, 1, 1, administrator, administrator && unlocked, null, 1, [],
                administrator ? ["settings.administration"] : [], []));
    }

    private readonly Guid _sessionId = Guid.NewGuid();

    private static TuvimaIdStatusResponse Linked(string? message = null) => new()
    {
        State = TuvimaIdLinkStates.Linked,
        ServerName = "Home",
        HasKey = true,
        LinkedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        Message = message,
    };

    private static TuvimaIdStartLinkResponse Started() => new()
    {
        Outcome = TuvimaIdStartOutcomes.Started,
        UserCode = "KQ7M-4TXD",
        VerificationUri = "https://id.example.test/link",
        VerificationUriComplete = Address,
        ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
        IntervalSeconds = 5,
    };

    /// <summary>Stands in for the settings PIN prompt: counts how often it was asked, and unlocks when the test says the PIN was right.</summary>
    private sealed class SpyAccess(TuvimaIdCardTests test) : IAdministratorSurfaceAccessService
    {
        public int Asked { get; private set; }
        public bool PinIsRight { get; set; }

        public Task<bool> EnsureUnlockedAsync(CancellationToken ct = default)
        {
            Asked++;
            if (test._session.Authority?.AdministratorSurfaceUnlocked == true)
            {
                return Task.FromResult(true);
            }

            if (PinIsRight)
            {
                test.SetAdministrator(true);
            }

            return Task.FromResult(PinIsRight);
        }
    }

    private sealed class SpyDialogs : IAppDialogService
    {
        public bool Answer { get; set; }
        public int Asked { get; private set; }
        public string? LastTitle { get; private set; }
        public string? LastMessage { get; private set; }

        public Task<IAppDialogReference> ShowAsync<TComponent>(string? title = null, AppDialogParameters? parameters = null, AppDialogOptions? options = null) where TComponent : IComponent =>
            Task.FromResult<IAppDialogReference>(null!);

        public Task<IAppDialogReference> ShowAsync<TComponent>(string? title, AppDialogOptions options) where TComponent : IComponent => ShowAsync<TComponent>(title, null, options);

        public Task<bool?> ShowMessageBoxAsync(string? title, string message, string yesText = "OK", string? noText = null, string? cancelText = null, AppDialogOptions? options = null)
        {
            Asked++;
            LastTitle = title;
            LastMessage = message;
            return Task.FromResult<bool?>(Answer);
        }

        public Task<bool?> ShowMessageBoxAsync(string? title, MarkupString message, string yesText = "OK", string? noText = null, string? cancelText = null, AppDialogOptions? options = null) =>
            ShowMessageBoxAsync(title, message.Value, yesText, noText, cancelText, options);
    }
}
