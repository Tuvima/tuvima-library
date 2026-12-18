using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Who may take part in Watch Together (spec D2, D7, D10; WP2), against a real temp data store of people and settings. Whether a person
/// may watch a file is the catalogue's own rule (tested with it); here it is a hand-written stand-in that says yes only to chosen people.
/// </summary>
public sealed class WatchTogetherPermissionTests : IDisposable
{
    private static readonly Guid Film = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    private readonly string _databasePath;
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;
    private readonly ProfileRepository _profiles;
    private readonly WatchTogetherSettingsRepository _settings;
    private readonly AllowListTitleAccess _titles = new();
    private readonly SwitchOutsideAccess _outside = new();
    private readonly SpyWatchTogetherPublisher _publisher = new();
    private readonly WatchTogetherSessionService _sessions;
    private readonly WatchTogetherAccessService _access;
    private readonly WatchTogetherAnnouncementSettingsSource _announcementSettings;
    private readonly WatchTogetherService _service;

    public WatchTogetherPermissionTests()
    {
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_watch_together_permissions_{Guid.NewGuid():N}.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
        _profiles = new ProfileRepository(_database);
        _settings = new WatchTogetherSettingsRepository(_database);
        _sessions = new WatchTogetherSessionService(_publisher, new WatchTogetherClock(Now), MediaEngine.Application.WatchTogether.NullWatchTogetherAnnouncer.Instance);
        _access = new WatchTogetherAccessService(_titles, _settings, _accounts, _profiles, _outside, new NoOnePresent(), new NoTuvimaId());
        _announcementSettings = new WatchTogetherAnnouncementSettingsSource(new NotificationRepository(_database), TimeProvider.System, NullLogger<WatchTogetherAnnouncementSettingsSource>.Instance);
        _service = new WatchTogetherService(_sessions, _access, _settings, _profiles, _announcementSettings);
    }

    // ---- no profile, no join -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ACallerWithNoProfile_CannotStartOrJoin()
    {
        var host = await AddPersonAsync("Host");
        _titles.Allow(host.Profile.Id, Film);
        var session = await StartAsync(host);
        var noProfile = new RequestAuthority(PrincipalKind.Human, true, AccountId: host.Account.Id, ActiveProfileId: null, AccountEnabled: true);

        var start = await _service.StartAsync(noProfile, false, new WatchTogetherStartRequestDto { AssetId = Film }, default);
        var join = await _service.JoinAsync(noProfile, false, session.SessionId, default);

        Assert.Equal(WatchTogetherRefusals.NotSignedIn, start.Failure!.Code);
        Assert.Equal(WatchTogetherRefusals.NotSignedIn, join.Failure!.Code);
    }

    [Fact]
    public async Task AnApplicationOrASignedOutCaller_CannotStartOrJoin()
    {
        var host = await AddPersonAsync("Host");
        _titles.Allow(host.Profile.Id, Film);
        var session = await StartAsync(host);
        var anonymous = new RequestAuthority(PrincipalKind.Anonymous, false);
        var application = new RequestAuthority(PrincipalKind.ServiceApplication, true, ApplicationId: Guid.NewGuid(), ApplicationEnabled: true, ApplicationIsAdministrator: true);

        foreach (var caller in new[] { anonymous, application })
        {
            Assert.False((await _service.StartAsync(caller, false, new WatchTogetherStartRequestDto { AssetId = Film }, default)).IsOk);
            Assert.False((await _service.JoinAsync(caller, false, session.SessionId, default)).IsOk);
            Assert.False(_service.Get(caller, session.SessionId).IsOk);
            Assert.False(_service.Leave(caller, session.SessionId).IsOk);
        }
    }

