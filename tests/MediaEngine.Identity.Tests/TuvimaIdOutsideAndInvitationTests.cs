using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Identity;

namespace MediaEngine.Identity.Tests;

/// <summary>
/// Spec tuvima-id-sign-in, ID-WP4 and ID-WP6 (owner decision of 2026-12-03): a Tuvima ID sign-in counts as secure away from home for a person who is not
/// an administrator, and accepting an invitation through Tuvima ID links first, uses the code up second, and refuses before it changes anything.
/// </summary>
public sealed class TuvimaIdOutsideAndInvitationTests : IDisposable
{
    private const string Password = "correct horse battery staple";
    private const string Code = "WD5N8RB3CJ";

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_id_invite_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly IdentityRepository _identities;
    private readonly AccountRepository _accounts;
    private readonly FirstPartyIdentityService _service;
    private readonly OutsideAccessSwitch _outsideAccess = new();
    private readonly DateTimeOffset _now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    public TuvimaIdOutsideAndInvitationTests()
    {
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _identities = new IdentityRepository(_database);
        _accounts = new AccountRepository(_database);
        _service = new FirstPartyIdentityService(
            _identities, _accounts, new ProfileRepository(_database),
            new PasswordHasher<AccountCredential>(), new PasswordHasher<ProfileCredential>(),
            new FixedTime(_now), new FixedPolicy(), outsideAccess: _outsideAccess);
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.DeleteDatabase(_databasePath);
    }

    // ---- the outside rule (owner decision, 2026-12-03) --------------------------------------------------------------------------------

    [Fact]
    public async Task ATuvimaIdSignIn_FromOutside_IsSecureEnoughForAPersonWhoIsNotAnAdministrator()
    {
        var owner = await BootstrapOwnerAsync();
        var member = await InsertInvitedAccountAsync("member@example.com", householdId: await HouseholdOfAsync(owner));

        var issued = await _service.CreateExternalSessionAsync(
            member.Id, TuvimaIdSignIn.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Outside, securedByTuvimaId: true);

        Assert.Equal(ClientIngress.Remote, issued.Session.IssuedIngress);
    }

    [Fact]
    public async Task AnotherWayOfSigningIn_FromOutside_StillNeedsAPasswordOrPasskey_EvenWhenTheFlagIsNotSet()
    {
        var owner = await BootstrapOwnerAsync();
        var member = await InsertInvitedAccountAsync("member@example.com", householdId: await HouseholdOfAsync(owner));

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _service.CreateExternalSessionAsync(member.Id, "google", "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote));
        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _service.CreateExternalSessionAsync(member.Id, TuvimaIdSignIn.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote));
    }

    [Fact]
    public async Task ATuvimaIdSignIn_FromOutside_NeverSecuresAnAdministrator()
    {
        var owner = await BootstrapOwnerAsync();
        var secondAdministrator = await InsertInvitedAccountAsync("second-admin@example.com", administrator: true, householdId: await HouseholdOfAsync(owner));

        var refusal = await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _service.CreateExternalSessionAsync(secondAdministrator.Id, TuvimaIdSignIn.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote, securedByTuvimaId: true));

