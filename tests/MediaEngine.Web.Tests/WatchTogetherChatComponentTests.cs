using Bunit;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Components.Player;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.WatchTogether;
using MediaEngine.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// What a person sees of Watch Together chat inside the strip (watch-together spec v4, WT-WP9 and WT-WP12): the Chat button only when the server can
/// offer it, the panel's states (first-use card, empty room, unavailable, full, off, paused), the quiet notes only when a limit is hit, the message
/// menu with report, the owner's remove and Undo, and the phone sheet. The room's list itself is drawn by the browser, so it is empty here and no
/// chat text is ever in the page this component renders.
/// </summary>
public sealed class WatchTogetherChatComponentTests : AsyncBunitContext
{
    private const string Module = "./js/watch-together-chat.js";
    private static readonly Guid Me = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private static readonly Guid Maya = Guid.Parse("00000000-0000-0000-0000-0000000000bb");
    private static readonly Guid Asset = Guid.Parse("00000000-0000-0000-0000-000000000a01");
    private static readonly Guid Work = Guid.Parse("00000000-0000-0000-0000-000000000b01");
    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-00000000c001");

    private readonly FakeLive _live = new();
    private readonly SessionWatchTogetherChatNoticeStore _notices = new();
    private readonly List<Guid> _removed = [];
    private readonly List<Guid> _undone = [];
    private WatchTogetherChatStatusDto _status = new() { SessionId = RoomId, Available = true, On = true, Heading = "Faruqi Library" };
    private WatchTogetherOutcome<WatchTogetherChatStatusDto>? _switchAnswer;
    private WatchTogetherState _together = default!;
    private WatchTogetherChatState _chat = default!;
    private BunitJSModuleInterop _module = default!;

