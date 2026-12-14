using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.WatchTogether;
using MediaEngine.Web.Tests.Support;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard's picture of Watch Together chat: whether it is offered, the first-use choice kept once for each profile, the seat ticket the browser
/// asks for, the quiet notes for each limit and refusal, and the owner's removal and Undo. The Engine and the browser's client are hand-written
/// stand-ins. Chat text appears nowhere here: the browser draws the list.
/// </summary>
public sealed class WatchTogetherChatStateTests
{
    private static readonly Guid Me = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private static readonly Guid Maya = Guid.Parse("00000000-0000-0000-0000-0000000000bb");
    private static readonly Guid Asset = Guid.Parse("00000000-0000-0000-0000-000000000a01");
    private static readonly Guid Work = Guid.Parse("00000000-0000-0000-0000-000000000b01");
    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-00000000c001");

    private sealed class Harness
    {
        public WatchTogetherChatStatusDto Status { get; set; } = new() { SessionId = RoomId, Available = true, On = true, Heading = "Faruqi Library" };
        public bool StatusUnreachable { get; set; }
        public WatchTogetherOutcome<WatchTogetherChatStatusDto>? SwitchAnswer { get; set; }
        public WatchTogetherOutcome<WatchTogetherChatSeatDto>? SeatAnswer { get; set; }
        public List<bool> Switches { get; } = [];
        public List<Guid> Removed { get; } = [];
        public List<Guid> Undone { get; } = [];
        public int SeatRequests { get; private set; }
        public int StatusReads { get; private set; }
        public FakeLive Live { get; } = new();
        public SessionWatchTogetherChatNoticeStore Notices { get; } = new();
        public WatchTogetherState Together { get; private set; } = default!;
        public WatchTogetherChatState Chat { get; private set; } = default!;
        public EngineApiClientStub Stub { get; private set; } = default!;