        Assert.Equal(OutsideSignInRefusedException.Code, refusal.ReasonCode);
    }

    [Fact]
    public async Task ATuvimaIdSignIn_FromOutside_NeverSecuresAHouseholdAdministrator()
    {
        await BootstrapOwnerAsync();
        // The first person of a new household is that household's administrator.
        var householdAdministrator = await InsertInvitedAccountAsync("household-admin@example.com");

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _service.CreateExternalSessionAsync(householdAdministrator.Id, TuvimaIdSignIn.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote, securedByTuvimaId: true));
    }

    [Fact]
    public async Task ATuvimaIdSignIn_FromOutside_NeverOpensAThisComputerOnlyAccount()
    {
        await BootstrapOwnerAsync();
        var thisComputerOnly = await InsertInvitedAccountAsync("local@example.com", thisComputerOnly: true);

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _service.CreateExternalSessionAsync(thisComputerOnly.Id, TuvimaIdSignIn.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote, securedByTuvimaId: true));
    }

    [Fact]
    public async Task WhileTheTuvimaAddressIsInUse_ATuvimaIdSignIn_OfANonAdministrator_WorksFromOutside()
    {
        var owner = await BootstrapOwnerAsync();
        var member = await InsertInvitedAccountAsync("member@example.com", householdId: await HouseholdOfAsync(owner));
        _outsideAccess.TuvimaIdOnly = true;

        var issued = await _service.CreateExternalSessionAsync(
            member.Id, TuvimaIdSignIn.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Outside, securedByTuvimaId: true);

        Assert.NotNull(issued);
    }

    // ---- finding an invitation for Tuvima ID --------------------------------------------------------------------------------------------

    [Fact]
    public async Task FindInvitation_DoesNotUseTheCodeUp_AndNamesTheInvitedAccount()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);

        var found = await _service.FindInvitationAsync(Code);
        var foundAgain = await _service.FindInvitationAsync("wd5n8-rb3cj");

        Assert.Equal(invited.Id, found?.AccountId);
        Assert.Equal(invited.Id, foundAgain?.AccountId);
    }

    [Fact]
    public async Task FindInvitation_ReturnsNothing_ForAWrongExpiredOrUsedCode_OrAnAccountThatAlreadyHasAPassword()
    {
        var owner = await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        await InsertInvitationAsync(invited.Id, "XK4M7RB3CJ", expiresAt: _now.AddMinutes(-1));
        await InsertInvitationAsync(owner.Account.Id, "ZK4M7RB3CJ");

        Assert.Null(await _service.FindInvitationAsync("not a code"));
        Assert.Null(await _service.FindInvitationAsync("AAAAAAAAAA"));
        Assert.Null(await _service.FindInvitationAsync("XK4M7RB3CJ"));
        Assert.Null(await _service.FindInvitationAsync("ZK4M7RB3CJ")); // the owner already has a password

        var invitation = (await _accounts.GetActiveInvitationAsync(InvitationCode.Hash(Code), _now))!;
        Assert.True(await _accounts.ConsumeInvitationAsync(invitation.Id, _now));
        Assert.Null(await _service.FindInvitationAsync(Code));
    }

    // ---- accepting through Tuvima ID --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Accepting_LinksFirst_ThenUsesTheCodeUp_ThenOpensTheSession()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        var seenWhileLinking = new List<bool>();

        var issued = await _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            async (accountId, token) =>
            {
                Assert.Equal(invited.Id, accountId);
                seenWhileLinking.Add(await _service.FindInvitationAsync(Code, token) is not null);
                return Guid.NewGuid();
            },
            (_, _) => throw new InvalidOperationException("Nothing should be taken back."),
            "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork);

        Assert.Equal([true], seenWhileLinking); // the code was still usable when the link was made
        Assert.Equal(invited.Id, issued.Account.Id);
        Assert.Null(await _service.FindInvitationAsync(Code)); // and is used up afterwards
    }

    [Fact]
    public async Task Accepting_WhenTheLinkFails_UsesNothingUp()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => throw new InvalidOperationException("This household already has a Tuvima ID."),
            (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork));

        Assert.NotNull(await _service.FindInvitationAsync(Code));
    }

    [Fact]
    public async Task Accepting_WhenAnotherRequestUsesTheCodeUpMeanwhile_TakesTheLinkBack_AndOpensNoSession()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        var linkId = Guid.NewGuid();
        Guid? takenBack = null;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            async (_, token) =>
            {
                // The race: someone else uses the code between the first check and the end of linking.
                var invitation = (await _accounts.GetActiveInvitationAsync(InvitationCode.Hash(Code), _now, token))!;
                await _accounts.ConsumeInvitationAsync(invitation.Id, _now, token);
                return linkId;
            },
            (id, _) =>
            {
                takenBack = id;
                return Task.CompletedTask;
            },
            "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork));

        Assert.Equal(linkId, takenBack);
        Assert.Empty(await _service.GetSessionsAsync(invited.Id));
    }

    [Fact]
    public async Task Accepting_FromOutside_ForAPersonWhoIsNotAnAdministrator_Works_WithTuvimaId()
    {
        var owner = await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com", householdId: await HouseholdOfAsync(owner));
        await InsertInvitationAsync(invited.Id);

        var issued = await _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider, (_, _) => Task.FromResult(Guid.NewGuid()), (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.Outside);

        Assert.Equal(ClientIngress.Remote, issued.Session.IssuedIngress);
    }

    [Fact]
    public async Task Accepting_FromOutside_WithAnotherProvider_IsRefusedBeforeAnythingChanges()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        var linked = false;

        var refusal = await Assert.ThrowsAsync<OutsideSignInRefusedException>(() => _service.AcceptInvitationExternallyAsync(
            Code, "google",
            (_, _) => { linked = true; return Task.FromResult(Guid.NewGuid()); }, (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote));

        Assert.Equal(OutsideSignInRefusedException.Code, refusal.ReasonCode);
        Assert.False(linked);
        Assert.NotNull(await _service.FindInvitationAsync(Code));
    }

    [Fact]
    public async Task Accepting_FromOutside_ForAThisComputerOnlyAccount_IsRefusedBeforeAnythingChanges()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com", thisComputerOnly: true);
        await InsertInvitationAsync(invited.Id);
        var linked = false;

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => { linked = true; return Task.FromResult(Guid.NewGuid()); }, (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote));

        Assert.False(linked);
        Assert.NotNull(await _service.FindInvitationAsync(Code));
    }

    [Fact]
    public async Task Accepting_FromOutside_ForAServerAdministrator_IsRefusedBeforeAnythingChanges_AndStaysUsableAtHome()
    {
        var owner = await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("second-admin@example.com", administrator: true, householdId: await HouseholdOfAsync(owner));
        await InsertInvitationAsync(invited.Id);
        var linked = 0;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => { linked++; return Task.FromResult(Guid.NewGuid()); }, (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote));
        Assert.Equal(0, linked);

        var atHome = await _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => { linked++; return Task.FromResult(Guid.NewGuid()); }, (_, _) => Task.CompletedTask,
            "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        Assert.Equal(1, linked);
        Assert.Equal(invited.Id, atHome.Account.Id);
    }

    [Fact]
    public async Task Accepting_FromOutside_WhileAwayAccessIsOff_IsRefusedBeforeAnythingChanges()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        _outsideAccess.On = false;
        var linked = false;

        var refusal = await Assert.ThrowsAsync<OutsideSignInRefusedException>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => { linked = true; return Task.FromResult(Guid.NewGuid()); }, (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.Outside));

        Assert.Equal(OutsideSignInRefusedException.AccessOffCode, refusal.ReasonCode);
        Assert.False(linked);
        Assert.NotNull(await _service.FindInvitationAsync(Code));
    }

    [Fact]
    public async Task Accepting_ForAnAccountThatAlreadyHasAPassword_IsRefused_AndLinksNothing()
    {
        var owner = await BootstrapOwnerAsync();
        await InsertInvitationAsync(owner.Account.Id);
        var linked = false;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => { linked = true; return Task.FromResult(Guid.NewGuid()); }, (_, _) => Task.CompletedTask,
            "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork));

        Assert.False(linked);
    }

    [Fact]
    public async Task Accepting_WhenUsingTheCodeUpFails_TakesTheLinkBack_AndTheFailureGoesOn()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        var linkId = Guid.NewGuid();
        Guid? takenBack = null;
        using (var connection = _database.CreateConnection())
        {
            Dapper.SqlMapper.Execute(connection, "CREATE TRIGGER fail_invitation_use BEFORE UPDATE ON account_invitations BEGIN SELECT RAISE(ABORT, 'invitation store unavailable'); END;");
        }

        await Assert.ThrowsAnyAsync<Exception>(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) => Task.FromResult(linkId),
            (id, _) =>
            {
                takenBack = id;
                return Task.CompletedTask;
            },
            "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork));

        Assert.Equal(linkId, takenBack);
        Assert.Empty(await _service.GetSessionsAsync(invited.Id));
    }

    [Fact]
    public async Task Accepting_WhenTheRequestIsCancelledRightAfterTheLink_StillUsesTheCodeUp_AndNeverLeavesALinkWithAnUnusedCode()
    {
        await BootstrapOwnerAsync();
        var invited = await InsertInvitedAccountAsync("family@example.com");
        await InsertInvitationAsync(invited.Id);
        using var abandoned = new CancellationTokenSource();
        var taken = false;

        await Record.ExceptionAsync(() => _service.AcceptInvitationExternallyAsync(
            Code, TuvimaIdSignIn.Provider,
            (_, _) =>
            {
                abandoned.Cancel(); // the caller gives up just after the link is made
                return Task.FromResult(Guid.NewGuid());
            },
            (_, _) =>
            {
                taken = true;
                return Task.CompletedTask;
            },
            "phone", "Phone", "Dashboard", abandoned.Token, ClientIngress.HomeNetwork));

        // The link exists, so the code is used up with it (or both are undone); it is never "linked and the code still usable".
        var codeStillUsable = await _service.FindInvitationAsync(Code) is not null;
        Assert.True(taken || !codeStillUsable);
    }

    // ---- setup ----------------------------------------------------------------------------------------------------------------------------

    private Task<SessionIssueResult> BootstrapOwnerAsync() =>
        _service.BootstrapAdministratorAsync("owner@example.com", Password, "Owner", "d", "Browser", "Dashboard", ingress: ClientIngress.HomeNetwork);

    private async Task<Guid?> HouseholdOfAsync(SessionIssueResult owner) =>
        (await new ProfileRepository(_database).GetByIdAsync(owner.Profile.Id))!.HouseholdId;

    private Task InsertInvitationAsync(Guid accountId, string code = Code, DateTimeOffset? expiresAt = null) =>
        _accounts.InsertInvitationAsync(new AccountInvitation
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            TokenHash = InvitationCode.Hash(code),
            CreatedAt = _now,
            ExpiresAt = expiresAt ?? _now.AddDays(7),
        });

    private async Task<Account> InsertInvitedAccountAsync(string email, bool administrator = false, Guid? householdId = null, bool thisComputerOnly = false)
    {
        var invited = new Account
        {
            Id = Guid.NewGuid(),
            SignInName = email,
            NormalizedSignInName = email.ToUpperInvariant(),
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = _now,
            UpdatedAt = _now,
        };
        if (thisComputerOnly)
        {
            invited.MarkThisComputerOnly();
        }

        var person = new Profile { Id = Guid.NewGuid(), DisplayName = "Invited", AvatarColor = "#7C4DFF", Role = ProfileRole.StandardUser, CreatedAt = _now };
        await _accounts.CreateAccountAsync(invited, new TestGrant(invited.Id, person.Id, IsDefault: true, AdminEnabled: administrator), newProfile: person, householdId: householdId);
        return invited;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FixedPolicy : IAuthenticationPolicyProvider
    {
        public AuthSettings GetCurrent() => new();
    }

    private sealed class OutsideAccessSwitch : IOutsideAccessPolicy
    {
        public bool On { get; set; } = true;

        public bool TuvimaIdOnly { get; set; }

        public bool IsOutsideAccessOn() => On;

        public bool RequiresTuvimaIdFromOutside() => TuvimaIdOnly;
    }
}
