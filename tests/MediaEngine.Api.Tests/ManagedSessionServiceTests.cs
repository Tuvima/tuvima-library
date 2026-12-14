using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Identity;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Devices page's signed-in sessions: who is listed for a server administrator, a household administrator, and
/// nobody else, and which sessions each of them may sign out.
/// </summary>
public sealed class ManagedSessionServiceTests
{
    [Fact]
    public async Task ServerAdministrator_SeesEveryHouseholdsSessions_WithLabelsAndPeople()
    {
        await using var world = await World.CreateAsync();

        var listed = await world.Service.ListAsync(world.ServerAdmin);

        Assert.Equal(
            new[] { world.Owner.Id, world.Mary.Id, world.OtherOwner.Id, world.Admin.Id }.OrderBy(id => id),
            listed.Select(person => person.AccountId).OrderBy(id => id));
        var owner = listed.Single(person => person.AccountId == world.Owner.Id);
        Assert.Equal("owner@example.com", owner.AccountLabel);
        Assert.Equal("owner@example.com", owner.SignInName);
        Assert.Equal("Owner", owner.ProfileDisplayName);
        Assert.Equal(2, owner.Sessions.Count);

        // A user is named by the person it opens.
        var mary = listed.Single(person => person.AccountId == world.Mary.Id);
        Assert.Equal("Mary", mary.ProfileDisplayName);
        Assert.Equal("mary@example.com", mary.SignInName);
    }

    [Fact]
    public async Task OnlyActiveSessions_AreListed_NewestFirst_AndPeopleWithNoneAreLeftOut()
    {
        await using var world = await World.CreateAsync();
        await world.Identities.RevokeSessionAsync(world.OwnerPhone.Id, DateTimeOffset.UtcNow, "test");
        var expired = await world.AddSessionAsync(world.Owner, "Old laptop", expiresAt: DateTimeOffset.UtcNow.AddDays(-1));

        var listed = await world.Service.ListAsync(world.ServerAdmin);

        var owner = listed.Single(person => person.AccountId == world.Owner.Id);
        Assert.Equal([world.OwnerComputer.Id], owner.Sessions.Select(session => session.Id));
        Assert.DoesNotContain(owner.Sessions, session => session.Id == expired.Id);
        await world.Identities.RevokeSessionAsync(world.MarySession.Id, DateTimeOffset.UtcNow, "test");
        Assert.DoesNotContain(await world.Service.ListAsync(world.ServerAdmin), person => person.AccountId == world.Mary.Id);
    }

    [Fact]
    public async Task HouseholdAdministrator_SeesOnlyTheirOwnHouseholdsPeople()
    {
        await using var world = await World.CreateAsync();

        var listed = await world.Service.ListAsync(world.HouseholdAdmin);

        Assert.Equal(
            new[] { world.Owner.Id, world.Mary.Id }.OrderBy(id => id),
            listed.Select(person => person.AccountId).OrderBy(id => id));
        Assert.DoesNotContain(listed, person => person.AccountId == world.OtherOwner.Id);
        Assert.DoesNotContain(listed, person => person.AccountId == world.Admin.Id);
    }

    [Fact]
    public async Task HouseholdAdministrator_DoesNotSeeAnotherAdministratorsSignIn_InTheSameHousehold()
    {
        await using var world = await World.CreateAsync();
        var peer = await world.AddHouseholdAdministratorPeerAsync();
        await world.AddSessionAsync(peer, "Peer laptop");

        var listed = await world.Service.ListAsync(world.HouseholdAdmin);

        Assert.DoesNotContain(listed, person => person.AccountId == peer.Id);
        // A server administrator still sees them.
        Assert.Contains(await world.Service.ListAsync(world.ServerAdmin), person => person.AccountId == peer.Id);
    }