        public Harness()
        {
            var api = EngineApiClientStub.Create(stub =>
            {
                Stub = stub;
                stub.SetHandler(nameof(IEngineApiClient.StartWatchTogetherAsync), _ =>
                    Task.FromResult(WatchTogetherOutcome<WatchTogetherStartResultDto>.Ok(new() { Session = Room() })));
                stub.SetHandler(nameof(IEngineApiClient.LeaveWatchTogetherAsync), _ => Task.FromResult(WatchTogetherOutcome<bool>.Ok(true)));
                stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherChatStatusAsync), _ =>
                {
                    StatusReads++;
                    return Task.FromResult(StatusUnreachable
                        ? WatchTogetherOutcome<WatchTogetherChatStatusDto>.Down()
                        : WatchTogetherOutcome<WatchTogetherChatStatusDto>.Ok(Status));
                });
                stub.SetHandler(nameof(IEngineApiClient.SetWatchTogetherChatAsync), args =>
                {
                    var on = (bool)args![1]!;
                    Switches.Add(on);
                    return Task.FromResult(SwitchAnswer ?? WatchTogetherOutcome<WatchTogetherChatStatusDto>.Ok(Status with { On = on }));
                });
                stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherChatSeatAsync), _ =>
                {
                    SeatRequests++;
                    return Task.FromResult(SeatAnswer ?? WatchTogetherOutcome<WatchTogetherChatSeatDto>.Ok(new()
                    {
                        Ticket = $"ticket-{SeatRequests}",
                        Address = "wss://social.example/v1/rooms",
                        Heading = "Faruqi Library",
                        Seat = "seat-me",
                    }));
                });
                stub.SetHandler(nameof(IEngineApiClient.RemoveWatchTogetherChatPersonAsync), args =>
                {
                    Removed.Add((Guid)args![0]!);
                    return Task.FromResult(WatchTogetherOutcome<bool>.Ok(true));
                });
                stub.SetHandler(nameof(IEngineApiClient.UndoRemoveWatchTogetherChatPersonAsync), args =>
                {
                    Undone.Add((Guid)args![0]!);
                    return Task.FromResult(WatchTogetherOutcome<bool>.Ok(true));
                });
            });
            Together = new WatchTogetherState(api, Live, new FixedProfile(Me), new ManualClock());
            Chat = new WatchTogetherChatState(api, Together, Notices);
        }

        public async Task InRoomAsync()
        {
            await Together.StartAsync(Asset, Work, hostOnlyControl: false, []);
            await Chat.RefreshAsync();
        }

        public async Task InRoomAndAgreedAsync()
        {
            await InRoomAsync();
            await Chat.AcceptFirstUseAsync();
        }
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
    public async Task StartingARoom_AsksTheEngineWhetherChatIsAvailable_AndOffersItWhenItIs()
    {
        var harness = new Harness();

        await harness.InRoomAsync();

        Assert.True(harness.Chat.CanChat);
        Assert.True(harness.Chat.IsOn);
        Assert.Equal("Faruqi Library", harness.Chat.Heading);
        Assert.Contains(nameof(IEngineApiClient.GetWatchTogetherChatStatusAsync), harness.Stub.Calls);
    }

    [Fact]
    public async Task WhenTheEngineCannotBeAskedOrChatIsNotInThePlan_NothingIsOffered_AndTheHeadingFallsBackToChat()
    {
        var down = new Harness { StatusUnreachable = true };
        await down.InRoomAsync();
        Assert.False(down.Chat.CanChat);
        Assert.Equal("Chat", down.Chat.Heading);

        var noPlan = new Harness { Status = new() { SessionId = RoomId, Available = false, Reason = WatchTogetherChatReasons.NotInPlan } };
        await noPlan.InRoomAsync();
        Assert.False(noPlan.Chat.CanChat);
        Assert.False(noPlan.Chat.ShowLapseCard, "a person who never chatted is told nothing");
    }

    [Fact]
    public async Task WhenThePlanLapsesAfterAPersonHasAgreedToChat_TheLapseCardShowsAndChatControlsGo()
    {
        var harness = new Harness { Status = new() { SessionId = RoomId, Available = false, Reason = WatchTogetherChatReasons.NotInPlan } };
        await harness.InRoomAndAgreedAsync();

        Assert.True(harness.Chat.ShowLapseCard);
        Assert.False(harness.Chat.CanChat);
        Assert.NotNull(harness.Together.Session);
    }

    [Fact]
    public async Task TheFirstUseCard_IsAskedOncePerProfile_AndAnotherDeviceOfTheSameProfileDoesNotAskAgain()
    {
        var harness = new Harness();
        await harness.InRoomAsync();
        Assert.False(harness.Chat.FirstUseAccepted);

        await harness.Chat.AcceptFirstUseAsync();
        Assert.True(harness.Chat.FirstUseAccepted);

        var laterChat = new WatchTogetherChatState(
            EngineApiClientStub.Create(stub => stub.SetHandler(nameof(IEngineApiClient.GetWatchTogetherChatStatusAsync), _ =>
                Task.FromResult(WatchTogetherOutcome<WatchTogetherChatStatusDto>.Ok(harness.Status)))),
            harness.Together,
            harness.Notices);
        await laterChat.RefreshAsync();
        Assert.True(laterChat.FirstUseAccepted);
    }

    [Fact]
    public async Task ASeatIsRefusedUntilTheFirstUseCardIsAccepted_ThenTheBrowserGetsAFreshTicketEachTime()
    {
        var harness = new Harness();
        await harness.InRoomAsync();

        var before = await harness.Chat.RequestSeatAsync();
        Assert.False(before.Ok);
        Assert.Equal(0, harness.SeatRequests);

        await harness.Chat.AcceptFirstUseAsync();
        var first = await harness.Chat.RequestSeatAsync();
        var second = await harness.Chat.RequestSeatAsync();

        Assert.True(first.Ok);
        Assert.Equal("ticket-1", first.Ticket);
        Assert.Equal("ticket-2", second.Ticket);
        Assert.Equal("wss://social.example/v1/rooms", first.Address);
        Assert.Equal("seat-me", first.Seat);
    }

    [Theory]
    [InlineData(WatchTogetherChatErrors.Hidden)]
    [InlineData(WatchTogetherChatErrors.ChatOff)]
    [InlineData(WatchTogetherChatErrors.Unavailable)]
    public async Task ARefusedSeat_AnswersTheCodeAndNeverATicket(string code)
    {
        var harness = new Harness
        {
            SeatAnswer = WatchTogetherOutcome<WatchTogetherChatSeatDto>.Refused(code, "no"),
        };
        await harness.InRoomAndAgreedAsync();

        var seat = await harness.Chat.RequestSeatAsync();

        Assert.False(seat.Ok);
        Assert.Equal(code, seat.Code);
        Assert.Null(seat.Ticket);
    }

    [Fact]
    public async Task AnEngineThatCannotBeReachedForASeat_IsTheChatUnavailableCode()
    {
        var harness = new Harness { SeatAnswer = WatchTogetherOutcome<WatchTogetherChatSeatDto>.Down() };
        await harness.InRoomAndAgreedAsync();

        var seat = await harness.Chat.RequestSeatAsync();

        Assert.Equal(WatchTogetherChatErrors.Unavailable, seat.Code);
    }

    [Fact]
    public async Task JoiningTheRoom_TakesTheServerNameFromTheRoomAndCountsWhoIsHere()
    {
        var harness = new Harness { Status = new() { SessionId = RoomId, Available = true, On = true, Heading = "Old name" } };
        await harness.InRoomAndAgreedAsync();

        harness.Chat.ApplyClientEvent("joined", "Faruqi Library", 3);
        harness.Chat.ApplyClientEvent("presence", null, 4);

        Assert.Equal(WatchTogetherChatPhase.Joined, harness.Chat.Phase);
        Assert.Equal("Faruqi Library", harness.Chat.Heading);
        Assert.Equal(4, harness.Chat.PeopleHere);
        Assert.Null(harness.Chat.Note);
    }

    [Fact]
    public async Task AFullRoom_IsAQuietNoteAboutTwentyFiveSeats_AndIsNotRetried()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        harness.Chat.ApplyClientEvent("unavailable", "full", 0);

        Assert.Equal(WatchTogetherChatPhase.Stopped, harness.Chat.Phase);
        Assert.Contains("25 seats", harness.Chat.Note);
        Assert.False(harness.Chat.CanRetry);
    }

    [Theory]
    [InlineData("server_off", false)]
    [InlineData("not_allowed", false)]
    [InlineData("try_later", true)]
    public async Task AnUnavailableAnswer_OffersTryAgainOnlyWhenAskingAgainCouldHelp(string reason, bool canRetry)
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        harness.Chat.ApplyClientEvent("unavailable", reason, 0);

        Assert.Equal(canRetry, harness.Chat.CanRetry);
        Assert.False(string.IsNullOrWhiteSpace(harness.Chat.Note));
    }

    [Fact]
    public async Task TheFiveHundredCharacterNote_ShowsOnlyWhenTheLimitIsReached()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();
        Assert.Null(harness.Chat.Note);

        harness.Chat.ApplyClientEvent("chars", null, 0);

        Assert.Contains("500 characters", harness.Chat.Note);
    }

    [Fact]
    public async Task ARoomLimitRefusalWhenTurningChatOn_IsTheThreeRoomsNote_AndPlaybackIsUntouched()
    {
        var harness = new Harness
        {
            Status = new() { SessionId = RoomId, Available = true, On = false },
            SwitchAnswer = WatchTogetherOutcome<WatchTogetherChatStatusDto>.Refused(WatchTogetherChatErrors.RoomLimit, "full"),
        };
        await harness.InRoomAsync();

        await harness.Chat.SetChatAsync(true);

        Assert.Contains("3 chat rooms", harness.Chat.Note);
        Assert.False(harness.Chat.IsOn);
        Assert.NotNull(harness.Together.Session);
    }

    [Fact]
    public async Task AnUnreachableEngineWhenTurningChatOn_IsChatIsUnavailable()
    {
        var harness = new Harness { SwitchAnswer = WatchTogetherOutcome<WatchTogetherChatStatusDto>.Down() };
        await harness.InRoomAsync();

        await harness.Chat.SetChatAsync(true);

        Assert.Equal("Chat is unavailable", harness.Chat.Note);
    }

    [Fact]
    public async Task TurningChatOff_LeavesTheRoomAndTurningItOnAgainStartsFresh()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();
        harness.Chat.MarkStarted();
        harness.Chat.ApplyClientEvent("joined", "Faruqi Library", 2);

        await harness.Chat.SetChatAsync(false);

        Assert.False(harness.Chat.IsOn);
        Assert.False(harness.Chat.Started);
        Assert.Equal(0, harness.Chat.PeopleHere);
        Assert.Equal([false], harness.Switches);
    }

    [Theory]
    [InlineData("removed", "You were removed from chat.")]
    [InlineData("closed", "The chat room has closed.")]
    public async Task BeingRemovedOrTheRoomClosing_IsAQuietNoteWithNoRetry(string kind, string note)
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        harness.Chat.ApplyClientEvent(kind, null, 0);

        Assert.Equal(note, harness.Chat.Note);
        Assert.False(harness.Chat.CanRetry);
    }

    [Fact]
    public async Task ASeatStoppedBecauseChatIsHidden_NeverMentionsTuvimaId()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        harness.Chat.ApplyClientEvent("stopped", WatchTogetherChatErrors.Hidden, 0);

        Assert.DoesNotContain("Tuvima ID", harness.Chat.Note);
    }

    [Fact]
    public async Task AClosedRoomDiscardsTheCurrentMessageMenuAndPresence()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();
        harness.Chat.OpenMenu("m1", "seat-maya", "Maya");
        harness.Chat.ApplyClientEvent("presence", null, 2);
        harness.Chat.ApplyClientEvent("closed", null, 0);

        Assert.Equal(WatchTogetherChatWording.Closed, harness.Chat.Note);
        Assert.Null(harness.Chat.Menu);
        Assert.Equal(0, harness.Chat.PeopleHere);
    }

    [Fact]
    public async Task AMessageWhileThePanelIsClosed_ShowsTheUnreadDot_AndOpeningClearsIt()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        harness.Chat.ApplyClientEvent("unread", null, 0);
        Assert.True(harness.Chat.Unread);

        harness.Chat.OpenPanel();
        Assert.False(harness.Chat.Unread);
        harness.Chat.ApplyClientEvent("unread", null, 0);
        Assert.False(harness.Chat.Unread, "a message in an open panel is not unread");
    }

    [Fact]
    public async Task MutingAndBlocking_AreRememberedSoTheMenuOffersTheOpposite()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        harness.Chat.RecordHidden("seat-maya", muteOrBlock: true, on: true);
        harness.Chat.RecordHidden("seat-maya", muteOrBlock: false, on: true);
        Assert.True(harness.Chat.IsMuted("seat-maya"));
        Assert.True(harness.Chat.IsBlocked("seat-maya"));

        harness.Chat.RecordHidden("seat-maya", muteOrBlock: true, on: false);
        Assert.False(harness.Chat.IsMuted("seat-maya"));
        Assert.True(harness.Chat.IsBlocked("seat-maya"));
    }

    [Fact]
    public async Task TheOwnersRemoval_GoesByProfile_AndUndoLetsThemBack()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        await harness.Chat.SetRemovedAsync(Maya, removed: true);
        Assert.True(harness.Chat.IsRemoved(Maya));
        Assert.Equal([Maya], harness.Removed);

        await harness.Chat.SetRemovedAsync(Maya, removed: false);
        Assert.False(harness.Chat.IsRemoved(Maya));
        Assert.Equal([Maya], harness.Undone);
    }

    [Fact]
    public async Task ARemovalForSomeoneWithNoTuvimaId_ShowsTheEnginesOwnSentence()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();
        harness.Stub.SetHandler(nameof(IEngineApiClient.RemoveWatchTogetherChatPersonAsync), _ =>
            Task.FromResult(WatchTogetherOutcome<bool>.Refused(WatchTogetherRefusals.NotFound, "That person is not in chat.")));

        await harness.Chat.SetRemovedAsync(Maya, removed: true);

        Assert.False(harness.Chat.IsRemoved(Maya));
        Assert.Equal("That person is not in chat.", harness.Chat.Note);
    }

    [Fact]
    public async Task WhenTheSessionEnds_EverythingAboutTheRoomIsForgotten()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();
        harness.Chat.OpenPanel();
        harness.Chat.MarkStarted();
        harness.Chat.ApplyClientEvent("joined", "Faruqi Library", 2);
        harness.Chat.OpenMenu("m1", "seat-maya", "Maya");

        await harness.Together.LeaveAsync();

        Assert.Null(harness.Chat.Status);
        Assert.False(harness.Chat.PanelOpen);
        Assert.False(harness.Chat.Started);
        Assert.Equal(WatchTogetherChatPhase.Idle, harness.Chat.Phase);
        Assert.Null(harness.Chat.Menu);
        Assert.Null(harness.Chat.Note);
        Assert.Equal(0, harness.Chat.PeopleHere);
    }

    [Fact]
    public async Task ThePassStatus_SaysItEndedOnlyAfterAPassWasHeld()
    {
        var harness = new Harness();
        await harness.InRoomAndAgreedAsync();

        // A person who never held a pass is told nothing (spec v5 D37: the line is for someone whose pass ended).
        harness.Chat.SetPassStatus(hasPass: false);
        Assert.False(harness.Chat.PassEnded);

        harness.Chat.SetPassStatus(hasPass: true);
        Assert.False(harness.Chat.PassEnded);

        harness.Chat.SetPassStatus(hasPass: false);
        Assert.True(harness.Chat.PassEnded);

        harness.Chat.SetPassStatus(hasPass: true);
        Assert.False(harness.Chat.PassEnded);
    }
}