    [Fact]
    public async Task ADisabledSignIn_CannotJoin()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);
        var disabled = (await AuthorityAsync(friend)) with { AccountEnabled = false };

        var join = await _service.JoinAsync(disabled, false, session.SessionId, default);

        Assert.Equal(WatchTogetherRefusals.NotSignedIn, join.Failure!.Code);
    }

    // ---- no access to the title, no join -----------------------------------------------------------------------------

    [Fact]
    public async Task APersonWithoutAccessToTheTitle_CannotStart()
    {
        var host = await AddPersonAsync("Host");

        var start = await _service.StartAsync(await AuthorityAsync(host), false, new WatchTogetherStartRequestDto { AssetId = Film }, default);

        Assert.Equal(WatchTogetherRefusals.NoAccessToTitle, start.Failure!.Code);
        Assert.Equal(0, _sessions.ActiveSessionCount);
    }

    [Fact]
    public async Task AnInvitedPersonWithoutAccessToTheTitle_CannotJoin_EvenWithTheSessionId()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);
        _titles.Revoke(friend.Profile.Id, Film);

        var join = await _service.JoinAsync(await AuthorityAsync(friend), false, session.SessionId, default);

        Assert.Equal(WatchTogetherRefusals.NoAccessToTitle, join.Failure!.Code);
        Assert.False(_sessions.IsMember(session.SessionId, friend.Profile.Id));
    }

    [Fact]
    public async Task APersonWithAccessButNoInvitation_CannotJoin()
    {
        var host = await AddPersonAsync("Host");
        var stranger = await AddPersonAsync("Stranger");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(stranger.Profile.Id, Film);
        var session = await StartAsync(host);

        var join = await _service.JoinAsync(await AuthorityAsync(stranger), false, session.SessionId, default);

        Assert.Equal(WatchTogetherRefusals.NotInvited, join.Failure!.Code);
    }

    [Fact]
    public async Task APersonWithAccessAndAnInvitation_Joins()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);

        var join = await _service.JoinAsync(await AuthorityAsync(friend), false, session.SessionId, default);

        Assert.True(join.IsOk);
        Assert.Contains(join.Value!.Members, member => member.ProfileId == friend.Profile.Id);
    }

    [Fact]
    public async Task RetryingAfterALostJoinResponse_RechecksAccessAndReturnsTheCurrentRoomOnlyOnce()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend", password: true);
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        _outside.On = true;
        var room = await StartAsync(host, friend);
        var caller = await AuthorityAsync(friend);

        // The TV loses the first answer. The next invitation poll sees no invitation.
        Assert.True((await _service.JoinAsync(caller, true, room.SessionId, default)).IsOk);
        Assert.Empty(_service.Invites(caller).Value!.Invites);
        var seek = await _service.ControlAsync(await AuthorityAsync(host), room.SessionId,
            new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Seek, PositionSeconds = 315 }, default);
        Assert.True(seek.IsOk);
        var beforeRetry = _publisher.Changes.Count;

        var retry = await _service.JoinAsync(caller, true, room.SessionId, default);

        Assert.Equal(315d, retry.Value!.PositionSeconds);
        Assert.Equal(2, retry.Value.Members.Count);
        Assert.Equal(beforeRetry, _publisher.Changes.Count);
        _outside.On = false;
        var away = await _service.JoinAsync(caller, true, room.SessionId, default);
        Assert.Equal(WatchTogetherRefusals.NotSetUpForAway, away.Failure!.Code);
        _titles.Revoke(friend.Profile.Id, Film);
        var home = await _service.JoinAsync(caller, false, room.SessionId, default);
        Assert.Equal(WatchTogetherRefusals.NoAccessToTitle, home.Failure!.Code);
    }

    [Fact]
    public async Task TheInviteList_ShowsOnlyPeopleWhoMayWatchTheTitle()
    {
        var host = await AddPersonAsync("Host");
        var withAccess = await AddPersonAsync("Has access");
        await AddPersonAsync("No access");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(withAccess.Profile.Id, Film);

        var list = await _service.InviteesAsync(await AuthorityAsync(host), false, Film, default);

        Assert.Equal(["Has access"], list.Value!.Invitees.Select(invitee => invitee.DisplayName));
    }

    [Fact]
    public async Task ANonViewer_IsNotShownTheListOfPeopleForATitleTheyCannotOpen()
    {
        var host = await AddPersonAsync("Host");
        var other = await AddPersonAsync("Other");
        _titles.Allow(other.Profile.Id, Film);

        var list = await _service.InviteesAsync(await AuthorityAsync(host), false, Film, default);

        Assert.Equal(WatchTogetherRefusals.NoAccessToTitle, list.Failure!.Code);
    }

    [Fact]
    public async Task WhenTheTitleChanges_MembersWhoMayNotWatchTheNextOneAreTakenOutNotShownIt()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);
        await _service.JoinAsync(await AuthorityAsync(friend), false, session.SessionId, default);
        var episodeTwo = Guid.NewGuid();
        _titles.Allow(host.Profile.Id, episodeTwo);

        var changed = await _service.ControlAsync(
            await AuthorityAsync(host), session.SessionId,
            new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.ChangeTitle, AssetId = episodeTwo }, default);

        Assert.True(changed.IsOk);
        Assert.Equal(episodeTwo, changed.Value!.AssetId);
        Assert.Equal(["Host"], changed.Value.Members.Select(member => member.DisplayName));
    }

    [Fact]
    public async Task APersonChoosingATitleTheyCannotWatchThemselves_IsRefused()
    {
        var host = await AddPersonAsync("Host");
        _titles.Allow(host.Profile.Id, Film);
        var session = await StartAsync(host);

        var changed = await _service.ControlAsync(
            await AuthorityAsync(host), session.SessionId,
            new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.ChangeTitle, AssetId = Guid.NewGuid() }, default);

        Assert.Equal(WatchTogetherRefusals.NoAccessToTitle, changed.Failure!.Code);
        Assert.Equal(Film, _sessions.AssetOf(session.SessionId));
    }

    // ---- kid profiles -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task AKidsProfile_CannotJoinUntilAParentAllowsIt()
    {
        var parent = await AddPersonAsync("Parent");
        var kid = await AddPersonAsync("Kid", kid: true);
        _titles.Allow(parent.Profile.Id, Film);
        _titles.Allow(kid.Profile.Id, Film);

        var before = await _access.EvaluateMemberAsync(await AuthorityAsync(kid), Film, false);
        await _settings.SaveAsync(kid.Profile.Id, new WatchTogetherProfileSettings(true, true));
        var after = await _access.EvaluateMemberAsync(await AuthorityAsync(kid), Film, false);

        Assert.False(before.Allowed);
        Assert.Equal(WatchTogetherRefusals.KidNotAllowed, before.Reason);
        Assert.True(after.Allowed);
    }

    [Fact]
    public async Task AKidsProfile_IsNotOfferedAsAnInviteeUntilAParentAllowsIt()
    {
        var parent = await AddPersonAsync("Parent");
        var kid = await AddPersonAsync("Kid", kid: true);
        _titles.Allow(parent.Profile.Id, Film);
        _titles.Allow(kid.Profile.Id, Film);

        var before = await _service.InviteesAsync(await AuthorityAsync(parent), false, Film, default);
        await _settings.SaveAsync(kid.Profile.Id, new WatchTogetherProfileSettings(true, true));
        var after = await _service.InviteesAsync(await AuthorityAsync(parent), false, Film, default);

        Assert.Empty(before.Value!.Invitees);
        Assert.Equal(["Kid"], after.Value!.Invitees.Select(invitee => invitee.DisplayName));
    }

    [Fact]
    public async Task InvitingAKidWithoutAParentsYes_IsRefusedWithAPlainReason()
    {
        var parent = await AddPersonAsync("Parent");
        var kid = await AddPersonAsync("Kid", kid: true);
        _titles.Allow(parent.Profile.Id, Film);
        _titles.Allow(kid.Profile.Id, Film);

        var started = await _service.StartAsync(
            await AuthorityAsync(parent), false,
            new WatchTogetherStartRequestDto { AssetId = Film, InviteProfileIds = [kid.Profile.Id] }, default);

        Assert.Empty(started.Value!.Invited);
        var refused = Assert.Single(started.Value.NotInvited);
        Assert.Equal(WatchTogetherRefusals.KidNotAllowed, refused.Reason);
        Assert.Empty(_sessions.InvitesFor(kid.Profile.Id));
    }

    [Fact]
    public async Task OnlyAParent_CanSayYesForAKid_AndAKidCannotSayItForThemselves()
    {
        var parent = await AddPersonAsync("Parent", householdAdmin: true);
        var kid = await AddPersonAsync("Kid", kid: true, household: parent.Household);
        var stranger = await AddPersonAsync("Stranger");
        var yes = new WatchTogetherSettingsUpdateDto { KidsMayJoin = true };

        var byKid = await _service.UpdateSettingsAsync(await AuthorityAsync(kid), kid.Profile.Id, yes, default);
        var byStranger = await _service.UpdateSettingsAsync(await AuthorityAsync(stranger), kid.Profile.Id, yes, default);
        var byParent = await _service.UpdateSettingsAsync(await AuthorityAsync(parent), kid.Profile.Id, yes, default);

        Assert.False(byKid.IsOk);
        Assert.False(byStranger.IsOk);
        Assert.True(byParent.IsOk);
        Assert.True(byParent.Value!.KidsMayJoin);
        Assert.True(byParent.Value.IsKidsProfile);
        Assert.True((await _settings.GetAsync(kid.Profile.Id)).KidsMayJoin);
    }

    [Fact]
    public async Task AParentFromAnotherHousehold_CannotSayYesForSomeoneElsesKid()
    {
        var parent = await AddPersonAsync("Parent", householdAdmin: true);
        var otherParent = await AddPersonAsync("Other parent", householdAdmin: true);
        var kid = await AddPersonAsync("Kid", kid: true, household: parent.Household);

        var result = await _service.UpdateSettingsAsync(
            await AuthorityAsync(otherParent), kid.Profile.Id, new WatchTogetherSettingsUpdateDto { KidsMayJoin = true }, default);

        Assert.False(result.IsOk);
        Assert.False((await _settings.GetAsync(kid.Profile.Id)).KidsMayJoin);
    }

    // ---- allow invites ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task APersonWhoTurnedInvitesOff_IsNeitherListedNorInvited()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        await _service.UpdateSettingsAsync(
            await AuthorityAsync(friend), friend.Profile.Id, new WatchTogetherSettingsUpdateDto { AllowInvites = false }, default);

        var list = await _service.InviteesAsync(await AuthorityAsync(host), false, Film, default);
        var started = await _service.StartAsync(
            await AuthorityAsync(host), false,
            new WatchTogetherStartRequestDto { AssetId = Film, InviteProfileIds = [friend.Profile.Id] }, default);

        Assert.Empty(list.Value!.Invitees);
        Assert.Equal(WatchTogetherRefusals.InvitesOff, Assert.Single(started.Value!.NotInvited).Reason);
        Assert.Empty(_sessions.InvitesFor(friend.Profile.Id));
    }

    [Fact]
    public async Task APersonCannotChangeSomeoneElsesInviteSetting()
    {
        var friend = await AddPersonAsync("Friend");
        var other = await AddPersonAsync("Other");

        var result = await _service.UpdateSettingsAsync(
            await AuthorityAsync(other), friend.Profile.Id, new WatchTogetherSettingsUpdateDto { AllowInvites = false }, default);

        Assert.False(result.IsOk);
        Assert.True((await _settings.GetAsync(friend.Profile.Id)).AllowInvites);
    }

    [Fact]
    public async Task APersonWithNoSignInOfTheirOwn_IsNotOffered()
    {
        var host = await AddPersonAsync("Host");
        _titles.Allow(host.Profile.Id, Film);
        var noSignIn = new Profile { Id = Guid.NewGuid(), DisplayName = "No sign-in", Role = ProfileRole.StandardUser, CreatedAt = Now };
        await _accounts.CreateHouseholdPersonAsync(noSignIn, host.Household);
        _titles.Allow(noSignIn.Id, Film);

        var list = await _service.InviteesAsync(await AuthorityAsync(host), false, Film, default);

        Assert.Empty(list.Value!.Invitees);
    }

    // ---- away friends ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFriendJoiningFromOutside_NeedsAwayAccessOn()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend", password: true);
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);

        _outside.On = false;
        var refused = await _service.JoinAsync(await AuthorityAsync(friend), requestIsOutside: true, session.SessionId, default);
        _outside.On = true;
        var allowed = await _service.JoinAsync(await AuthorityAsync(friend), requestIsOutside: true, session.SessionId, default);

        Assert.Equal(WatchTogetherRefusals.NotSetUpForAway, refused.Failure!.Code);
        Assert.True(allowed.IsOk);
    }

    [Fact]
    public async Task AFriendJoiningFromOutsideWithNoPassword_IsToldTheyAreNotSetUpForAway()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend", password: false);
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);
        _outside.On = true;

        var join = await _service.JoinAsync(await AuthorityAsync(friend), requestIsOutside: true, session.SessionId, default);
        var athome = await _service.JoinAsync(await AuthorityAsync(friend), requestIsOutside: false, session.SessionId, default);

        Assert.Equal(WatchTogetherRefusals.NotSetUpForAway, join.Failure!.Code);
        Assert.True(athome.IsOk, "The same person is fine at home.");
    }

    [Fact]
    public async Task TheInviteList_SaysWhoCouldJoinFromAwayAndWhetherAwayAccessIsOn()
    {
        var host = await AddPersonAsync("Host");
        var secured = await AddPersonAsync("Secured", password: true);
        var homeOnly = await AddPersonAsync("Home only", password: false);
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(secured.Profile.Id, Film);
        _titles.Allow(homeOnly.Profile.Id, Film);

        _outside.On = true;
        var on = (await _service.InviteesAsync(await AuthorityAsync(host), false, Film, default)).Value!;
        _outside.On = false;
        var off = (await _service.InviteesAsync(await AuthorityAsync(host), false, Film, default)).Value!;

        Assert.True(on.AwayAccessOn);
        Assert.True(on.Invitees.Single(invitee => invitee.DisplayName == "Secured").AwayReady);
        Assert.False(on.Invitees.Single(invitee => invitee.DisplayName == "Home only").AwayReady);
        Assert.False(off.AwayAccessOn);
        Assert.All(off.Invitees, invitee => Assert.False(invitee.AwayReady));
    }

    [Fact]
    public async Task AHostStartingFromOutsideWithAwayAccessOff_IsRefused()
    {
        var host = await AddPersonAsync("Host", password: true);
        _titles.Allow(host.Profile.Id, Film);
        _outside.On = false;

        var start = await _service.StartAsync(await AuthorityAsync(host), true, new WatchTogetherStartRequestDto { AssetId = Film }, default);

        Assert.Equal(WatchTogetherRefusals.NotSetUpForAway, start.Failure!.Code);
    }

    // ---- invitations -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnInvitedPerson_FindsTheInvitationInTheirOwnListAndNobodyElsesDoes()
    {
        var host = await AddPersonAsync("Host");
        var friend = await AddPersonAsync("Friend");
        var other = await AddPersonAsync("Other");
        _titles.Allow(host.Profile.Id, Film);
        _titles.Allow(friend.Profile.Id, Film);
        var session = await StartAsync(host, friend);

        var mine = _service.Invites(await AuthorityAsync(friend));
        var theirs = _service.Invites(await AuthorityAsync(other));

        var invite = Assert.Single(mine.Value!.Invites);
        Assert.Equal(session.SessionId, invite.SessionId);
        Assert.Equal("Host", invite.HostDisplayName);
        Assert.Empty(theirs.Value!.Invites);
        Assert.Contains(_publisher.Invites, entry => entry.ProfileId == friend.Profile.Id);
    }

    [Fact]
    public async Task ARoomIsNeverShownToAPersonWhoIsNotInIt()
    {
        var host = await AddPersonAsync("Host");
        var stranger = await AddPersonAsync("Stranger");
        _titles.Allow(host.Profile.Id, Film);
        var session = await StartAsync(host);

        var read = _service.Get(await AuthorityAsync(stranger), session.SessionId);
        var report = _service.Report(await AuthorityAsync(stranger), session.SessionId, new WatchTogetherReportDto());
        var control = await _service.ControlAsync(
            await AuthorityAsync(stranger), session.SessionId, new WatchTogetherControlRequestDto { Action = WatchTogetherControlActions.Pause }, default);

        Assert.Equal(WatchTogetherRefusals.NotMember, read.Failure!.Code);
        Assert.Equal(WatchTogetherRefusals.NotMember, report.Failure!.Code);
        Assert.Equal(WatchTogetherRefusals.NotMember, control.Failure!.Code);
    }

    // ---- bandwidth estimate ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1080, 1, "About 4 Mbps per person at 1080p")]
    [InlineData(720, 3, "About 2.5 Mbps per person at 720p")]
    [InlineData(null, null, "About 4 Mbps per person at 1080p")]
    public void TheBandwidthEstimate_ReadsInPlainWords(int? height, int? people, string expected)
    {
        var estimate = WatchTogetherBandwidthEstimator.Estimate(height, people);

        Assert.Equal(expected, estimate.PerPersonText);
    }

    [Fact]
    public void TheBandwidthEstimate_MultipliesByThePeopleAndNeverUnderCountsAnOddHeight()
    {
        var three = WatchTogetherBandwidthEstimator.Estimate(1080, 3);
        var odd = WatchTogetherBandwidthEstimator.Estimate(900, 1);
        var huge = WatchTogetherBandwidthEstimator.Estimate(1080, 500);

        Assert.Equal(12d, three.TotalMbps);
        Assert.Equal("About 12 Mbps of your upload for 3 people", three.TotalText);
        Assert.Equal(1080, odd.Height);
        Assert.Equal(WatchTogetherBandwidthEstimator.MaxPeople, huge.People);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------

    private sealed record Person(Account Account, Profile Profile, Guid Household);

    private async Task<WatchTogetherSessionDto> StartAsync(Person host, params Person[] invite)
    {
        var started = await _service.StartAsync(
            await AuthorityAsync(host), false,
            new WatchTogetherStartRequestDto { AssetId = Film, InviteProfileIds = invite.Select(person => person.Profile.Id).ToArray() }, default);
        Assert.True(started.IsOk, started.Failure?.Message);
        Assert.Equal(invite.Length, started.Value!.Invited.Count);
        return started.Value.Session;
    }

    private async Task<RequestAuthority> AuthorityAsync(Person person)
    {
        var access = await _accounts.GetActiveProfileAccessAsync(person.Account.Id, person.Profile.Id);
        return new RequestAuthority(
                PrincipalKind.Human, true, person.Account.Id, person.Profile.Id, AccountEnabled: true,
                AccountAuthorizationVersion: person.Account.AuthorizationVersion)
            .WithActiveProfile(access);
    }

    private async Task<Person> AddPersonAsync(string name, bool kid = false, bool password = false, bool householdAdmin = false, Guid? household = null)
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
        if (householdAdmin)
        {
            await _accounts.SetHouseholdAdminAsync(_database, id, true, Now);
        }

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

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { File.Delete(_databasePath); }
        catch (IOException) { }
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

    private sealed class NoTuvimaId : MediaEngine.Application.Services.ITuvimaIdHouseholdLogin
    {
        public Task<AccountExternalLogin?> FindForProfileAsync(Guid profileId, CancellationToken ct = default) => Task.FromResult<AccountExternalLogin?>(null);
    }

    private sealed class NoOnePresent : IWatchTogetherPresence
    {
        public ValueTask<IReadOnlySet<Guid>> OnlineProfileIdsAsync(CancellationToken ct = default) =>
            ValueTask.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    }
}