    [Fact]
    public async Task EveryoneElse_IsRefused_ForListAndRevoke()
    {
        await using var world = await World.CreateAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => world.Service.ListAsync(world.Member));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => world.Service.RevokeAsync(world.Member, world.OwnerPhone.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => world.Service.ListAsync(world.Application));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => world.Service.RevokeAsync(world.Application, world.OwnerPhone.Id));
        Assert.DoesNotContain(world.Audit.Events, entry => entry.EventType == "account.session_revoked_by_administrator");
        Assert.Null((await world.Identities.GetSessionByIdAsync(world.OwnerPhone.Id))!.RevokedAt);
    }

    [Fact]
    public async Task ServerAdministrator_CanSignOutAnyonesSession_AndItIsAudited()
    {
        await using var world = await World.CreateAsync();

        var outcome = await world.Service.RevokeAsync(world.ServerAdmin, world.OtherOwnerPhone.Id);

        Assert.Equal(ManagedSessionRevokeOutcome.Revoked, outcome);
        var stored = (await world.Identities.GetSessionByIdAsync(world.OtherOwnerPhone.Id))!;
        Assert.NotNull(stored.RevokedAt);
        Assert.Equal(ManagedSessionService.RevokedReason, stored.RevokedReason);
        var audited = Assert.Single(world.Audit.Events, entry => entry.EventType == "account.session_revoked_by_administrator");
        Assert.Equal(world.ServerAdmin.AccountId, audited.ActorAccountId);
        Assert.Equal(world.OtherOwnerPhone.Id.ToString("D"), audited.SubjectId);
    }

    [Fact]
    public async Task HouseholdAdministrator_CanSignOutTheirHouseholdsSession_ButNotAnotherHouseholdsOrAnAdministrators()
    {
        await using var world = await World.CreateAsync();

        Assert.Equal(ManagedSessionRevokeOutcome.Revoked, await world.Service.RevokeAsync(world.HouseholdAdmin, world.MarySession.Id));
        Assert.NotNull((await world.Identities.GetSessionByIdAsync(world.MarySession.Id))!.RevokedAt);

        Assert.Equal(ManagedSessionRevokeOutcome.Forbidden, await world.Service.RevokeAsync(world.HouseholdAdmin, world.OtherOwnerPhone.Id));
        Assert.Equal(ManagedSessionRevokeOutcome.Forbidden, await world.Service.RevokeAsync(world.HouseholdAdmin, world.AdminSession.Id));
        Assert.Null((await world.Identities.GetSessionByIdAsync(world.OtherOwnerPhone.Id))!.RevokedAt);
        Assert.Null((await world.Identities.GetSessionByIdAsync(world.AdminSession.Id))!.RevokedAt);
        Assert.Single(world.Audit.Events, entry => entry.EventType == "account.session_revoked_by_administrator");
    }

    [Fact]
    public async Task OwnSession_IsRefusedWithAMessage_AndStaysSignedIn()
    {
        await using var world = await World.CreateAsync();

        Assert.Equal(ManagedSessionRevokeOutcome.OwnSession, await world.Service.RevokeAsync(world.HouseholdAdmin, world.OwnerComputer.Id));
        Assert.Equal(ManagedSessionRevokeOutcome.OwnSession, await world.Service.RevokeAsync(world.ServerAdmin, world.AdminSession.Id));
        Assert.Null((await world.Identities.GetSessionByIdAsync(world.OwnerComputer.Id))!.RevokedAt);
        Assert.Equal("Use Sign out for your own session", ManagedSessionService.OwnSessionMessage);
    }

    [Fact]
    public async Task MissingOrAlreadyEndedSessions_AreNotFound()
    {
        await using var world = await World.CreateAsync();

        Assert.Equal(ManagedSessionRevokeOutcome.NotFound, await world.Service.RevokeAsync(world.ServerAdmin, Guid.NewGuid()));
        await world.Identities.RevokeSessionAsync(world.OwnerPhone.Id, DateTimeOffset.UtcNow, "test");
        Assert.Equal(ManagedSessionRevokeOutcome.NotFound, await world.Service.RevokeAsync(world.ServerAdmin, world.OwnerPhone.Id));
    }

    [Fact]
    public async Task AnotherHouseholdsEndedSession_IsStillForbidden_SoItsStateCannotBeProbed()
    {
        await using var world = await World.CreateAsync();
        await world.Identities.RevokeSessionAsync(world.OtherOwnerPhone.Id, DateTimeOffset.UtcNow, "test");

        Assert.Equal(ManagedSessionRevokeOutcome.Forbidden, await world.Service.RevokeAsync(world.HouseholdAdmin, world.OtherOwnerPhone.Id));
    }

    [Fact]
    public async Task ServerAdministrator_CanRemoveTheHouseholdsTuvimaId_HeldByAnotherMember_AndItIsAudited()
    {
        await using var world = await World.CreateAsync();
        var link = await world.LinkTuvimaIdAsync(world.Mary);
        var tuvimaIdSession = await world.AddSessionAsync(world.Mary, "Mary via Tuvima ID", securityStamp: "external:tuvima_id");

        var outcome = await world.LinkService.RemoveAsync(world.ServerAdmin, link.Id);

        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.Removed, outcome);
        Assert.Null(await world.Links.GetByIdAsync(link.Id));
        var ended = (await world.Identities.GetSessionByIdAsync(tuvimaIdSession.Id))!;
        Assert.NotNull(ended.RevokedAt);
        Assert.Equal(AccountExternalLoginRepository.LinkRemovedSessionReason, ended.RevokedReason);
        // Mary's other sign-ins are not touched.
        Assert.Null((await world.Identities.GetSessionByIdAsync(world.MarySession.Id))!.RevokedAt);
        var audited = Assert.Single(world.Audit.Events, entry => entry.EventType == "account.external_login_unlinked_by_administrator");
        Assert.Equal(world.ServerAdmin.AccountId, audited.ActorAccountId);
        Assert.Equal(link.Id.ToString("D"), audited.SubjectId);
    }

    [Fact]
    public async Task HouseholdAdministrator_CanRemoveTheirOwnHouseholdsTuvimaId_HeldByAnotherMember()
    {
        await using var world = await World.CreateAsync();
        var link = await world.LinkTuvimaIdAsync(world.Mary);

        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.Removed, await world.LinkService.RemoveAsync(world.HouseholdAdmin, link.Id));
        Assert.Null(await world.Links.GetByIdAsync(link.Id));
    }

    [Fact]
    public async Task HouseholdAdministrator_CannotRemoveAnotherHouseholdsTuvimaId_OrOneHeldByAnotherAdministrator()
    {
        await using var world = await World.CreateAsync();
        var other = await world.LinkTuvimaIdAsync(world.OtherOwner);
        var peer = await world.AddHouseholdAdministratorPeerAsync();
        var peers = await world.LinkTuvimaIdAsync(peer);

        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.Forbidden, await world.LinkService.RemoveAsync(world.HouseholdAdmin, other.Id));
        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.Forbidden, await world.LinkService.RemoveAsync(world.HouseholdAdmin, peers.Id));
        Assert.NotNull(await world.Links.GetByIdAsync(other.Id));
        Assert.NotNull(await world.Links.GetByIdAsync(peers.Id));
        Assert.DoesNotContain(world.Audit.Events, entry => entry.EventType == "account.external_login_unlinked_by_administrator");

        // A server administrator still can.
        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.Removed, await world.LinkService.RemoveAsync(world.ServerAdmin, peers.Id));
    }

    [Fact]
    public async Task OrdinaryMembers_AndApps_CannotRemoveATuvimaIdLink()
    {
        await using var world = await World.CreateAsync();
        var link = await world.LinkTuvimaIdAsync(world.Owner);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => world.LinkService.RemoveAsync(world.Member, link.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => world.LinkService.RemoveAsync(world.Application, link.Id));
        Assert.NotNull(await world.Links.GetByIdAsync(link.Id));
    }

    [Fact]
    public async Task AnotherKindOfOutsideSignIn_AndAMissingLink_AreNotFoundHere()
    {
        await using var world = await World.CreateAsync();
        var google = await world.LinkTuvimaIdAsync(world.Mary, provider: "google");

        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.NotFound, await world.LinkService.RemoveAsync(world.ServerAdmin, google.Id));
        Assert.Equal(ManagedTuvimaIdLinkRemoveOutcome.NotFound, await world.LinkService.RemoveAsync(world.ServerAdmin, Guid.NewGuid()));
        Assert.NotNull(await world.Links.GetByIdAsync(google.Id));
    }

    private sealed class World : IAsyncDisposable
    {
        private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima-managed-sessions-{Guid.NewGuid():N}.db");
        private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"tuvima-managed-sessions-{Guid.NewGuid():N}");
        private DatabaseConnection _database = null!;
        private ConfigurationDirectoryLoader _configuration = null!;
        private AccountRepository _accounts = null!;
        private ProfileRepository _profiles = null!;
        private FirstPartyIdentityService _identity = null!;
        private AccountAccessMutationService _mutations = null!;
        private RequestAuthority _setupActor = null!;

        public IdentityRepository Identities { get; private set; } = null!;
        public ManagedSessionService Service { get; private set; } = null!;
        public RecordingAudit Audit { get; } = new();
        public AccountExternalLoginRepository Links { get; private set; } = null!;
        public ManagedTuvimaIdLinkService LinkService { get; private set; } = null!;

        public Account Owner { get; private set; } = null!;
        public Account Mary { get; private set; } = null!;
        public Account OtherOwner { get; private set; } = null!;
        public Account Admin { get; private set; } = null!;

        public AuthSession OwnerComputer { get; private set; } = null!;
        public AuthSession OwnerPhone { get; private set; } = null!;
        public AuthSession MarySession { get; private set; } = null!;
        public AuthSession OtherOwnerPhone { get; private set; } = null!;
        public AuthSession AdminSession { get; private set; } = null!;

        public RequestAuthority ServerAdmin { get; private set; } = null!;
        public RequestAuthority HouseholdAdmin { get; private set; } = null!;
        public RequestAuthority Member { get; private set; } = null!;
        public RequestAuthority Application { get; } = new(
            PrincipalKind.ServiceApplication, true, ApplicationId: Guid.NewGuid(), ApplicationEnabled: true);

        public static async Task<World> CreateAsync()
        {
            var world = new World();
            world._database = new DatabaseConnection(world._databasePath);
            world._configuration = new ConfigurationDirectoryLoader(world._configPath);
            world._database.InitializeSchema();
            world._accounts = new AccountRepository(world._database);
            world.Identities = new IdentityRepository(world._database);
            world._profiles = new ProfileRepository(world._database);
            var households = new HouseholdRepository(world._database);
            world._identity = new FirstPartyIdentityService(
                world.Identities, world._accounts, world._profiles,
                new PasswordHasher<AccountCredential>(), new PasswordHasher<ProfileCredential>(),
                TimeProvider.System, new ConfigurationAuthenticationPolicyProvider(world._configuration));
            world._mutations = AccountSetupKit.Attach(new AccountAccessMutationService(
                world._accounts,
                new ProfileAccessRepository(world._database), world.Identities, world._profiles, world._configuration,
                new AllowAllDecisions(), new AllowEvaluator(), world.Audit, world._identity, new NoProfilePhotos(), TimeProvider.System, new AlwaysUsableAdministrators(), new AuthenticationPolicyMutationGate()),
                world._accounts, new ProfileAccessRepository(world._database), world._identity);
            world._setupActor = new RequestAuthority(
                PrincipalKind.Human, true, Guid.NewGuid(), Guid.NewGuid(), SessionId: Guid.NewGuid(),
                AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileIsServerAdministrator: true);
            world.Service = new ManagedSessionService(
                world._accounts, world.Identities, world._profiles, new ScopedDecisions(),
                world._identity, world.Audit, TimeProvider.System);

            world.Links = new AccountExternalLoginRepository(world._database);
            world.LinkService = new ManagedTuvimaIdLinkService(
                world._accounts, world._profiles, new ScopedDecisions(),
                new AccountExternalLoginService(world.Links, world._accounts), world.Audit, TimeProvider.System);

            world.Owner = await world.CreateMainAsync("owner@example.com", "Owner", isAdministrator: false);
            var household = (await households.GetForAccountAsync(world.Owner.Id))!;
            // A Kids profile can't look after a household, so the main sign-in's person is a standard one before being promoted.
            using (var connection = world._database.CreateConnection())
            {
                connection.Execute("UPDATE profiles SET role = 'StandardUser' WHERE id = (SELECT profile_id FROM accounts WHERE id = @id);",
                    new { id = world.Owner.Id });
            }

            await world._mutations.SetHouseholdAdminAsync(world._setupActor, world.Owner.Id, true);
            var maryPerson = await world._mutations.AddHouseholdPersonAsync(world._setupActor,
                new AddHouseholdPersonCommand(household.Id, "Mary", null, IsChild: false, Pin: null));
            world.Mary = (await world._mutations.CreateUserAsync(world._setupActor,
                new CreateUserCommand("mary@example.com", maryPerson.Id, null, NewUserSignInMethod.TemporaryPassword, "a long temporary password"))).User;
            world.OtherOwner = await world.CreateMainAsync("other@example.com", "Other", isAdministrator: false);
            world.Admin = await world.CreateMainAsync("admin@example.com", "Admin", isAdministrator: true);
            world.Owner = (await world._accounts.GetByIdAsync(world.Owner.Id))!;

            world.OwnerComputer = await world.AddSessionAsync(world.Owner, "Owner computer");
            world.OwnerPhone = await world.AddSessionAsync(world.Owner, "Owner phone");
            world.MarySession = await world.AddSessionAsync(world.Mary, "Mary phone");
            world.OtherOwnerPhone = await world.AddSessionAsync(world.OtherOwner, "Other phone");
            world.AdminSession = await world.AddSessionAsync(world.Admin, "Admin computer");

            world.ServerAdmin = world.Authority(world.Admin, world.AdminSession, administrator: true);
            world.HouseholdAdmin = world.Authority(world.Owner, world.OwnerComputer, householdAdministrator: true);
            world.Member = world.Authority(world.Mary, world.MarySession);
            return world;
        }

        public async Task<AccountExternalLogin> LinkTuvimaIdAsync(Account holder, string provider = TuvimaIdSignIn.Provider)
        {
            var login = new AccountExternalLogin
            {
                Id = Guid.NewGuid(),
                AccountId = holder.Id,
                Provider = provider,
                Issuer = "https://id.test/",
                Subject = Guid.NewGuid().ToString("N"),
                LinkedAt = DateTimeOffset.UtcNow,
            };
            await Links.InsertAsync(login);
            return login;
        }

        public async Task<AuthSession> AddSessionAsync(Account account, string deviceName, DateTimeOffset? expiresAt = null, string securityStamp = "stamp")
        {
            var now = DateTimeOffset.UtcNow;
            var session = new AuthSession
            {
                Id = Guid.NewGuid(),
                AccountId = account.Id,
                ActiveProfileId = account.ProfileId,
                TokenHash = Guid.NewGuid().ToString("N"),
                DeviceId = Guid.NewGuid().ToString("N"),
                DeviceName = deviceName,
                Client = "Test",
                AuthenticationMethod = "password",
                SecurityStamp = securityStamp,
                CreatedAt = now.AddHours(-1),
                LastSeenAt = now.AddMinutes(-Math.Max(1, Random.Shared.Next(1, 50))),
                ExpiresAt = expiresAt ?? now.AddDays(30),
                AuthenticatedAt = now,
            };
            await Identities.InsertSessionAsync(session);
            return session;
        }

        /// <summary>A second household administrator in the owner's household (a second main sign-in).</summary>
        public async Task<Account> AddHouseholdAdministratorPeerAsync()
        {
            var now = DateTimeOffset.UtcNow;
            // A user opens a profile of its own: the peer is a person in the owner's household.
            var peerProfile = new Profile { Id = Guid.NewGuid(), DisplayName = "Peer", Role = MediaEngine.Domain.Enums.ProfileRole.StandardUser, CreatedAt = now };
            var peer = new Account
            {
                Id = Guid.NewGuid(),
                SignInName = "peer@example.com",
                NormalizedSignInName = "PEER@EXAMPLE.COM",
                IsEnabled = true,
                AuthorizationVersion = 1,
                CreatedAt = now,
                UpdatedAt = now,
            };
            await _accounts.CreateAccountAsync(peer,
                new TestGrant(peer.Id, peerProfile.Id, IsDefault: true, AdminEnabled: false), newProfile: peerProfile, householdId: HouseholdOf(Owner));
            await _mutations.SetHouseholdAdminAsync(_setupActor, peer.Id, true);
            return (await _accounts.GetByIdAsync(peer.Id))!;
        }

        private async Task<Account> CreateMainAsync(string email, string person, bool isAdministrator) =>
            await _mutations.CreateAsync(_setupActor, new CreateAccountAccessCommand(
                email, isAdministrator, ProfileId: null, NewProfile: new NewAccountProfileCommand(person, "#7C4DFF")
                ));

        private RequestAuthority Authority(Account account, AuthSession session,
            bool administrator = false, bool householdAdministrator = false) => new(
            PrincipalKind.Human, true, account.Id, session.ActiveProfileId, SessionId: session.Id,
            AccountEnabled: true, ActiveProfileInUserHousehold: true, ActiveProfileIsServerAdministrator: administrator,
            ActiveProfileHouseholdId: HouseholdOf(account), ActiveProfileIsHouseholdAdministrator: householdAdministrator);

        /// <summary>The household of the profile a user opens.</summary>
        private Guid? HouseholdOf(Account account) =>
            new HouseholdRepository(_database).GetForAccountAsync(account.Id).GetAwaiter().GetResult()?.Id;

        public ValueTask DisposeAsync()
        {
            _configuration.Dispose();
            _database.Dispose();
            TestTemp.ReleaseSqlitePool(_databasePath);
            foreach (var path in new[] { _databasePath, $"{_databasePath}-wal", $"{_databasePath}-shm" })
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            if (Directory.Exists(_configPath))
            {
                Directory.Delete(_configPath, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Allows everything, so the setup steps can create the world.</summary>
    private sealed class AllowAllDecisions : IAccountAccessDecisionService
    {
        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(RequestAuthority authority, AccountFeatureId feature,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());
        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(RequestAuthority authority, Guid libraryId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());
        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(RequestAuthority authority, bool requireSurfaceUnlock,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    /// <summary>Tells administrators from everyone else by the request's own flags, like the real service without a PIN.</summary>
    private sealed class ScopedDecisions : IAccountAccessDecisionService
    {
        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(RequestAuthority authority, AccountFeatureId feature,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());
        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(RequestAuthority authority, Guid libraryId,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());
        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(RequestAuthority authority, bool requireSurfaceUnlock,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(authority.IsEffectiveAdministrator
                ? AuthorizationDecision.Allow()
                : AuthorizationDecision.Deny(AuthorizationDenialReason.AdministratorRequired));
    }

    private sealed class AllowEvaluator : IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(RequestAuthority authority,
            AuthorizationRequirement requirement, ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    public sealed class RecordingAudit : IAuthorizationAuditWriter
    {
        public List<AuthorizationAuditEvent> Events { get; } = [];

        public ValueTask WriteAsync(AuthorizationAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            lock (Events)
            {
                Events.Add(auditEvent);
            }

            return ValueTask.CompletedTask;
        }
    }
}
