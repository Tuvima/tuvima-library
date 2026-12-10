using System.Text;
using System.Text.Json;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Watch Together chat, server side (spec watch-together-v4 WT-WP10a and WT-WP13): the room's life, the seat tickets, who is refused, how Tuvima
/// Social's answers are told, and the away-ready check. People and the Tuvima ID links are a real temp data store; Tuvima Social and the plan are
/// hand-written spies. The seat ticket's own claims and signature are checked with the client (<c>TuvimaSocialClientTests</c>).
/// </summary>
public sealed class WatchTogetherChatTests : IDisposable
{
    private const string PrivateId = "private-id-do-not-leak";
    private static readonly Guid Film = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);
    private static readonly Uri Issuer = new("https://id.example.test/");

    private readonly string _databasePath;
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"tuvima_chat_cfg_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;
    private readonly ProfileRepository _profiles;
    private readonly AccountExternalLoginRepository _logins;
    private readonly WatchTogetherSettingsRepository _settings;
    private readonly AllowListTitleAccess _titles = new();
    private readonly SpySocial _social = new();
    private readonly SwitchPlan _plan = new();
    private readonly TuvimaIdConfigurationProvider _configuration;
    private readonly TuvimaIdHouseholdLogin _household;
    private readonly SpyWatchTogetherPublisher _live = new();
    private readonly WatchTogetherChatRooms _rooms;
    private readonly WatchTogetherSessionService _sessions;
    private readonly WatchTogetherAccessService _access;
    private readonly WatchTogetherChatService _chat;

    public WatchTogetherChatTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_watch_together_chat_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
        _profiles = new ProfileRepository(_database);
        _logins = new AccountExternalLoginRepository(_database);
        _settings = new WatchTogetherSettingsRepository(_database);
        Directory.CreateDirectory(_configDirectory);
        WriteConfiguration(issuer: Issuer.AbsoluteUri);
        _configuration = new TuvimaIdConfigurationProvider(() => _configDirectory);
        _household = new TuvimaIdHouseholdLogin(_accounts, _profiles, _logins, _configuration);
        _rooms = new WatchTogetherChatRooms(_social, TimeProvider.System, NullLogger<WatchTogetherChatRooms>.Instance);
        var publisher = new WatchTogetherChatPublisher(_live, _rooms, NullLogger<WatchTogetherChatPublisher>.Instance);
        _sessions = new WatchTogetherSessionService(publisher, new WatchTogetherClock(Now), MediaEngine.Application.WatchTogether.NullWatchTogetherAnnouncer.Instance);
        _access = new WatchTogetherAccessService(_titles, _settings, _accounts, _profiles, new SwitchOutsideAccess(), new NoOnePresent(), _household);
        _chat = new WatchTogetherChatService(
            _sessions, _access, _rooms, _social, _plan, _household, new TuvimaIdProfileHints(_accounts, _profiles), new WatchTogetherClock(Now), new MediaEngine.Application.TuvimaId.TuvimaIdAddress(_configuration));
    }

    // ---- when chat is available ----------------------------------------------------------------------------------------

    [Fact]
    public async Task WithoutTheChatFeatureInThePlan_ChatIsNotAvailable_AndNothingIsSentToSocial()
    {
        var (host, _, session) = await HostWithGuestAsync();
        _plan.ChatInPlan = false;

        var status = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;
        var turnOn = await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        Assert.False(status.Available);
        Assert.Equal(WatchTogetherChatReasons.NotInPlan, status.Reason);
        Assert.Equal(WatchTogetherChatErrors.NotInPlan, turnOn.Failure!.Code);
        Assert.Equal(403, turnOn.Failure.Status);
        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task WithNoSocialAddress_ChatIsUnavailable_AndNothingIsSent()
    {
        var (host, _, session) = await HostWithGuestAsync();
        _social.Configured = false;

        var status = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;
        var turnOn = await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        Assert.False(status.Available);
        Assert.Equal(WatchTogetherChatReasons.Unavailable, status.Reason);
        Assert.Equal(WatchTogetherChatErrors.Unavailable, turnOn.Failure!.Code);
        Assert.Equal(503, turnOn.Failure.Status);
        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task TheStatus_SaysWhyChatIsOffForThisPerson_ThenOnOnceItIsTurnedOn_WithTheHeadingAndCaps()
    {
        var (host, guest, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);

        var before = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;
        var turned = (await _chat.SetChatAsync(await AuthorityAsync(guest), session, on: true, default)).Value!;
        var after = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;
        // The guest sits in a household of its own with no Tuvima ID.
        var guestView = (await _chat.GetStatusAsync(await AuthorityAsync(guest), session, default)).Value!;

        Assert.True(before.Available);
        Assert.False(before.On);
        Assert.Equal(WatchTogetherChatReasons.Off, before.Reason);
        Assert.Equal("Faruqi Library", before.Heading);
        Assert.Equal((25, 500, 3), (before.Caps.People, before.Caps.Chars, before.Caps.Rooms));
        Assert.True(turned.On);
        Assert.True(after.On);
        Assert.Null(after.Reason);
        Assert.Equal(WatchTogetherChatReasons.Hidden, guestView.Reason);
    }

    [Fact]
    public async Task TheHeading_IsAskedForOnceForAWhile()
    {
        var (host, _, session) = await HostWithGuestAsync();

        await _chat.GetStatusAsync(await AuthorityAsync(host), session, default);
        await _chat.GetStatusAsync(await AuthorityAsync(host), session, default);

        Assert.Equal(1, _social.Calls.Count(call => call == "space"));
    }

    // ---- the room's life ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoRoomIsOpenedUntilSomeoneTurnsChatOn()
    {
        var (_, _, _) = await HostWithGuestAsync();

        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task ARoomIsOpenedOnceForASession_KeyedByTheSessionId_WithNothingAboutTheFilm()
    {
        var (host, guest, session) = await HostWithGuestAsync();

        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        await _chat.SetChatAsync(await AuthorityAsync(guest), session, on: true, default);

        var key = Assert.Single(_social.OpenedKeys);
        Assert.Equal(session.ToString("N"), key);
        Assert.DoesNotContain(Film.ToString("N"), key, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, _social.Calls.Count(call => call.StartsWith("open", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task WhenTheSessionEnds_ItsChatRoomIsClosed()
    {
        var (host, _, session) = await HostWithGuestAsync(guestJoins: false);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        _sessions.Leave(session, host.Profile.Id);

        await EventuallyAsync(() => _social.ClosedRooms.Count == 1);
        Assert.Equal(_social.RoomIds.Single(), _social.ClosedRooms.Single());
        Assert.False(_rooms.IsOn(session));
    }

    [Fact]
    public async Task ASessionThatNeverHadChat_SendsNothingToSocialWhenItEnds()
    {
        var (host, _, session) = await HostWithGuestAsync(guestJoins: false);

        _sessions.Leave(session, host.Profile.Id);
        await Task.Delay(50);

        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task WhenAProfileLeavesTheSession_ItsSeatIsRemovedFromTheRoom_AndOnlyItsSeat()
    {
        var (host, guest, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await LinkTuvimaIdAsync(guest, subject: "another-private-id");
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        var hostSeat = (await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default)).Value!.Seat;
        var guestSeat = (await _chat.GetSeatAsync(await AuthorityAsync(guest), false, session, default)).Value!.Seat;

        _sessions.Leave(session, guest.Profile.Id);

        await EventuallyAsync(() => _social.RemovedSeats.Count == 1);
        Assert.Equal((_social.RoomIds.Single(), guestSeat), _social.RemovedSeats.Single());
        Assert.NotEqual(hostSeat, guestSeat);
        Assert.Empty(_social.ClosedRooms);
    }

    [Fact]
    public async Task TurningChatOff_ClosesTheRoom_KeepsThePlaybackSession_AndAnyMemberCanTurnItOnAgain()
    {
        var (host, guest, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        var off = (await _chat.SetChatAsync(await AuthorityAsync(guest), session, on: false, default)).Value!;
        var seatWhileOff = await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default);
        var on = (await _chat.SetChatAsync(await AuthorityAsync(guest), session, on: true, default)).Value!;

        Assert.False(off.On);
        Assert.Equal(1, _sessions.ActiveSessionCount);
        Assert.Equal(WatchTogetherChatErrors.ChatOff, seatWhileOff.Failure!.Code);
        Assert.Single(_social.ClosedRooms);
        Assert.True(on.On);
        Assert.Equal(2, _social.OpenedKeys.Count);
    }

    // ---- seat tickets -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASeatTicket_IsMadeForTheProfileUnderItsHouseholdsTuvimaId_WithItsOwnName_AndTheSeatIsKeptForTheRoom()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        var first = (await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default)).Value!;
        var second = (await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default)).Value!;

        var made = _social.Tickets.First();
        Assert.Equal((_social.RoomIds.Single(), PrivateId, "Host"), (made.RoomId, made.Sub, made.Name));
        Assert.Equal(first.Seat, second.Seat);
        Assert.NotEqual(first.Ticket, second.Ticket);
        Assert.Equal("Faruqi Library", first.Heading);
        Assert.Equal("wss://social.example.test/v1/rooms", first.Address);
        Assert.Equal(Now + TuvimaSocialClient.TicketLifetime, first.ExpiresAtUtc);
        Assert.InRange(first.Seat.Length, 8, 64);
    }

    [Fact]
    public async Task TwoProfilesUnderOneTuvimaId_EachGetTheirOwnSeatAndName()
    {
        var household = await NewPersonAsync("Parent");
        var child = await NewPersonAsync("Sam", household: household.Household);
        await LinkTuvimaIdAsync(household);
        var session = Start(household);
        _titles.Allow(household.Profile.Id, Film);
        _titles.Allow(child.Profile.Id, Film);
        _sessions.Invite(session, household.Profile.Id, child.Profile.Id);
        _sessions.Join(session, new WatchTogetherPerson(child.Profile.Id, child.Account.Id, "Sam", null));
        await _chat.SetChatAsync(await AuthorityAsync(household), session, on: true, default);

        var parentSeat = (await _chat.GetSeatAsync(await AuthorityAsync(household), false, session, default)).Value!;
        var childSeat = (await _chat.GetSeatAsync(await AuthorityAsync(child), false, session, default)).Value!;

        Assert.NotEqual(parentSeat.Seat, childSeat.Seat);
        Assert.Equal(new[] { "Parent", "Sam" }, _social.Tickets.Select(ticket => ticket.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.All(_social.Tickets, ticket => Assert.Equal(PrivateId, ticket.Sub));
    }

    [Fact]
    public async Task APrivateTuvimaId_IsNeverInAnythingSentToAnApp()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        var status = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;
        var seat = (await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default)).Value!;

        Assert.DoesNotContain(PrivateId, JsonSerializer.Serialize(status), StringComparison.Ordinal);
        Assert.DoesNotContain(PrivateId, JsonSerializer.Serialize(seat), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProfileWhoseAccountHasNoTuvimaIdLogin_GetsNoTicket()
    {
        var (host, guest, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        var refused = await _chat.GetSeatAsync(await AuthorityAsync(guest), false, session, default);

        Assert.Equal(WatchTogetherChatErrors.Hidden, refused.Failure!.Code);
        Assert.Equal(403, refused.Failure.Status);
        Assert.Empty(_social.Tickets);
    }

    [Fact]
    public async Task ALocalSignIn_SeesNoChatAtAll_AndCannotSwitchItOnOrTakeASeat()
    {
        // Spec v5 D36: chat belongs to people signed in with Tuvima ID. A person signed in with a password gets a status that says "hidden" and nothing
        // else, whatever the plan says, and every chat action refuses without ever reaching Tuvima Social.
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        _social.Calls.Clear();
        var local = await AuthorityAsync(host, signedInWithTuvimaId: false);

        var status = (await _chat.GetStatusAsync(local, session, default)).Value!;
        var turnOff = await _chat.SetChatAsync(local, session, on: false, default);
        var seat = await _chat.GetSeatAsync(local, false, session, default);

        Assert.False(status.Available);
        Assert.False(status.On);
        Assert.Equal(WatchTogetherChatReasons.Hidden, status.Reason);
        Assert.Null(status.Heading);
        Assert.Equal(WatchTogetherChatErrors.Hidden, turnOff.Failure!.Code);
        Assert.Equal(403, turnOff.Failure.Status);
        Assert.Equal(WatchTogetherChatErrors.Hidden, seat.Failure!.Code);
        Assert.Empty(_social.Calls);
        Assert.Empty(_social.Tickets);
    }

    [Fact]
    public async Task ALocalSignIn_InTheSameSession_DoesNotStopATuvimaIdPersonChatting()
    {
        var (host, guest, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);

        var localView = (await _chat.GetStatusAsync(await AuthorityAsync(guest, signedInWithTuvimaId: false), session, default)).Value!;
        var turned = (await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default)).Value!;
        var tuvimaView = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;

        Assert.Equal(WatchTogetherChatReasons.Hidden, localView.Reason);
        Assert.True(turned.On);
        Assert.True(tuvimaView.On);
        Assert.Null(tuvimaView.Reason);
    }

    [Fact]
    public async Task TheChatCard_IsKeptOncePerProfile_AndCanBeTakenBack()
    {
        var host = await NewPersonAsync("Maya");
        var other = await NewPersonAsync("Sam");
        var cards = new WatchTogetherChatCardService(_settings);
        var mine = await AuthorityAsync(host);

        var first = (await cards.GetAsync(mine, default)).Value!;
        var agreed = (await cards.SetAgreedAsync(mine, true, default)).Value!;
        // "On every device" is the same profile reaching the Engine again, as a Tuvima ID browser or a paired app.
        var elsewhere = (await cards.GetAsync(await AuthorityAsync(host, signedInWithTuvimaId: true), default)).Value!;
        var someoneElse = (await cards.GetAsync(await AuthorityAsync(other), default)).Value!;
        var again = (await cards.SetAgreedAsync(mine, false, default)).Value!;

        Assert.False(first.Agreed);
        Assert.Equal(WatchTogetherChatCardWording.Title, first.Title);
        Assert.Equal(WatchTogetherChatCardWording.Points, first.Points);
        Assert.True(agreed.Agreed);
        Assert.True(elsewhere.Agreed);
        Assert.False(someoneElse.Agreed);
        Assert.False(again.Agreed);
        // The card never touches the person's other Watch Together choices.
        Assert.Equal(WatchTogetherProfileSettings.Default, await _settings.GetAsync(host.Profile.Id));
    }

    [Fact]
    public async Task TheChatCard_RefusesAnonymousCallers()
    {
        var cards = new WatchTogetherChatCardService(_settings);

        var refused = await cards.GetAsync(new RequestAuthority(PrincipalKind.Anonymous, false), default);

        Assert.Equal(403, refused.Failure!.Status);
    }

    [Fact]
    public async Task ATuvimaIdForADifferentAddressOrKind_DoesNotCount()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host, issuer: "https://elsewhere.example.test/");
        await LinkTuvimaIdAsync(host, provider: "google");
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        var refused = await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default);

        Assert.Equal(WatchTogetherChatErrors.Hidden, refused.Failure!.Code);
    }

    [Fact]
    public async Task NoTicketIsMade_WhenThePlanLosesTheChatFeature()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        _plan.ChatInPlan = false;

        var refused = await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default);

        Assert.Equal(WatchTogetherChatErrors.NotInPlan, refused.Failure!.Code);
        Assert.Empty(_social.Tickets);
    }

    [Fact]
    public async Task NoTicketIsMade_ForAMemberWhoCanNoLongerWatchTheTitle()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        _titles.Revoke(host.Profile.Id, Film);

        var refused = await _chat.GetSeatAsync(await AuthorityAsync(host), false, session, default);

        Assert.Equal(WatchTogetherRefusals.NoAccessToTitle, refused.Failure!.Code);
        Assert.Empty(_social.Tickets);
    }

    [Fact]
    public async Task AKidsProfileWithoutAParentsYes_CannotJoinTheSession_SoItNeverGetsATicket()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        var kid = await NewPersonAsync("Kid", kid: true, household: host.Household);
        _titles.Allow(kid.Profile.Id, Film);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        var refused = await _chat.GetSeatAsync(await AuthorityAsync(kid), false, session, default);

        Assert.Equal(WatchTogetherRefusals.NotMember, refused.Failure!.Code);
        Assert.Empty(_social.Tickets);
    }

    // ---- who is refused -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ANonMember_IsRefusedEverything_AndNothingIsSentToSocial()
    {
        var (host, _, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        var outsider = await NewPersonAsync("Outsider");
        await LinkTuvimaIdAsync(outsider, subject: "outsider-id");
        _titles.Allow(outsider.Profile.Id, Film);
        var outsiderAuthority = await AuthorityAsync(outsider);
        _social.Calls.Clear();

        var status = await _chat.GetStatusAsync(outsiderAuthority, session, default);
        var turnOn = await _chat.SetChatAsync(outsiderAuthority, session, on: true, default);
        var seat = await _chat.GetSeatAsync(outsiderAuthority, false, session, default);

        Assert.All(new[] { status.Failure, turnOn.Failure, seat.Failure }, failure => Assert.Equal(WatchTogetherRefusals.NotMember, failure!.Code));
        Assert.Empty(_social.Calls);
        Assert.False(_rooms.IsOn(session));
    }

    [Fact]
    public async Task ASessionThatIsNotRunning_IsNotFound()
    {
        var (host, _, _) = await HostWithGuestAsync();

        var status = await _chat.GetStatusAsync(await AuthorityAsync(host), Guid.NewGuid(), default);

        Assert.Equal(404, status.Failure!.Status);
    }

    [Fact]
    public async Task AnApplicationOrASignedOutCaller_IsRefused()
    {
        var (_, _, session) = await HostWithGuestAsync();
        var anonymous = new RequestAuthority(PrincipalKind.Anonymous, false);
        var application = new RequestAuthority(PrincipalKind.ServiceApplication, true, ApplicationId: Guid.NewGuid(), ApplicationEnabled: true, ApplicationIsAdministrator: true);

        foreach (var caller in new[] { anonymous, application })
        {
            Assert.False((await _chat.GetStatusAsync(caller, session, default)).IsOk);
            Assert.False((await _chat.SetChatAsync(caller, session, true, default)).IsOk);
            Assert.False((await _chat.GetSeatAsync(caller, false, session, default)).IsOk);
            Assert.False((await _chat.RemoveTuvimaIdAsync(caller, Guid.NewGuid(), default)).IsOk);
        }
    }

    // ---- Tuvima Social's answers --------------------------------------------------------------------------------------

    [Fact]
    public async Task TooManyOpenRooms_IsAConflict_AndChatStaysOff()
    {
        var (host, _, session) = await HostWithGuestAsync();
        _social.OpenResult = new TuvimaSocialResult<TuvimaSocialRoom>(TuvimaSocialOutcome.RoomLimit, null, Limit: 3);

        var refused = await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        Assert.Equal(WatchTogetherChatErrors.RoomLimit, refused.Failure!.Code);
        Assert.Equal(409, refused.Failure.Status);
        Assert.False(_rooms.IsOn(session));
    }

    [Theory]
    [InlineData(TuvimaSocialOutcome.Unavailable, null)]
    [InlineData(TuvimaSocialOutcome.Unauthorized, null)]
    [InlineData(TuvimaSocialOutcome.NotConfigured, null)]
    [InlineData(TuvimaSocialOutcome.SlowDown, 12)]
    public async Task SocialBeingBusyOrOut_IsChatUnavailable_WithRetryAfterWhenItSaidWhen_AndPlaybackIsUntouched(TuvimaSocialOutcome outcome, int? retryAfter)
    {
        var (host, _, session) = await HostWithGuestAsync();
        _social.OpenResult = new TuvimaSocialResult<TuvimaSocialRoom>(outcome, null, null, retryAfter is { } seconds ? TimeSpan.FromSeconds(seconds) : null);

        var refused = await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        Assert.Equal(WatchTogetherChatErrors.Unavailable, refused.Failure!.Code);
        Assert.Equal(503, refused.Failure.Status);
        Assert.Equal(retryAfter, refused.Failure.RetryAfterSeconds);
        Assert.Equal(1, _sessions.ActiveSessionCount);
    }

    [Fact]
    public async Task AfterAFailedOpen_TheNextTryOpensTheRoom()
    {
        var (host, _, session) = await HostWithGuestAsync();
        _social.OpenResult = new TuvimaSocialResult<TuvimaSocialRoom>(TuvimaSocialOutcome.Unavailable);
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        _social.OpenResult = null;

        var retry = await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);

        Assert.True(retry.IsOk);
        Assert.True(retry.Value!.On);
    }

    [Fact]
    public async Task WhenSocialCannotBeReached_TheStatusSaysUnavailable_InsteadOfFailing()
    {
        var (host, _, session) = await HostWithGuestAsync();
        _social.SpaceResult = new TuvimaSocialResult<TuvimaSocialSpace>(TuvimaSocialOutcome.Unavailable);

        var status = (await _chat.GetStatusAsync(await AuthorityAsync(host), session, default)).Value!;

        Assert.False(status.Available);
        Assert.Equal(WatchTogetherChatReasons.Unavailable, status.Reason);
    }

    [Fact]
    public async Task ASocialFailureWhenAProfileLeavesOrTheSessionEnds_NeverThrows()
    {
        var (host, guest, session) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(host);
        await LinkTuvimaIdAsync(guest, subject: "guest-id");
        await _chat.SetChatAsync(await AuthorityAsync(host), session, on: true, default);
        await _chat.GetSeatAsync(await AuthorityAsync(guest), false, session, default);
        _social.FailEverythingWith = TuvimaSocialOutcome.Unavailable;

        _sessions.Leave(session, guest.Profile.Id);
        _sessions.Leave(session, host.Profile.Id);

        await EventuallyAsync(() => _social.Calls.Count(call => call.StartsWith("close", StringComparison.Ordinal)) == 1);
        Assert.Equal(0, _sessions.ActiveSessionCount);
    }

    // ---- the owner removes a Tuvima ID from chat ---------------------------------------------------------------------

    [Fact]
    public async Task AnAdministrator_RemovesTheTuvimaIdBehindAProfile_AndCanUndoIt_WithoutTheIdGoingToTheApp()
    {
        var (host, guest, _) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(guest, subject: "guest-private");
        var admin = (await AuthorityAsync(host)) with { ActiveProfileIsServerAdministrator = true };

        var removed = await _chat.RemoveTuvimaIdAsync(admin, guest.Profile.Id, default);
        var undone = await _chat.UndoRemoveTuvimaIdAsync(admin, guest.Profile.Id, default);

        Assert.True(removed.IsOk);
        Assert.True(undone.IsOk);
        Assert.Equal(new[] { "remove:guest-private", "undo:guest-private" }, _social.Calls.Where(call => call.Contains("guest-private", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task ANonAdministrator_CannotRemoveOrUndo_AndNothingIsSent()
    {
        var (host, guest, _) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(guest, subject: "guest-private");
        var member = await AuthorityAsync(host);

        var removed = await _chat.RemoveTuvimaIdAsync(member, guest.Profile.Id, default);
        var undone = await _chat.UndoRemoveTuvimaIdAsync(member, guest.Profile.Id, default);

        Assert.Equal(403, removed.Failure!.Status);
        Assert.Equal(403, undone.Failure!.Status);
        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task AKidsAdministratorProfile_CannotRemoveEither()
    {
        var (host, guest, _) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(guest, subject: "guest-private");
        var restricted = (await AuthorityAsync(host)) with { ActiveProfileIsServerAdministrator = true, ActiveProfileIsRestricted = true };

        Assert.Equal(403, (await _chat.RemoveTuvimaIdAsync(restricted, guest.Profile.Id, default)).Failure!.Status);
        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task RemovingAProfileWithNoTuvimaId_IsNotFound_AndSocialNeverHearsOfIt()
    {
        var (host, guest, _) = await HostWithGuestAsync();
        var admin = (await AuthorityAsync(host)) with { ActiveProfileIsServerAdministrator = true };

        var removed = await _chat.RemoveTuvimaIdAsync(admin, guest.Profile.Id, default);

        Assert.Equal(404, removed.Failure!.Status);
        Assert.Empty(_social.Calls);
    }

    [Fact]
    public async Task WhenSocialKnowsNoOneBySuchAnId_TheRemovalIsNotFound_AndWhenItIsBusy_ChatIsUnavailable()
    {
        var (host, guest, _) = await HostWithGuestAsync();
        await LinkTuvimaIdAsync(guest, subject: "guest-private");
        var admin = (await AuthorityAsync(host)) with { ActiveProfileIsServerAdministrator = true };

        _social.FailEverythingWith = TuvimaSocialOutcome.NotFound;
        var unknown = await _chat.RemoveTuvimaIdAsync(admin, guest.Profile.Id, default);
        _social.FailEverythingWith = TuvimaSocialOutcome.SlowDown;
        var busy = await _chat.RemoveTuvimaIdAsync(admin, guest.Profile.Id, default);

        Assert.Equal(404, unknown.Failure!.Status);
        Assert.Equal(WatchTogetherChatErrors.Unavailable, busy.Failure!.Code);
        Assert.Equal(503, busy.Failure.Status);
    }

    // ---- WT-WP13: away ready -----------------------------------------------------------------------------------------

    [Fact]
    public async Task AProfileWhoseAccountIsSignedInWithATuvimaId_IsAwayReady_WithoutAPasswordOfItsOwn()
    {
        var host = await NewPersonAsync("Host");
        var tuvima = await NewPersonAsync("Tuvima friend");
        var secured = await NewPersonAsync("Secured", password: true);
        var homeOnly = await NewPersonAsync("Home only");
        foreach (var person in new[] { host, tuvima, secured, homeOnly })
        {
            _titles.Allow(person.Profile.Id, Film);
        }

        await LinkTuvimaIdAsync(tuvima, subject: "friend-id");
        var invitees = await InviteesAwayAsync(host, awayOn: true);

        Assert.True(invitees["Tuvima friend"]);
        Assert.True(invitees["Secured"]);
        Assert.False(invitees["Home only"]);
    }

    [Fact]
    public async Task AProfileInTheSameHouseholdAsTheTuvimaIdLink_IsAwayReadyToo()
    {
        var host = await NewPersonAsync("Host");
        var holder = await NewPersonAsync("Holder");
        var housemate = await NewPersonAsync("Housemate", household: holder.Household);
        var stranger = await NewPersonAsync("Stranger");
        foreach (var person in new[] { host, holder, housemate, stranger })
        {
            _titles.Allow(person.Profile.Id, Film);
        }

        await LinkTuvimaIdAsync(holder, subject: "holder-id");
        var invitees = await InviteesAwayAsync(host, awayOn: true);

        Assert.True(invitees["Holder"]);
        Assert.True(invitees["Housemate"]);
        Assert.False(invitees["Stranger"]);
    }

    [Fact]
    public async Task ATuvimaIdSignIn_NeverCountsAsAwayReady_WhileAwayAccessIsOff_OrForAnotherAddressOrKind()
    {
        var host = await NewPersonAsync("Host");
        var tuvima = await NewPersonAsync("Tuvima friend");
        var other = await NewPersonAsync("Other kind");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(tuvima.Profile.Id, Film);
        _titles.Allow(other.Profile.Id, Film);
        await LinkTuvimaIdAsync(tuvima, subject: "friend-id");
        await LinkTuvimaIdAsync(other, subject: "other-id", provider: "google");
        await LinkTuvimaIdAsync(other, subject: "other-id-2", issuer: "https://elsewhere.example.test/");

        var off = await InviteesAwayAsync(host, awayOn: false);
        var on = await InviteesAwayAsync(host, awayOn: true);

        Assert.All(off.Values, ready => Assert.False(ready));
        Assert.True(on["Tuvima friend"]);
        Assert.False(on["Other kind"]);
    }

    [Fact]
    public async Task WithNoTuvimaIdAddressConfigured_NoOneIsAwayReadyByTuvimaId()
    {
        var host = await NewPersonAsync("Host");
        var tuvima = await NewPersonAsync("Tuvima friend");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(tuvima.Profile.Id, Film);
        await LinkTuvimaIdAsync(tuvima, subject: "friend-id");
        WriteConfiguration(issuer: string.Empty);

        var invitees = await InviteesAwayAsync(host, awayOn: true);

        Assert.False(invitees["Tuvima friend"]);
    }

    [Fact]
    public async Task APersonJoiningFromAway_IsLetInByATuvimaId_ExactlyWhenAwayReadySaysSo()
    {
        var host = await NewPersonAsync("Host");
        var tuvima = await NewPersonAsync("Tuvima friend");
        var secured = await NewPersonAsync("Secured", password: true);
        var homeOnly = await NewPersonAsync("Home only");
        foreach (var person in new[] { host, tuvima, secured, homeOnly })
        {
            _titles.Allow(person.Profile.Id, Film);
        }

        await LinkTuvimaIdAsync(tuvima, subject: "friend-id");
        var access = new WatchTogetherAccessService(_titles, _settings, _accounts, _profiles, new SwitchOutsideAccess { On = true }, new NoOnePresent(), _household);
        var ready = await InviteesAwayAsync(host, awayOn: true);

        foreach (var person in new[] { tuvima, secured, homeOnly })
        {
            var decision = await access.EvaluateMemberAsync(await AuthorityAsync(person), Film, requestIsOutside: true);
            Assert.Equal(ready[person.Profile.DisplayName], decision.Allowed);
        }

        var refused = await access.EvaluateMemberAsync(await AuthorityAsync(homeOnly), Film, requestIsOutside: true);
        Assert.Equal(WatchTogetherRefusals.NotSetUpForAway, refused.Reason);
    }

    [Fact]
    public async Task ATuvimaIdDoesNotLetAPersonInFromAway_WhileAwayAccessIsOff()
    {
        var tuvima = await NewPersonAsync("Tuvima friend");
        _titles.Allow(tuvima.Profile.Id, Film);
        await LinkTuvimaIdAsync(tuvima, subject: "friend-id");
        var access = new WatchTogetherAccessService(_titles, _settings, _accounts, _profiles, new SwitchOutsideAccess { On = false }, new NoOnePresent(), _household);

        var decision = await access.EvaluateMemberAsync(await AuthorityAsync(tuvima), Film, requestIsOutside: true);

        Assert.False(decision.Allowed);
        Assert.Equal(WatchTogetherRefusals.NotSetUpForAway, decision.Reason);
    }

    // ---- the actions over HTTP ----------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryChatAction_NeedsASignedInPerson_AndTheRemovalsNeedAnAdministrator()
    {
        await using var host = await EndpointHost.CreateAsync(new StubChat());

        foreach (var (route, method) in new[]
        {
            ("/api/v1/watch-together/sessions/{sessionId:guid}/chat", "GET"),
            ("/api/v1/watch-together/sessions/{sessionId:guid}/chat", "POST"),
            ("/api/v1/watch-together/sessions/{sessionId:guid}/chat/seat", "POST"),
            ("/api/v1/watch-together/chat/removals", "POST"),
            ("/api/v1/watch-together/chat/removals/undo", "POST"),
            ("/api/v1/watch-together/chat/card", "GET"),
            ("/api/v1/watch-together/chat/card", "PUT"),
        })
        {
            var endpoint = host.Find(route, method);
            Assert.NotEmpty(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
        }

        foreach (var route in new[] { "/api/v1/watch-together/chat/removals", "/api/v1/watch-together/chat/removals/undo" })
        {
            var policies = host.Find(route, "POST").Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy);
            Assert.Contains(AuthPolicies.Administrator, policies);
        }
    }

    [Fact]
    public async Task SocialBeingBusy_IsA503ChatUnavailable_WithRetryAfter()
    {
        var chat = new StubChat { Failure = new WatchTogetherFailure(WatchTogetherChatErrors.Unavailable, "Chat is unavailable.", 503, 12) };
        await using var host = await EndpointHost.CreateAsync(chat);

        var answer = await host.InvokeAsync("/api/v1/watch-together/sessions/{sessionId:guid}/chat/seat", "POST", Guid.NewGuid());

        Assert.Equal(503, answer.Status);
        Assert.Equal("12", answer.RetryAfter);
        using var document = JsonDocument.Parse(answer.Body);
        Assert.Equal(WatchTogetherChatErrors.Unavailable, document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task TooManyRooms_IsA409ChatRoomLimit()
    {
        var chat = new StubChat { Failure = new WatchTogetherFailure(WatchTogetherChatErrors.RoomLimit, "Full.", 409) };
        await using var host = await EndpointHost.CreateAsync(chat);

        var answer = await host.InvokeAsync("/api/v1/watch-together/sessions/{sessionId:guid}/chat", "GET", Guid.NewGuid());

        Assert.Equal(409, answer.Status);
        using var document = JsonDocument.Parse(answer.Body);
        Assert.Equal("chat_room_limit", document.RootElement.GetProperty("code").GetString());
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private sealed record Person(Account Account, Profile Profile, Guid Household);

    private void WriteConfiguration(string issuer)
    {
        var path = Path.Combine(_configDirectory, "tuvima-id.json");
        File.WriteAllText(path, $$"""{ "issuer_url": "{{issuer}}", "client_id": "tuvima-library", "social_url": "https://social.example.test/" }""");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(Random.Shared.Next(1, 600)));
    }

    /// <summary>A host who started a session on the film, and a guest (in another household) who joined it, both allowed to watch it.</summary>
    private async Task<(Person Host, Person Guest, Guid Session)> HostWithGuestAsync(bool guestJoins = true)
    {
        var host = await NewPersonAsync("Host");
        var guest = await NewPersonAsync("Guest");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(guest.Profile.Id, Film);
        var session = Start(host);
        if (guestJoins)
        {
            _sessions.Invite(session, host.Profile.Id, guest.Profile.Id);
            Assert.True(_sessions.Join(session, new WatchTogetherPerson(guest.Profile.Id, guest.Account.Id, guest.Profile.DisplayName, null)).IsOk);
        }

        return (host, guest, session);
    }

    private Guid Start(Person host)
    {
        var created = _sessions.Create(new WatchTogetherPerson(host.Profile.Id, host.Account.Id, host.Profile.DisplayName, null), Film, hostOnlyControl: false);
        Assert.True(created.IsOk);
        return created.Value!.SessionId;
    }

    private async Task LinkTuvimaIdAsync(Person person, string subject = PrivateId, string? issuer = null, string provider = TuvimaIdSignInRoutes.Provider) =>
        await _logins.InsertAsync(new AccountExternalLogin
        {
            Id = Guid.NewGuid(),
            AccountId = person.Account.Id,
            Provider = provider,
            Issuer = issuer ?? Issuer.AbsoluteUri,
            Subject = subject,
            LinkedAt = Now,
            LinkedProfileId = person.Profile.Id,
        });

    private async Task<Dictionary<string, bool>> InviteesAwayAsync(Person asker, bool awayOn)
    {
        var access = new WatchTogetherAccessService(_titles, _settings, _accounts, _profiles, new SwitchOutsideAccess { On = awayOn }, new NoOnePresent(), _household);
        var list = await access.ListInviteesAsync(Film, asker.Profile.Id);
        return list.Invitees.ToDictionary(invitee => invitee.DisplayName, invitee => invitee.AwayReady);
    }

    /// <summary>The person as a Tuvima ID sign-in sees them: chat is shown only to people signed in this way (spec v5 D36).</summary>
    private Task<RequestAuthority> AuthorityAsync(Person person) => AuthorityAsync(person, signedInWithTuvimaId: true);

    private async Task<RequestAuthority> AuthorityAsync(Person person, bool signedInWithTuvimaId)
    {
        var access = await _accounts.GetActiveProfileAccessAsync(person.Account.Id, person.Profile.Id);
        return new RequestAuthority(
                PrincipalKind.Human, true, person.Account.Id, person.Profile.Id, AccountEnabled: true,
                AccountAuthorizationVersion: person.Account.AuthorizationVersion,
                SignedInWithTuvimaId: signedInWithTuvimaId)
            .WithActiveProfile(access);
    }

    private async Task<Person> NewPersonAsync(string name, bool kid = false, bool password = false, Guid? household = null)
    {
        var id = Guid.NewGuid();
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            DisplayName = name,
            Role = kid ? ProfileRole.RestrictedProfile : ProfileRole.StandardUser,
            CreatedAt = Now,
        };
        var account = new Account
        {
            Id = id,
            SignInName = $"{id:N}@example.com",
            NormalizedSignInName = $"{id:N}@EXAMPLE.COM",
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        await _accounts.CreateAccountAsync(
            account, new TestGrant(id, profile.Id), newProfile: profile, householdId: household, newHouseholdName: household is null ? $"{name} household" : null);
        if (password)
        {
            using var connection = _database.CreateConnection();
            Dapper.SqlMapper.Execute(
                connection,
                """
                INSERT INTO account_credentials
                    (id, account_id, credential_kind, secret_hash, hash_scheme, hash_version, security_stamp, created_at, updated_at)
                VALUES (@credential, @account, 'Password', 'hash', 'test', 1, 'stamp', @now, @now);
                """,
                new { credential = GuidSql.ToBlob(Guid.NewGuid()), account = GuidSql.ToBlob(id), now = Now.ToString("O") });
        }

        return new Person(account, profile, (await _accounts.GetHouseholdIdAsync(_database, id))!.Value);
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "The background chat housekeeping did not finish.");
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { File.Delete(_databasePath); }
        catch (IOException) { }
        try { Directory.Delete(_configDirectory, recursive: true); }
        catch (IOException) { }
    }

    // ---- doubles ------------------------------------------------------------------------------------------------------

    private sealed class SpySocial : ITuvimaSocialClient
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, string> _roomsByKey = [];
        private int _ticketCounter;

        public bool Configured { get; set; } = true;
        public List<string> Calls { get; } = [];
        public List<string> OpenedKeys { get; } = [];
        public List<string> RoomIds { get; } = [];
        public List<string> ClosedRooms { get; } = [];
        public List<(string RoomId, string Seat)> RemovedSeats { get; } = [];
        public List<(string RoomId, string Sub, string Name, string Seat)> Tickets { get; } = [];
        public TuvimaSocialResult<TuvimaSocialRoom>? OpenResult { get; set; }
        public TuvimaSocialResult<TuvimaSocialSpace>? SpaceResult { get; set; }
        public TuvimaSocialOutcome? FailEverythingWith { get; set; }

        public bool IsConfigured => Configured;

        public Uri? RoomsAddress => Configured ? new Uri("wss://social.example.test/v1/rooms") : null;

        public Task<TuvimaSocialResult<TuvimaSocialSpace>> GetSpaceAsync(CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add("space");
                return Task.FromResult(SpaceResult ?? new TuvimaSocialResult<TuvimaSocialSpace>(TuvimaSocialOutcome.Ok, new TuvimaSocialSpace("Faruqi Library", "active", 0)));
            }
        }

        public Task<TuvimaSocialResult<TuvimaSocialRoom>> OpenRoomAsync(string roomKey, int closeAfterMinutes = 360, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add($"open:{roomKey}");
                if (OpenResult is { } fixedAnswer)
                {
                    return Task.FromResult(fixedAnswer);
                }

                OpenedKeys.Add(roomKey);
                if (!_roomsByKey.TryGetValue(roomKey, out var roomId))
                {
                    roomId = $"room-{_roomsByKey.Count + 1}-{OpenedKeys.Count}";
                    _roomsByKey[roomKey] = roomId;
                    RoomIds.Add(roomId);
                }

                return Task.FromResult(new TuvimaSocialResult<TuvimaSocialRoom>(TuvimaSocialOutcome.Ok, new TuvimaSocialRoom(roomId, null)));
            }
        }

        public Task<TuvimaSocialResult> CloseRoomAsync(string roomId, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add($"close:{roomId}");
                ClosedRooms.Add(roomId);
                var key = _roomsByKey.FirstOrDefault(pair => pair.Value == roomId).Key;
                if (key is not null)
                {
                    _roomsByKey.Remove(key);
                }

                return Task.FromResult(Plain());
            }
        }

        public Task<TuvimaSocialResult> RemoveSeatAsync(string roomId, string seat, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add($"seat-removal:{roomId}");
                RemovedSeats.Add((roomId, seat));
                return Task.FromResult(Plain());
            }
        }

        public Task<TuvimaSocialResult> RemovePersonAsync(string sub, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add($"remove:{sub}");
                return Task.FromResult(Plain());
            }
        }

        public Task<TuvimaSocialResult> UndoRemovePersonAsync(string sub, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Calls.Add($"undo:{sub}");
                return Task.FromResult(Plain());
            }
        }

        public Task<TuvimaSocialResult<string>> MakeSeatTicketAsync(string roomId, string sub, string name, string seat, CancellationToken ct = default)
        {
            lock (_gate)
            {
                Tickets.Add((roomId, sub, name, seat));
                return Task.FromResult(new TuvimaSocialResult<string>(TuvimaSocialOutcome.Ok, $"ticket-{++_ticketCounter}"));
            }
        }

        private TuvimaSocialResult Plain() =>
            FailEverythingWith is { } outcome ? new TuvimaSocialResult(outcome, null, TimeSpan.FromSeconds(5)) : new TuvimaSocialResult(TuvimaSocialOutcome.Ok);
    }

    private sealed class SwitchPlan : ITuvimaIdPlan
    {
        public bool ChatInPlan { get; set; } = true;

        public Task<bool> IsFeatureAvailableAsync(string feature, CancellationToken ct = default) =>
            Task.FromResult(ChatInPlan && feature == TuvimaIdPlanFeatures.WatchChat);

        public Task<TuvimaIdPlanFacts> GetAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TuvimaIdPlanResponse> GetStatusPlanAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TuvimaIdLapseNotice> GetLapseNoticeAsync(Guid accountId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class AllowListTitleAccess : IWatchTogetherTitleAccess
    {
        private readonly HashSet<(Guid Profile, Guid Asset)> _allowed = [];

        public void Allow(Guid profile, Guid asset) => _allowed.Add((profile, asset));

        public void Revoke(Guid profile, Guid asset) => _allowed.Remove((profile, asset));

        public ValueTask<bool> CanWatchAsync(RequestAuthority authority, Guid assetId, CancellationToken ct = default) =>
            ValueTask.FromResult(authority.ActiveProfileId is { } profile && _allowed.Contains((profile, assetId)));
    }

    private sealed class SwitchOutsideAccess : IOutsideAccessPolicy
    {
        public bool On { get; set; }

        public bool IsOutsideAccessOn() => On;
    }

    private sealed class NoOnePresent : IWatchTogetherPresence
    {
        public ValueTask<IReadOnlySet<Guid>> OnlineProfileIdsAsync(CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    }

    private sealed class StubChat : IWatchTogetherChatService
    {
        public WatchTogetherFailure? Failure { get; set; }

        private WatchTogetherCall<T> Answer<T>(T value) => Failure is { } failure ? WatchTogetherCall<T>.Fail(failure) : WatchTogetherCall<T>.Ok(value);

        public Task<WatchTogetherCall<WatchTogetherChatStatusDto>> GetStatusAsync(RequestAuthority caller, Guid sessionId, CancellationToken ct) =>
            Task.FromResult(Answer(new WatchTogetherChatStatusDto { SessionId = sessionId }));

        public Task<WatchTogetherCall<WatchTogetherChatStatusDto>> SetChatAsync(RequestAuthority caller, Guid sessionId, bool on, CancellationToken ct) =>
            Task.FromResult(Answer(new WatchTogetherChatStatusDto { SessionId = sessionId, On = on }));

        public Task<WatchTogetherCall<WatchTogetherChatSeatDto>> GetSeatAsync(RequestAuthority caller, bool requestIsOutside, Guid sessionId, CancellationToken ct) =>
            Task.FromResult(Answer(new WatchTogetherChatSeatDto { Ticket = "t" }));

        public Task<WatchTogetherCall<bool>> RemoveTuvimaIdAsync(RequestAuthority caller, Guid profileId, CancellationToken ct) =>
            Task.FromResult(Answer(true));

        public Task<WatchTogetherCall<bool>> UndoRemoveTuvimaIdAsync(RequestAuthority caller, Guid profileId, CancellationToken ct) =>
            Task.FromResult(Answer(true));
    }

    /// <summary>Enough of the settings store for the route-shape tests: the card routes only need to be wired, not to read anything.</summary>
    private sealed class NoSettings : IWatchTogetherSettingsRepository
    {
        public Task<WatchTogetherProfileSettings> GetAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(WatchTogetherProfileSettings.Default);

        public Task SaveAsync(Guid profileId, WatchTogetherProfileSettings settings, CancellationToken ct = default) => Task.CompletedTask;

        public Task<bool> GetChatCardAgreedAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult(false);

        public Task SetChatCardAgreedAsync(Guid profileId, bool agreed, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedResolver : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(new RequestAuthority(PrincipalKind.Human, true, Guid.NewGuid(), Guid.NewGuid(), AccountEnabled: true) with { ActiveProfileInUserHousehold = true });
    }

    private sealed class EndpointHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private EndpointHost(WebApplication app) => _app = app;

        public static Task<EndpointHost> CreateAsync(IWatchTogetherChatService chat)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddAuthorization();
            builder.Services.AddLogging();
            builder.Services.AddSingleton<IRequestAuthorityResolver>(new FixedResolver());
            builder.Services.AddSingleton(chat);
            builder.Services.AddSingleton<IWatchTogetherChatCardService>(new WatchTogetherChatCardService(new NoSettings()));
            var app = builder.Build();
            app.MapWatchTogetherChatEndpoints();
            return Task.FromResult(new EndpointHost(app));
        }

        public RouteEndpoint Find(string route, string method) =>
            Assert.Single(
                ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
                candidate => candidate.RoutePattern.RawText == route && candidate.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));

        public async Task<(int Status, string Body, string? RetryAfter)> InvokeAsync(string route, string method, Guid sessionId)
        {
            using var scope = _app.Services.CreateScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = method;
            context.Request.RouteValues["sessionId"] = sessionId.ToString();
            using var response = new MemoryStream();
            context.Response.Body = response;
            await Find(route, method).RequestDelegate!(context);
            return (context.Response.StatusCode, Encoding.UTF8.GetString(response.ToArray()), context.Response.Headers.RetryAfter.ToString() is { Length: > 0 } header ? header : null);
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