    private async Task WireAsync(bool administrator = false, bool agreed = true)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _module = JSInterop.SetupModule(Module);
        _module.Mode = JSRuntimeMode.Loose;
        Services.AddLogging();
        Services.AddSingleton(TestSessions.For(kids: false, administrator: administrator));
        var api = EngineApiClientStub.Create(stub =>
        {
            stub.SetHandler(nameof(IEngineApiClient.StartWatchTogetherAsync), _ =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherStartResultDto>.Ok(new() { Session = Room() })));
            stub.SetHandler(nameof(IEngineApiClient.LeaveWatchTogetherAsync), _ => Task.FromResult(WatchTogetherOutcome<bool>.Ok(true)));
            stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherChatStatusAsync), _ =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherChatStatusDto>.Ok(_status)));
            stub.SetHandler(nameof(IEngineApiClient.SetWatchTogetherChatAsync), args =>
                Task.FromResult(_switchAnswer ?? WatchTogetherOutcome<WatchTogetherChatStatusDto>.Ok(_status with { On = (bool)args![1]! })));
            stub.SetHandler(nameof(IEngineApiClient.RemoveWatchTogetherChatPersonAsync), args =>
            {
                _removed.Add((Guid)args![0]!);
                return Task.FromResult(WatchTogetherOutcome<bool>.Ok(true));
            });
            stub.SetHandler(nameof(IEngineApiClient.UndoRemoveWatchTogetherChatPersonAsync), args =>
            {
                _undone.Add((Guid)args![0]!);
                return Task.FromResult(WatchTogetherOutcome<bool>.Ok(true));
            });
        });
        _together = new WatchTogetherState(api, _live, new FixedProfile(Me), new ManualClock());
        _chat = new WatchTogetherChatState(api, _together, _notices);
        Services.AddSingleton(api);
        Services.AddSingleton(_together);
        Services.AddSingleton(_chat);

        if (agreed)
        {
            await _notices.MarkFirstUseSeenAsync(Me);
        }

        await _together.StartAsync(Asset, Work, hostOnlyControl: false, []);
        await _chat.RefreshAsync();
    }

    private static WatchTogetherSessionDto Room() => new()
    {
        SessionId = RoomId,
        AssetId = Asset,
        WorkId = Work,
        Version = 1,
        Members =
        [
            new() { ProfileId = Me, DisplayName = "Me", IsHost = true },
            new() { ProfileId = Maya, DisplayName = "Maya" },
        ],
    };

    [Fact]
    public async Task TheStrip_OffersNoChatButton_WhenTheServerCannotOfferChat()
    {
        await WireAsync();
        _status = new() { SessionId = RoomId, Available = false, Reason = WatchTogetherChatReasons.Unavailable };
        await _chat.RefreshAsync();

        var cut = Render<WatchTogetherStrip>();

        Assert.Empty(cut.FindAll("[data-watch-together-chat-toggle]"));
        Assert.Empty(cut.FindAll("[data-watch-together-chat]"));
        Assert.NotNull(cut.Find("[data-watch-together-leave]"));
    }

    [Fact]
    public async Task TheStrip_OffersAChatButton_ThatOpensAndClosesThePanel()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();

        Assert.Contains("wtc--closed", cut.Find("[data-watch-together-chat]").ClassName);
        cut.Find("[data-watch-together-chat-toggle]").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("wtc--closed", cut.Find("[data-watch-together-chat]").ClassName));
        cut.Find("[data-watch-together-chat-close]").Click();
        cut.WaitForAssertion(() => Assert.Contains("wtc--closed", cut.Find("[data-watch-together-chat]").ClassName));
    }

    [Fact]
    public async Task ThePanelHeading_IsTheServersOwnNameFromTheRoom()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();

        _chat.ApplyClientEvent("joined", "Faruqi Library", 2);

        cut.WaitForAssertion(() => Assert.Equal("Faruqi Library", cut.Find("[data-watch-together-chat-heading]").TextContent.Trim()));
        Assert.Equal("2", cut.Find("[data-watch-together-chat-count]").TextContent.Trim());
    }

    [Fact]
    public async Task TheFirstUseCard_ShowsEveryPointOnce_AndNoRoomStartsUntilThePersonAgrees()
    {
        await WireAsync(agreed: false);
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();

        var card = cut.WaitForElement("[data-watch-together-chat-first-use]");

        foreach (var point in SessionWatchTogetherChatNoticeStore.CardPoints)
        {
            Assert.Contains(point, card.TextContent);
        }

        Assert.Contains(WatchTogetherChatWording.OfferLine, card.TextContent);
        Assert.DoesNotContain(_module.Invocations, call => call.Identifier == "start");

        cut.Find("[data-watch-together-chat-accept]").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-together-chat-first-use]")));
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));
    }

    [Fact]
    public async Task NotNowOnTheFirstUseCard_ClosesThePanelAndStartsNothing()
    {
        await WireAsync(agreed: false);
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForElement("[data-watch-together-chat-first-use]");

        cut.Find("[data-watch-together-chat-decline]").Click();

        cut.WaitForAssertion(() => Assert.Contains("wtc--closed", cut.Find("[data-watch-together-chat]").ClassName));
        Assert.False(_chat.FirstUseAccepted);
        Assert.DoesNotContain(_module.Invocations, call => call.Identifier == "start");
    }

    [Fact]
    public async Task AnOpenedPanelOnAnAgreedProfile_StartsTheBrowsersRoomWithAnEmptyListAndNoHistory()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();

        _chat.OpenPanel();

        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));
        Assert.Empty(cut.Find("[data-wtc-list]").Children);
        Assert.NotNull(cut.Find("[data-wtc-input-mount]"));
        Assert.True(_chat.Started);
    }

    [Fact]
    public async Task TheComposerAndTheReportNote_AreMadeByTheBrowser_SoTypedTextIsNeverWiredToTheServer()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForElement("[data-wtc-input-mount]");

        // The page holds empty mounts; the browser's chat client makes the boxes. No text box of the page's own exists to read.
        Assert.Empty(cut.Find("[data-wtc-input-mount]").Children);
        Assert.Empty(cut.Find("[data-wtc-note-mount]").Children);
        Assert.Empty(cut.FindAll("textarea"));
        Assert.Empty(cut.FindAll("input[type='text']"));
        Assert.NotNull(cut.Find("[data-wtc-send]"));
    }

    [Fact]
    public async Task ThePanel_OffersTheFourReactionsAsWordedButtons_AndPressingOneTellsTheBrowser()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));

        Assert.Equal(["Laugh", "Wow", "Heart", "Sad"], cut.FindAll("[data-watch-together-chat-react]").Select(button => button.TextContent.Trim()));
        cut.Find("[data-watch-together-chat-react='heart']").Click();

        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "react" && (string?)call.Arguments[0] == "heart"));
    }

    [Fact]
    public async Task WhenChatIsUnavailable_ThePanelSaysSo_OffersTryAgain_AndLeavesPlaybackAlone()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));

        _chat.ApplyClientEvent("unavailable", "try_later", 0);

        cut.WaitForAssertion(() => Assert.Equal("Chat is unavailable", cut.Find("[data-watch-together-chat-note]").TextContent.Replace("Try again", string.Empty).Replace("Close note", string.Empty).Trim()));
        Assert.NotNull(cut.Find("[data-watch-together-chat-retry]"));
        Assert.NotNull(_together.Session);
        Assert.NotNull(cut.Find("[data-watch-together-leave]"));
    }

    [Fact]
    public async Task TryAgain_StartsTheBrowsersRoomAgainWithoutLeavingWatching()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));
        _chat.ApplyClientEvent("unavailable", "try_later", 0);
        cut.WaitForElement("[data-watch-together-chat-retry]");

        cut.Find("[data-watch-together-chat-retry]").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, _module.Invocations.Count(call => call.Identifier == "start")));
        Assert.Empty(cut.FindAll("[data-watch-together-chat-retry]"));
    }

    [Fact]
    public async Task AFullRoom_ShowsTheTwentyFiveSeatsNote_AndNoTryAgain()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();

        _chat.ApplyClientEvent("unavailable", "full", 0);

        cut.WaitForAssertion(() => Assert.Contains("25 seats", cut.Find("[data-watch-together-chat-note]").TextContent));
        Assert.Empty(cut.FindAll("[data-watch-together-chat-retry]"));
    }

    [Fact]
    public async Task TheCapNotes_AreAbsentUntilALimitIsHit()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));

        Assert.Empty(cut.FindAll("[data-watch-together-chat-note]"));
        Assert.DoesNotContain("500 characters", cut.Markup);
        Assert.DoesNotContain("25 seats", cut.Markup);
        Assert.DoesNotContain("3 chat rooms", cut.Markup);

        _chat.ApplyClientEvent("chars", null, 0);
        cut.WaitForAssertion(() => Assert.Contains("500 characters", cut.Find("[data-watch-together-chat-note]").TextContent));
    }

    [Fact]
    public async Task TheThreeRoomsNote_ShowsWhenTurningChatOnIsRefusedForTheLimit()
    {
        await WireAsync();
        _status = new() { SessionId = RoomId, Available = true, On = false };
        _switchAnswer = WatchTogetherOutcome<WatchTogetherChatStatusDto>.Refused(WatchTogetherChatErrors.RoomLimit, "full");
        await _chat.RefreshAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForElement("input[role='switch']");

        cut.Find("input[role='switch']").Change(true);

        cut.WaitForAssertion(() => Assert.Contains("3 chat rooms", cut.Find("[data-watch-together-chat-note]").TextContent));
        Assert.DoesNotContain(_module.Invocations, call => call.Identifier == "start");
    }

    [Fact]
    public async Task WhenChatIsOffForTheSession_ThePanelSaysSo_AndAnyMemberCanTurnItOn()
    {
        await WireAsync();
        _status = new() { SessionId = RoomId, Available = true, On = false };
        await _chat.RefreshAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();

        Assert.NotNull(cut.WaitForElement("[data-watch-together-chat-off]"));
        Assert.Contains("wtc__room--hidden", cut.Find("[data-watch-together-chat-room]").ClassName);

        cut.Find("input[role='switch']").Change(true);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-together-chat-off]")));
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));
    }

    [Fact]
    public async Task AProfileNotSignedInWithTuvimaId_SeesNoChatAtAll_NoButton_NoPanel_NoCard_NoSentence_AndNoRoomStarts()
    {
        // Spec v5 D36: the Engine says "hidden" and the Dashboard draws nothing about chat.
        await WireAsync(agreed: false);
        _status = new() { SessionId = RoomId, Available = false, On = false, Reason = WatchTogetherChatReasons.Hidden };
        await _chat.RefreshAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();

        Assert.Empty(cut.FindAll("[data-watch-together-chat-toggle]"));
        Assert.Empty(cut.FindAll("[data-watch-together-chat]"));
        Assert.Empty(cut.FindAll("[data-watch-together-chat-first-use]"));
        Assert.Empty(cut.FindAll("[data-watch-together-chat-lapse]"));
        Assert.DoesNotContain("Tuvima ID", cut.Markup);
        Assert.DoesNotContain(_module.Invocations, call => call.Identifier == "start");
    }

    [Fact]
    public async Task APassThatEndsMidFilm_ShowsOneQuietLine_AndLeavesPlaybackAlone()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        _chat.SetPassStatus(hasPass: true);
        Assert.Empty(cut.FindAll("[data-watch-together-chat-pass-ended]"));

        _chat.SetPassStatus(hasPass: false);

        Assert.Equal("Sign in again to keep chatting", cut.WaitForElement("[data-watch-together-chat-pass-ended]").TextContent.Trim());
        Assert.NotNull(_together.Session);
    }

    [Fact]
    public async Task WhenThePlanLapses_TheChatControlsDisappearAndAQuietCardTakesTheirPlace_WhilePlaybackCarriesOn()
    {
        await WireAsync();
        _status = new() { SessionId = RoomId, Available = false, Reason = WatchTogetherChatReasons.NotInPlan };
        await _chat.RefreshAsync();

        var cut = Render<WatchTogetherStrip>();

        Assert.Equal("Chat is paused", cut.Find("[data-watch-together-chat-lapse] h2").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-watch-together-chat-toggle]"));
        Assert.Empty(cut.FindAll("[data-wtc-input-mount]"));
        Assert.NotNull(cut.Find("[data-watch-together-strip]"));
    }

    [Fact]
    public async Task OnAPhone_ThePanelIsABottomSheet()
    {
        await WireAsync();
        var phone = Render<WatchTogetherStrip>(parameters => parameters.Add(strip => strip.BelowHeader, true));
        var desktop = Render<WatchTogetherStrip>();

        Assert.Contains("wtc--sheet", phone.Find("[data-watch-together-chat]").ClassName);
        Assert.DoesNotContain("wtc--sheet", desktop.Find("[data-watch-together-chat]").ClassName);
    }

    [Fact]
    public async Task AMessagesMenu_OffersMuteBlockAndReport_AndNamesThePersonNotTheWords()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));

        _chat.OpenMenu("m1", "seat-maya", "Maya");

        var menu = cut.WaitForElement("[data-watch-together-chat-menu]");
        Assert.Contains("Maya", menu.TextContent);
        Assert.Equal("Mute", cut.Find("[data-watch-together-chat-mute]").TextContent.Trim());
        Assert.Equal("Block", cut.Find("[data-watch-together-chat-block]").TextContent.Trim());
        Assert.Equal("Report", cut.Find("[data-watch-together-chat-report]").TextContent.Trim());

        cut.Find("[data-watch-together-chat-mute]").Click();

        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "mute" && (string?)call.Arguments[0] == "seat-maya"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-together-chat-menu]")));
        _chat.OpenMenu("m2", "seat-maya", "Maya");
        Assert.Equal("Unmute", cut.WaitForElement("[data-watch-together-chat-mute]").TextContent.Trim());
    }

    [Fact]
    public async Task Reporting_NeedsOneOfTheFourReasons_AndTheBrowserReadsTheNoteBox()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));
        _chat.OpenMenu("m1", "seat-maya", "Maya");
        cut.WaitForElement("[data-watch-together-chat-report]").Click();

        var reasons = cut.WaitForElements("[data-watch-together-chat-reason]");
        Assert.Equal(4, reasons.Count);
        Assert.True(cut.Find("[data-watch-together-chat-report-send]").HasAttribute("disabled"));
        Assert.Empty(cut.Find("[data-wtc-note-mount]").Children);
        Assert.DoesNotContain("wtc__note-mount--hidden", cut.Find("[data-wtc-note-mount]").ClassName);

        cut.Find("[data-watch-together-chat-reason='illegal_content']").Click();
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-watch-together-chat-report-send]").HasAttribute("disabled")));
        cut.Find("[data-watch-together-chat-report-send]").Click();

        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call =>
            call.Identifier == "report" && (string?)call.Arguments[0] == "m1" && (string?)call.Arguments[1] == "illegal_content" && call.Arguments.Count == 2));
    }

    [Fact]
    public async Task ForAnAdministrator_EachOtherMemberRowHasRemoveFromChat_ThenUndo()
    {
        await WireAsync(administrator: true);
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();

        var remove = cut.WaitForElement($"[data-watch-together-chat-remove='{Maya}']");
        Assert.Equal("Remove from chat", remove.TextContent.Trim());
        Assert.Empty(cut.FindAll($"[data-watch-together-chat-remove='{Me}']"));

        remove.Click();

        cut.WaitForAssertion(() => Assert.Equal("Undo", cut.Find($"[data-watch-together-chat-remove='{Maya}']").TextContent.Trim()));
        Assert.Equal([Maya], _removed);
        cut.Find($"[data-watch-together-chat-remove='{Maya}']").Click();
        cut.WaitForAssertion(() => Assert.Equal("Remove from chat", cut.Find($"[data-watch-together-chat-remove='{Maya}']").TextContent.Trim()));
        Assert.Equal([Maya], _undone);
    }

    [Fact]
    public async Task ForAnAdultWhoIsNotAnAdministrator_TheRemoveButtonsAreNotThere()
    {
        await WireAsync(administrator: false);
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForElement("[data-wtc-list]");

        Assert.Empty(cut.FindAll("[data-watch-together-chat-people]"));
        Assert.Empty(cut.FindAll("[data-watch-together-chat-remove]"));
    }

    [Fact]
    public async Task WhenTheSessionEnds_ThePanelGoesAndTheBrowsersRoomIsLeft()
    {
        await WireAsync();
        var cut = Render<WatchTogetherStrip>();
        _chat.OpenPanel();
        cut.WaitForAssertion(() => Assert.Contains(_module.Invocations, call => call.Identifier == "start"));

        await _together.LeaveAsync();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-together-chat]")));
        Assert.Contains(_module.Invocations, call => call.Identifier == "leave");
    }
}
