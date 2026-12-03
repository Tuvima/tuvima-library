using System.Security.Claims;
using System.Text.Json;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Spec tuvima-id-sign-in, ID-WP2 and amendment A2, through the real Engine actions over a real temporary data store: begin and complete, the
/// Tuvima ID branch of external-session and external-link, and the rule that a Tuvima ID sign-in without two-step never opens an administrator.
/// The Tuvima ID service itself is a hand-written spy; its own checks are covered by the Application tests.
/// </summary>
public sealed class TuvimaIdSignInEndpointTests : IDisposable
{
    private static readonly string Issuer = "https://id.test/";
    private const string ShyPassword = "correct horse battery staple";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima-id-endpoints-{Guid.NewGuid():N}");
    private readonly string _databasePath;
    private readonly ManualTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly DatabaseConnection _database;
    private readonly AccountRepository _accounts;
    private readonly ProfileAccessRepository _access;
    private readonly FirstPartyIdentityService _identity;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly ExternalIdentityTransactionService _transactions = new(TimeProvider.System);
    private readonly SpyTuvimaIdSignIn _signIn = new();
    private readonly SpyNameSync _names = new();
    private readonly SpySync _sync = new();
    private readonly SpyAvailability _availability = new();
    private readonly TuvimaIdPeopleRepository _people;
    private readonly AccountExternalLoginService _externalLogins;
    private readonly WebApplication _app;

    public TuvimaIdSignInEndpointTests()
    {
        Directory.CreateDirectory(_root);
        DapperConfiguration.Configure();
        _databasePath = Path.Combine(_root, "library.db");
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _accounts = new AccountRepository(_database);
        _access = new ProfileAccessRepository(_database);
        _identity = new FirstPartyIdentityService(
            new IdentityRepository(_database), _accounts, new ProfileRepository(_database),
            new PasswordHasher<AccountCredential>(), new PasswordHasher<ProfileCredential>(),
            _clock, new FixedPolicy());
        _externalLogins = new AccountExternalLoginService(new AccountExternalLoginRepository(_database), _accounts);
        _people = new TuvimaIdPeopleRepository(_database);
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _app = BuildApplication();
    }

    public void Dispose()
    {
        _database.Dispose();
        TestTemp.ReleaseSqlitePool(_databasePath);
        _configuration.Dispose();
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { /* a temp folder another process still holds is left for the system to clear */ }
        }
    }

    // ---- /auth/sign-in-methods (ID-WP6) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SignInMethods_SaysTuvimaIdIsAvailable_WhenTheServerHoldsAPlanThatAllowsIt()
    {
        _availability.SignIn = new TuvimaIdSignInAvailability { Available = true };

        var body = Body(await GetAsync("/auth/sign-in-methods"));

        var tuvimaId = body.GetProperty("tuvima_id");
        Assert.True(tuvimaId.GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, tuvimaId.GetProperty("notice").ValueKind);
    }

    [Fact]
    public async Task SignInMethods_SaysTuvimaIdCannotBeReached_WhenTheServerCouldNotReachIt()
    {
        _availability.SignIn = new TuvimaIdSignInAvailability { Available = true, Notice = TuvimaIdAvailabilityNotices.Unreachable };

        var body = Body(await GetAsync("/auth/sign-in-methods"));

        Assert.Equal(TuvimaIdAvailabilityNotices.Unreachable, body.GetProperty("tuvima_id").GetProperty("notice").GetString());
    }

    [Fact]
    public async Task SignInMethods_OffersNoTuvimaId_WhenTheServerIsNotLinkedOrThePlanIsPaused()
    {
        _availability.SignIn = new TuvimaIdSignInAvailability();

        var body = Body(await GetAsync("/auth/sign-in-methods"));

        Assert.False(body.GetProperty("tuvima_id").GetProperty("available").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("tuvima_id").GetProperty("notice").ValueKind);
    }

    // ---- /auth/tuvima/begin and /auth/tuvima/link/begin -----------------------------------------------------------------------------

    [Fact]
    public async Task Begin_ForASignIn_PassesTheRequestOn_WithNoSessionAndNoAccount()
    {
        var response = await InvokeAsync(TuvimaIdSignInRoutes.Begin, new BeginTuvimaIdSignInRequest
        {
            CallbackOrigin = "http://192.168.1.20:5016",
            ReturnPath = "/read",
            EmailCheck = "sam@example.com",
        });

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var body = Body(response);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, body.GetProperty("outcome").GetString());
        var start = Assert.IsType<TuvimaIdSignInStart>(_signIn.LastStart);
        Assert.Equal("http://192.168.1.20:5016", start.CallbackOrigin);
        Assert.Equal("/read", start.ReturnPath);
        Assert.Equal(ExternalIdentityTransactionPurposes.SignIn, start.Purpose);
        Assert.Null(start.AccountId);
        Assert.Null(start.SessionId);
    }

    [Fact]
    public async Task Begin_ForASignIn_NeverMakesALinkTransaction_EvenWhenTheCallerSendsPurposeLink()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);

        // A hand-written body, as a caller who is not the Dashboard might send it: the old purpose field, and a live session on top.
        var response = await InvokeJsonAsync(
            TuvimaIdSignInRoutes.Begin,
            """{"purpose":"link","callback_origin":"http://192.168.1.20:5016"}""",
            UserFor(mom.Session));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var start = Assert.IsType<TuvimaIdSignInStart>(_signIn.LastStart);
        Assert.Equal(ExternalIdentityTransactionPurposes.SignIn, start.Purpose);
        Assert.Null(start.AccountId);
        Assert.Null(start.SessionId);
    }

    [Fact]
    public async Task BeginLink_WithoutALiveAccountSession_IsRefused_AndNothingIsPushed()
    {
        var response = await InvokeAsync(TuvimaIdSignInRoutes.BeginLink, new BeginTuvimaIdSignInRequest
        {
            CallbackOrigin = "http://192.168.1.20:5016",
        });

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Null(_signIn.LastStart);
    }

    [Fact]
    public async Task BeginLink_WithAStaleSignIn_IsRefusedAsConfirmItsYou_AndNothingIsPushed()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        _clock.Advance(RecentSignIn.Window + TimeSpan.FromMinutes(1));

        var response = await InvokeAsync(
            TuvimaIdSignInRoutes.BeginLink,
            new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016" },
            UserFor(mom.Session));

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Null(_signIn.LastStart);
    }

    [Fact]
    public async Task BeginLink_CarriesTheSignedInAccountAndSession_AsALink()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);

        var response = await InvokeAsync(
            TuvimaIdSignInRoutes.BeginLink,
            new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016" },
            UserFor(mom.Session));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(ExternalIdentityTransactionPurposes.Link, _signIn.LastStart!.Purpose);
        Assert.Equal(world.Mom.Id, _signIn.LastStart.AccountId);
        Assert.Equal(mom.Session.Id, _signIn.LastStart.SessionId);
    }

    // ---- /auth/tuvima/complete ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Complete_ForALinkedPerson_HandsBackAOneTimeTicket_AndSaysTheyAreKnown()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "private-id-1", null, "Mom");
        _signIn.Completion = Verified("private-id-1", mfa: true, emailMatch: true);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, body.GetProperty("outcome").GetString());
        Assert.Equal(TuvimaIdPersonStates.Known, body.GetProperty("person").GetString());
        Assert.Equal(TuvimaIdEmailMatches.Match, body.GetProperty("email_match").GetString());
        Assert.True(body.GetProperty("mfa").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("transaction_ticket").GetString()));
        Assert.DoesNotContain("private-id-1", body.GetRawText());
    }

    [Fact]
    public async Task Complete_ForAPersonNobodyLinked_SaysUnknown_AndCreatesNothing()
    {
        await WorldAsync();
        var accountsBefore = (await _accounts.GetAllAsync()).Count;
        _signIn.Completion = Verified("never-seen", mfa: false, emailMatch: null);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdPersonStates.Unknown, body.GetProperty("person").GetString());
        Assert.Equal(TuvimaIdEmailMatches.Unknown, body.GetProperty("email_match").GetString());
        Assert.Equal(accountsBefore, (await _accounts.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Complete_WhenTheServiceDoesNotVerify_PassesTheTypedOutcomeAndNoTicket()
    {
        _signIn.Completion = new TuvimaIdSignInCompletion(TuvimaIdSignInCompleteOutcomes.Denied, "Not through.");

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Denied, body.GetProperty("outcome").GetString());
        Assert.False(body.TryGetProperty("transaction_ticket", out var ticket) && ticket.ValueKind == JsonValueKind.String);
    }

    [Fact]
    public async Task Complete_WithAnIssuerThatIsNotHttps_AnswersInvalidToken_NotAnErrorPage()
    {
        _signIn.Completion = Verified("private-id-1", mfa: true, emailMatch: true, issuer: "http://id.local/");

        var response = await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest());

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.InvalidToken, Body(response).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Complete_ForALinkThatLostItsSession_AnswersSignInExpired_NotABare401()
    {
        _signIn.Completion = Verified("private-id-1", mfa: true, emailMatch: true, purpose: ExternalIdentityTransactionPurposes.Link, accountId: null, sessionId: null);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest());

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var body = Body(response);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, body.GetProperty("outcome").GetString());
        Assert.Contains("expired", body.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    // ---- /auth/external-session: the Tuvima ID branch and amendment A2 ----------------------------------------------------------------

    [Fact]
    public async Task ASignIn_ThroughComplete_ForAMember_OpensAMemberSession_WithoutTwoStep()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        _signIn.Completion = Verified("mom-private-id", mfa: false, emailMatch: true);
        var ticket = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest())).GetProperty("transaction_ticket").GetString()!;

        var response = await InvokeAsync("/auth/external-session", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var session = Body(response);
        Assert.Equal(world.Mom.Id, session.GetProperty("account_id").GetGuid());
        Assert.False(await IsAdministratorAsync(world.Mom.Id, session.GetProperty("active_profile_id").GetGuid()));
    }

    [Fact]
    public async Task AnAdministrator_WhoSignedInToTuvimaIdWithoutTwoStep_GetsNoSession_AndAClearWayForward()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", null, "Shy");
        var sessionsBefore = (await _identity.GetSessionsAsync(world.Shy.Account.Id)).Count;
        var ticket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.SignIn, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", "Shy",
            tuvimaEmailMatch: true, tuvimaMfa: false, accountId: null, sessionId: null).Ticket;

        var response = await InvokeAsync("/auth/external-session", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        var problem = Body(response);
        Assert.Equal(TuvimaIdSignInRefusalCodes.AdministratorNeedsTwoStep, problem.GetProperty("code").GetString());
        Assert.Equal(
            "Use your Library password or passkey to sign in as an administrator, or sign in to Tuvima ID with two-step.",
            problem.GetProperty("detail").GetString());
        Assert.Equal(sessionsBefore, (await _identity.GetSessionsAsync(world.Shy.Account.Id)).Count);
    }

    [Fact]
    public async Task AnAdministrator_WhoSignedInToTuvimaIdWithTwoStep_GetsAdministratorPowers()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", null, "Shy");
        var ticket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.SignIn, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", "Shy",
            tuvimaEmailMatch: true, tuvimaMfa: true, accountId: null, sessionId: null).Ticket;

        var response = await InvokeAsync("/auth/external-session", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var session = Body(response);
        Assert.True(await IsAdministratorAsync(world.Shy.Account.Id, session.GetProperty("active_profile_id").GetGuid()));
        // Local rules still apply on top: the session is as recent as any other sign-in, no more.
        Assert.True(await _identity.IsRecentlyAuthenticatedAsync(session.GetProperty("session_id").GetGuid()));
    }

    [Fact]
    public async Task ATicketNamedTuvimaId_ThatTheEngineDidNotVerifyItself_IsNeverAccepted()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");

        // A caller cannot make a ticket for the Tuvima ID provider through the plain external-transactions way.
        Assert.Throws<ArgumentException>(() => _transactions.Begin(
            new BeginExternalIdentityTransactionRequest
            {
                Purpose = ExternalIdentityTransactionPurposes.SignIn,
                Provider = TuvimaIdSignInRoutes.Provider,
                Issuer = Issuer,
                Subject = "mom-private-id",
            },
            null,
            null));
        // And the Engine's own service refuses a ticket that was not marked as verified by the Engine.
        Assert.False(await _signIn.AcceptsIdentityAsync(TuvimaIdSignInRoutes.Provider, Issuer, verifiedByEngine: false));
    }

    [Fact]
    public async Task AnAdministrator_SigningInThroughAnotherConfiguredProvider_IsNotAffectedByTheTuvimaIdRule()
    {
        var world = await WorldAsync();
        ConfigureGithub();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, "github", "https://github.com", "shy-github", null, "Shy");
        var ticket = _transactions.Begin(
            new BeginExternalIdentityTransactionRequest
            {
                Purpose = ExternalIdentityTransactionPurposes.SignIn,
                Provider = "github",
                Issuer = "https://github.com",
                Subject = "shy-github",
            },
            null,
            null).Ticket;

        var response = await InvokeAsync("/auth/external-session", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
    }

    // ---- /auth/external-link: the Tuvima ID branch ----------------------------------------------------------------------------------

    [Fact]
    public async Task LinkingTuvimaId_FromASignedInProfile_LinksIt_AndNeverMakesTheProfileAnAdministrator()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        var ticket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.Link, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", "Mom",
            tuvimaEmailMatch: true, tuvimaMfa: true, accountId: world.Mom.Id, sessionId: mom.Session.Id).Ticket;

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(mom.Session));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.NotNull(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
        Assert.False(await IsAdministratorAsync(world.Mom.Id, mom.Session.ActiveProfileId));
    }

    [Fact]
    public async Task ATuvimaIdLinkTicket_CannotBeUsedByAnotherSession()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        var other = await _identity.CreateExternalSessionAsync(world.Shy.Account.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        var ticket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.Link, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", "Mom",
            tuvimaEmailMatch: true, tuvimaMfa: true, accountId: world.Mom.Id, sessionId: mom.Session.Id).Ticket;

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(other.Session));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
    }

    // ---- ID-WP4: linking routes and name sync ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Begin_ForASignIn_WithTheEmailOfAProfile_NamesThatProfile_AndSendsNoProfileName()
    {
        var world = await WorldAsync();

        await InvokeAsync(TuvimaIdSignInRoutes.Begin, new BeginTuvimaIdSignInRequest
        {
            CallbackOrigin = "http://192.168.1.20:5016",
            EmailCheck = " Mom@Example.com ",
        });

        var start = _signIn.LastStart!;
        Assert.Equal("Mom@Example.com", start.EmailCheck);
        Assert.Equal(world.Mom.Id, start.EmailAccountId);
        Assert.Null(start.ProfileName);
    }

    [Fact]
    public async Task Begin_ForASignIn_WithAnEmailNobodyHolds_NamesNoProfile()
    {
        await WorldAsync();

        await InvokeAsync(TuvimaIdSignInRoutes.Begin, new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016", EmailCheck = "stranger@example.com" });

        Assert.Equal("stranger@example.com", _signIn.LastStart!.EmailCheck);
        Assert.Null(_signIn.LastStart.EmailAccountId);
    }

    [Fact]
    public async Task BeginLink_SendsTheEmailAndNameTheEngineHolds_NotWhatTheRequestSays()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);

        await InvokeAsync(
            TuvimaIdSignInRoutes.BeginLink,
            new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016", EmailCheck = "evil@example.com" },
            UserFor(mom.Session));

        var start = _signIn.LastStart!;
        Assert.Equal("mom@example.com", start.EmailCheck);
        Assert.Equal("Mom", start.ProfileName);
    }

    [Fact]
    public async Task BeginInvitation_WithACodeThatIsNotValid_StartsNothing()
    {
        await WorldAsync();

        var body = Body(await InvokeAsync("/auth/tuvima/invitation/begin", new BeginTuvimaIdInvitationRequest { Code = "AAAAA-AAAAA", CallbackOrigin = "http://192.168.1.20:5016" }));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.InvitationInvalid, body.GetProperty("outcome").GetString());
        Assert.Null(_signIn.LastStart);
    }

    [Fact]
    public async Task BeginInvitation_SendsTheInvitedProfilesEmailAndName_AndUsesNothingUp()
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);

        var body = Body(await InvokeAsync("/auth/tuvima/invitation/begin", new BeginTuvimaIdInvitationRequest { Code = InvitationCode.Format(code), CallbackOrigin = "http://192.168.1.20:5016", ReturnPath = "/" }));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, body.GetProperty("outcome").GetString());
        var start = _signIn.LastStart!;
        Assert.Equal(ExternalIdentityTransactionPurposes.Invitation, start.Purpose);
        Assert.Equal("mom@example.com", start.EmailCheck);
        Assert.Equal("Mom", start.ProfileName);
        Assert.Equal(world.Mom.Id, start.EmailAccountId);
        Assert.Equal(InvitationCode.Format(code), start.InvitationCode);
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Fact]
    public async Task Complete_WhenTuvimaIdConfirmsTheTypedEmailOfAProfile_LinksThatPerson_AndCreatesNothing()
    {
        var world = await WorldAsync();
        await SecureAsync(world.Mom.Id);
        var accountsBefore = (await _accounts.GetAllAsync()).Count;
        _signIn.Completion = Verified("new-person", mfa: false, emailMatch: true, emailAccountId: world.Mom.Id);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, body.GetProperty("outcome").GetString());
        Assert.Equal(TuvimaIdPersonStates.Known, body.GetProperty("person").GetString());
        Assert.True(body.GetProperty("linked").GetBoolean());
        Assert.Equal(world.Mom.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "new-person"))!.AccountId);
        Assert.Equal(accountsBefore, (await _accounts.GetAllAsync()).Count);
        Assert.False(await IsAdministratorAsync(world.Mom.Id, (await _accounts.GetByIdAsync(world.Mom.Id))!.ProfileId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Complete_WhenTuvimaIdDoesNotConfirmTheEmail_LinksNobody_AndCreatesNothing(bool? emailMatch)
    {
        var world = await WorldAsync();
        await SecureAsync(world.Mom.Id);
        var accountsBefore = (await _accounts.GetAllAsync()).Count;
        _signIn.Completion = Verified("new-person", mfa: true, emailMatch: emailMatch, emailAccountId: world.Mom.Id);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdPersonStates.Unknown, body.GetProperty("person").GetString());
        Assert.False(body.TryGetProperty("linked", out var linked) && linked.ValueKind == JsonValueKind.True);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "new-person"));
        Assert.Equal(accountsBefore, (await _accounts.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Complete_ForAProfileStillWaitingOnAnInvitation_NeverLinksFromTheSignInPage()
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);
        _signIn.Completion = Verified("someone-who-knows-the-email", mfa: false, emailMatch: true, emailAccountId: world.Mom.Id);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdPersonStates.Unknown, body.GetProperty("person").GetString());
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "someone-who-knows-the-email"));
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Theory]
    [InlineData("x <mom@example.com>")]
    [InlineData("\"Mom\" <mom@example.com>")]
    [InlineData("mom@example.com, other@example.com")]
    public async Task Begin_ForASignIn_WithMoreThanOnePlainAddress_SendsNoEmailAtAll(string typed)
    {
        await WorldAsync();

        await InvokeAsync(TuvimaIdSignInRoutes.Begin, new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016", EmailCheck = typed });

        Assert.Null(_signIn.LastStart!.EmailCheck);
        Assert.Null(_signIn.LastStart.EmailAccountId);
    }

    [Fact]
    public async Task Complete_ForAnAdministratorsProfileWithoutTwoStep_LinksNothing_AndSaysWhyWithoutATicket()
    {
        var world = await WorldAsync();
        _signIn.Completion = Verified("shy-new", mfa: false, emailMatch: true, emailAccountId: world.Shy.Account.Id);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.AdministratorNeedsTwoStep, body.GetProperty("outcome").GetString());
        Assert.False(body.TryGetProperty("transaction_ticket", out var ticket) && ticket.ValueKind == JsonValueKind.String);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "shy-new"));
    }

    [Fact]
    public async Task Complete_ForAnAdministratorsProfileWithTwoStep_LinksThem()
    {
        var world = await WorldAsync();
        _signIn.Completion = Verified("shy-new", mfa: true, emailMatch: true, emailAccountId: world.Shy.Account.Id);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, body.GetProperty("outcome").GetString());
        Assert.NotNull(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "shy-new"));
    }

    [Fact]
    public async Task Complete_ForAPersonWhoseEmailLinkNeedsChecking_ChecksAgain_BeforeTrustingThemAndClearsItOnAMatch()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        Assert.True(await _people.MarkEmailCheckNeededAsync("mom-private-id", Issuer, DateTimeOffset.UtcNow));

        _signIn.Completion = Verified("mom-private-id", mfa: false, emailMatch: null);
        var refused = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.EmailCheckNeeded, refused.GetProperty("outcome").GetString());
        Assert.False(refused.TryGetProperty("transaction_ticket", out var none) && none.ValueKind == JsonValueKind.String);
        Assert.NotNull(Assert.Single(await _people.GetForAccountAsync(world.Mom.Id)).EmailCheckNeededAt);

        _signIn.Completion = Verified("mom-private-id", mfa: false, emailMatch: true, emailAccountId: world.Mom.Id);
        var accepted = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, accepted.GetProperty("outcome").GetString());
        Assert.Null(Assert.Single(await _people.GetForAccountAsync(world.Mom.Id)).EmailCheckNeededAt);
    }

    [Fact]
    public async Task Complete_ForAMatchOnSomeoneElsesProfile_DoesNotClearTheFlag()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        await _people.MarkEmailCheckNeededAsync("mom-private-id", Issuer, DateTimeOffset.UtcNow);
        _signIn.Completion = Verified("mom-private-id", mfa: false, emailMatch: true, emailAccountId: world.Shy.Account.Id);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.EmailCheckNeeded, body.GetProperty("outcome").GetString());
        Assert.NotNull(Assert.Single(await _people.GetForAccountAsync(world.Mom.Id)).EmailCheckNeededAt);
    }

    [Fact]
    public async Task Complete_AfterAVerifiedSignIn_AsksForAChangesCheck_AndHealsTheName()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        _signIn.Completion = Verified("mom-private-id", mfa: false, emailMatch: true, displayName: "Old name");

        await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest());

        Assert.Equal(1, _sync.ChangesChecksRequested);
        var healed = Assert.Single(_names.Healed);
        Assert.Equal(world.Mom.Id, healed.AccountId);
        Assert.Equal("Old name", healed.Held);
    }

    [Fact]
    public async Task Complete_ForAnInvitationWithoutAMatch_AnswersEmailNotConfirmed_WithNoTicket()
    {
        var world = await WorldAsync();
        var code = InvitationCode.Format(await InviteAsync(world.Mom.Id));
        _signIn.Completion = Verified(
            "new-person", mfa: false, emailMatch: false, purpose: ExternalIdentityTransactionPurposes.Invitation, emailAccountId: world.Mom.Id, invitationCode: code);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.EmailNotConfirmed, body.GetProperty("outcome").GetString());
        Assert.False(body.TryGetProperty("transaction_ticket", out var ticket) && ticket.ValueKind == JsonValueKind.String);
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    // ---- /auth/external-link: when the email match is missing ----------------------------------------------------------------------------

    [Fact]
    public async Task LinkingTuvimaId_WithAMatch_LinksEvenFromAnOutsideSignInSession()
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        var ticket = LinkTicket(world.Mom.Id, mom.Session.Id, "mom-private-id", emailMatch: true);

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(mom.Session));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.NotNull(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task LinkingTuvimaId_WithoutAMatch_FromAnOutsideSignInSession_AsksForALocalSignInFirst(bool? emailMatch)
    {
        var world = await WorldAsync();
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);
        var ticket = LinkTicket(world.Mom.Id, mom.Session.Id, "mom-private-id", emailMatch);

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(mom.Session));

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Equal(TuvimaIdSignInRefusalCodes.LocalSignInNeeded, Body(response).GetProperty("code").GetString());
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
    }

    [Fact]
    public async Task LinkingTuvimaId_WithoutAMatch_FromAPasswordSession_LinksAfterThatOneLocalSignIn_AndNeverMakesAnAdministrator()
    {
        var world = await WorldAsync();
        var ticket = LinkTicket(world.Shy.Account.Id, world.Shy.Session.Id, "shy-private-id", emailMatch: false);

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(world.Shy.Session));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.NotNull(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id"));
        // Still exactly the administrator they were: linking changed nothing about their role.
        Assert.True(await IsAdministratorAsync(world.Shy.Account.Id, world.Shy.Session.ActiveProfileId));
    }

    [Fact]
    public async Task LinkingTheSameTuvimaIdAgain_ClearsTheNeedToCheckTheEmailLink()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", null, "Shy");
        await _people.MarkEmailCheckNeededAsync("shy-private-id", Issuer, DateTimeOffset.UtcNow);
        var ticket = LinkTicket(world.Shy.Account.Id, world.Shy.Session.Id, "shy-private-id", emailMatch: true);

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(world.Shy.Session));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Null(Assert.Single(await _people.GetForAccountAsync(world.Shy.Account.Id)).EmailCheckNeededAt);
    }

    // ---- /auth/tuvima/invitation/accept ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AcceptInvitation_WithAMatch_UsesTheInvitationUp_LinksThePerson_AndOpensTheirSession()
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);
        var ticket = InvitationTicket(world.Mom.Id, code, "mom-private-id", emailMatch: true);

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(world.Mom.Id, Body(response).GetProperty("account_id").GetGuid());
        Assert.Equal(world.Mom.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"))!.AccountId);
        Assert.Null(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
        Assert.Single(_names.Healed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AcceptInvitation_WithoutAMatch_IsRefused_AndTheInvitationStaysUsable(bool? emailMatch)
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);
        var ticket = InvitationTicket(world.Mom.Id, code, "mom-private-id", emailMatch);

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Fact]
    public async Task AcceptInvitation_ForATuvimaIdAlreadyLinkedHere_IsAConflict_AndTheInvitationStaysUsable()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "taken-id", null, "Shy");
        var code = await InviteAsync(world.Mom.Id);
        var ticket = InvitationTicket(world.Mom.Id, code, "taken-id", emailMatch: true);

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status409Conflict, response.StatusCode);
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Fact]
    public async Task AcceptInvitation_ForAnAdministratorsProfileWithoutTwoStep_IsRefused_AndTheInvitationStaysUsable()
    {
        var world = await WorldAsync();
        var dad = await CreateInvitedAdministratorAsync();
        var code = await InviteAsync(dad);
        var ticket = InvitationTicket(dad, code, "dad-private-id", emailMatch: true, mfa: false);

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Equal(TuvimaIdSignInRefusalCodes.AdministratorNeedsTwoStep, Body(response).GetProperty("code").GetString());
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
        Assert.Equal(world.Shy.Account.Id, (await _accounts.GetByIdAsync(world.Shy.Account.Id))!.Id);
    }

    [Fact]
    public async Task AcceptInvitation_FromOutsideTheHomeNetwork_ForAMemberWithoutAPassword_Works_BecauseTuvimaIdSecuresThem()
    {
        var world = await WorldAsync();
        AllowOutsidePath();
        var code = await InviteAsync(world.Mom.Id);
        var ticket = InvitationTicket(world.Mom.Id, code, "mom-private-id", emailMatch: true);

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", RemoteSessionRequest(ticket));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(world.Mom.Id, Body(response).GetProperty("account_id").GetGuid());
        Assert.NotNull(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
        Assert.Null(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Fact]
    public async Task AcceptInvitation_FromOutsideTheHomeNetwork_ForAnAdministratorWithoutAPassword_StaysRefused_AndChangesNothing()
    {
        await WorldAsync();
        AllowOutsidePath();
        var dad = await CreateInvitedAdministratorAsync();
        var code = await InviteAsync(dad);
        var ticket = InvitationTicket(dad, code, "dad-private-id", emailMatch: true, mfa: true);

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", RemoteSessionRequest(ticket));

        Assert.True(response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "dad-private-id"));
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Fact]
    public async Task ATuvimaIdSignInFromOutside_ForAMemberWithNoPassword_OpensASession_WhenTheEngineVouchedForIt()
    {
        var world = await WorldAsync();

        var issued = await _identity.CreateExternalSessionAsync(
            world.Mom.Id, TuvimaIdSignInRoutes.Provider, "laptop", "Laptop", "Dashboard", ingress: ClientIngress.Remote, securedByTuvimaId: true);

        Assert.Equal(world.Mom.Id, issued.Account.Id);
    }

    [Fact]
    public async Task ASignInFromOutside_ForAMemberWithNoPassword_IsRefused_WhenNothingVouchedForTuvimaId()
    {
        var world = await WorldAsync();

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.Remote));
    }

    [Fact]
    public async Task ASignInFromOutside_ThroughTheExternalSessionAction_WorksForAMemberWhoLinkedTuvimaId()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        var ticket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.SignIn, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", "Mom",
            tuvimaEmailMatch: true, tuvimaMfa: false, accountId: null, sessionId: null).Ticket;
        var outside = new ExternalSessionRequest
        {
            TransactionTicket = ticket,
            DeviceId = "laptop",
            DeviceName = "Laptop",
            Client = "Library Dashboard Tuvima ID",
            OriginalClientIngress = ClientIngressValues.Remote,
        };

        var response = await InvokeAsync("/auth/external-session", outside);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
    }

    [Fact]
    public async Task ATuvimaIdSignInFromOutside_ForAnAdministratorWithoutAPassword_IsRefused_EvenWhenVouchedFor()
    {
        await WorldAsync();
        var dad = await CreateInvitedAdministratorAsync();

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _identity.CreateExternalSessionAsync(dad, TuvimaIdSignInRoutes.Provider, "laptop", "Laptop", "Dashboard", ingress: ClientIngress.Remote, securedByTuvimaId: true));
    }

    [Fact]
    public async Task ATuvimaIdSignInFromOutside_ForAThisComputerOnlyAccount_IsStillRefused()
    {
        var world = await WorldAsync();
        using (var connection = _database.CreateConnection())
        {
            Dapper.SqlMapper.Execute(connection, "UPDATE accounts SET this_computer_only = 1 WHERE id = @id;", new { id = world.Mom.Id });
        }

        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() =>
            _identity.CreateExternalSessionAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, "laptop", "Laptop", "Dashboard", ingress: ClientIngress.Remote, securedByTuvimaId: true));
    }

    [Fact]
    public async Task AcceptInvitation_FromOutside_ForAnAccountThatHasNoWayToSignIn_AndNoTuvimaIdTicket_IsRefusedBeforeAnythingChanges()
    {
        var world = await WorldAsync();
        AllowOutsidePath();
        var code = await InviteAsync(world.Mom.Id);
        var sessionsBefore = (await _identity.GetSessionsAsync(world.Mom.Id)).Count;

        // A different outside sign-in method (not Tuvima ID) asking for the same invitation is turned away before the code or any link is touched.
        await Assert.ThrowsAsync<OutsideSignInRefusedException>(() => ((IExternalInvitationAcceptance)_identity).AcceptInvitationExternallyAsync(
            code, "google",
            (_, _) => throw new InvalidOperationException("must not be reached"),
            (_, _) => Task.CompletedTask,
            "laptop", "Laptop", "Dashboard", ingress: ClientIngress.Remote));

        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
        Assert.Equal(sessionsBefore, (await _identity.GetSessionsAsync(world.Mom.Id)).Count);
    }

    [Fact]
    public async Task AcceptInvitation_WhenTheLinkFails_UsesNothingUp()
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ((IExternalInvitationAcceptance)_identity).AcceptInvitationExternallyAsync(
            code, TuvimaIdSignInRoutes.Provider,
            (_, _) => throw new InvalidOperationException("linked a moment ago"),
            (_, _) => Task.CompletedTask,
            "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork));

        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    [Fact]
    public async Task AcceptInvitation_WhenAnotherRequestUsedTheCodeUpMeanwhile_TakesItsLinkBack()
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);
        var madeLink = Guid.NewGuid();
        Guid? takenBack = null;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ((IExternalInvitationAcceptance)_identity).AcceptInvitationExternallyAsync(
            code, TuvimaIdSignInRoutes.Provider,
            async (_, token) =>
            {
                // The other request wins the race between the check and the use-up.
                var invitation = (await _accounts.GetActiveInvitationAsync(InvitationCode.Hash(code), DateTimeOffset.UtcNow, token))!;
                Assert.True(await _accounts.ConsumeInvitationAsync(invitation.Id, DateTimeOffset.UtcNow, token));
                return madeLink;
            },
            (id, _) =>
            {
                takenBack = id;
                return Task.CompletedTask;
            },
            "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork));

        Assert.Equal(madeLink, takenBack);
    }

    [Fact]
    public async Task AcceptInvitation_ATicketThatIsNotForAnInvitation_IsRefused()
    {
        var world = await WorldAsync();
        var code = await InviteAsync(world.Mom.Id);
        var signInTicket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.SignIn, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", "Mom",
            tuvimaEmailMatch: true, tuvimaMfa: true, accountId: null, sessionId: null, invitationCode: code).Ticket;

        var response = await InvokeAsync("/auth/tuvima/invitation/accept", SessionRequest(signInTicket));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.NotNull(await ((IExternalInvitationAcceptance)_identity).FindInvitationAsync(code));
    }

    // ---- helpers for the above ---------------------------------------------------------------------------------------------------------------

    /// <summary>Gives an account a password, so it counts as secured (the only kind of profile the sign-in page may link).</summary>
    private Task SecureAsync(Guid accountId) =>
        _identity.SetTemporaryPasswordAsync(accountId, "temporary password 123", DateTimeOffset.UtcNow.AddDays(7), mustChange: false);

    private void AllowOutsidePath() =>
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });

    private static ExternalSessionRequest RemoteSessionRequest(string ticket) => new()
    {
        TransactionTicket = ticket,
        DeviceId = "laptop",
        DeviceName = "Laptop",
        Client = "Library Dashboard Tuvima ID",
        OriginalClientIngress = ClientIngressValues.Remote,
    };

    private string LinkTicket(Guid accountId, Guid sessionId, string subject, bool? emailMatch) =>
        _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.Link, TuvimaIdSignInRoutes.Provider, Issuer, subject, "Name",
            tuvimaEmailMatch: emailMatch, tuvimaMfa: false, accountId: accountId, sessionId: sessionId).Ticket;

    private string InvitationTicket(Guid accountId, string code, string subject, bool? emailMatch, bool mfa = false) =>
        _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.Invitation, TuvimaIdSignInRoutes.Provider, Issuer, subject, "Name",
            tuvimaEmailMatch: emailMatch, tuvimaMfa: mfa, accountId: null, sessionId: null, invitationCode: InvitationCode.Format(code)).Ticket;

    /// <summary>Makes an invitation for an account (the way the administrator's invite action does) and returns the normalized code.</summary>
    private async Task<string> InviteAsync(Guid accountId)
    {
        var code = InvitationCode.Generate();
        await _accounts.InsertInvitationAsync(new AccountInvitation
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            TokenHash = InvitationCode.Hash(code),
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
        });
        return code;
    }

    private async Task<Guid> CreateInvitedAdministratorAsync()
    {
        var household = (await _accounts.GetHouseholdIdAsync(_database, (await _accounts.GetAllAsync()).First().Id))!.Value;
        var now = DateTimeOffset.UtcNow;
        var profile = new Profile { Id = Guid.NewGuid(), DisplayName = "Dad", AvatarColor = "#7C4DFF", Role = ProfileRole.Administrator, CreatedAt = now };
        var account = new Account
        {
            Id = Guid.NewGuid(),
            Email = "dad@example.com",
            NormalizedEmail = "DAD@EXAMPLE.COM",
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await _accounts.CreateAccountAsync(account, new TestGrant(account.Id, profile.Id, IsDefault: true, AdminEnabled: true), newProfile: profile, householdId: household);
        return account.Id;
    }

    // ---- setup ---------------------------------------------------------------------------------------------------------------------------

    private WebApplication BuildApplication()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        builder.Services.AddLogging();
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(_ => { });
        var profileAccess = _access;
        var decisions = new AccountAccessDecisionService(
            profileAccess,
            new GrantAdminUnlockService(profileAccess, new StubProfilePins(), TimeProvider.System),
            new LibraryVisibilityRule(new HouseholdLibraryAccessRepository(_database), new VaultLibraryRepository(_database)));
        builder.Services.AddSingleton<IConfigurationLoader>(_configuration);
        builder.Services.AddSingleton<IFirstPartyIdentityService>(_identity);
        builder.Services.AddSingleton<IAccountRepository>(_accounts);
        // Other actions in the same group are only mapped here (never called), but their parameters must still resolve.
        builder.Services.AddSingleton<IProfileAccessRepository>(_access);
        builder.Services.AddSingleton<IIdentityRepository>(new IdentityRepository(_database));
        builder.Services.AddSingleton<IAccountSignInMethodRepository>(_ => null!);
        builder.Services.AddSingleton<IPasskeyHandler<Account>>(_ => null!);
        builder.Services.AddSingleton<UserManager<Account>>(_ => null!);
        builder.Services.AddSingleton<IAccountExternalLoginService>(_externalLogins);
        builder.Services.AddSingleton<ISelfServiceAuthorizationService>(decisions);
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new RequestAuthorityResolver(_accounts, new ApplicationRepository(_database)));
        builder.Services.AddSingleton<ITuvimaIdSignInService>(_signIn);
        builder.Services.AddSingleton(new TuvimaIdProfileHints(_accounts, new ProfileRepository(_database)));
        builder.Services.AddSingleton<ITuvimaIdPeopleRepository>(_people);
        builder.Services.AddSingleton<IExternalInvitationAcceptance>(_identity);
        builder.Services.AddSingleton<ITuvimaIdNameSync>(_names);
        builder.Services.AddSingleton<ITuvimaIdSync>(_sync);
        builder.Services.AddSingleton<ITuvimaIdAvailability>(_availability);
        builder.Services.AddSingleton(_transactions);
        builder.Services.AddSingleton<RecentSignInGuard>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<AuthenticationPolicyMutationGate>();
        builder.Services.AddSingleton<AuthenticationProviderConfigurationService>();
        builder.Services.AddSingleton(new DashboardAuthorityProjector(
            _accounts, new ProfileRepository(_database), profileAccess,
            new GrantAdminUnlockService(profileAccess, new StubProfilePins(), TimeProvider.System), decisions));
        var app = builder.Build();
        app.MapAuthenticationEndpoints();
        TuvimaIdSignInEndpoints.MapTuvimaIdSignInEndpoints(app);
        return app;
    }

    private void ConfigureGithub()
    {
        var core = _configuration.LoadCore();
        core.Auth.Mode = "Required";
        core.Auth.ExternalSignInEnabled = true;
        _configuration.SaveNetwork(new NetworkSettings { Remote = { PublicHostname = "https://library.example" } });
        core.Auth.ExternalProviders =
        [
            new ExternalAuthProviderSettings
            {
                Id = "github",
                Kind = ExternalAuthProviderKinds.OAuth,
                Enabled = true,
                DisplayName = "GitHub",
                Issuer = "https://github.com",
                ClientId = "client",
                AuthorizationEndpoint = "https://github.com/login/oauth/authorize",
                TokenEndpoint = "https://github.com/login/oauth/access_token",
                UserInformationEndpoint = "https://api.github.com/user",
            },
        ];
        _configuration.SaveCore(core);
        new AuthenticationProviderConfigurationService(_configuration).UpdateSecretAsync("github", "private-secret", clear: false, CancellationToken.None).GetAwaiter().GetResult();
    }

    private async Task<World> WorldAsync()
    {
        var shy = await _identity.BootstrapAdministratorAsync("shy@example.com", ShyPassword, "Shy", "setup-device", "Setup", "Dashboard");
        var household = (await _accounts.GetHouseholdIdAsync(_database, shy.Account.Id))!.Value;
        var now = DateTimeOffset.UtcNow;
        var momProfile = new Profile { Id = Guid.NewGuid(), DisplayName = "Mom", AvatarColor = "#7C4DFF", Role = ProfileRole.StandardUser, CreatedAt = now };
        var account = new Account
        {
            Id = Guid.NewGuid(),
            Email = "mom@example.com",
            NormalizedEmail = "MOM@EXAMPLE.COM",
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await _accounts.CreateAccountAsync(account, new TestGrant(account.Id, momProfile.Id, IsDefault: true, AdminEnabled: false), newProfile: momProfile, householdId: household);
        return new World(shy, (await _accounts.GetByIdAsync(account.Id))!);
    }

    private async Task<bool> IsAdministratorAsync(Guid accountId, Guid profileId)
    {
        var profile = await _accounts.GetActiveProfileAccessAsync(accountId, profileId);
        var authority = new RequestAuthority(PrincipalKind.Human, true, accountId, profileId, AccountEnabled: true).WithActiveProfile(profile);
        return authority.IsEffectiveAdministrator;
    }

    private static TuvimaIdSignInCompletion Verified(
        string subject,
        bool mfa,
        bool? emailMatch,
        string issuer = "https://id.test/",
        string purpose = ExternalIdentityTransactionPurposes.SignIn,
        Guid? accountId = null,
        Guid? sessionId = null,
        Guid? emailAccountId = null,
        string? invitationCode = null,
        string displayName = "Name") =>
        new(
            TuvimaIdSignInCompleteOutcomes.Verified,
            null,
            new TuvimaIdVerifiedSignIn(purpose, accountId, sessionId, issuer, subject, displayName, emailMatch, mfa, "/read", emailAccountId, invitationCode));

    private static CompleteTuvimaIdSignInRequest CompleteRequest() => new() { State = "state", Code = "code", BrowserBinding = "binding" };

    private static ExternalSessionRequest SessionRequest(string ticket) => new()
    {
        TransactionTicket = ticket,
        DeviceId = "laptop",
        DeviceName = "Laptop",
        Client = "Library Dashboard Tuvima ID",
        OriginalClientIngress = ClientIngressValues.HomeNetwork,
    };

    private static ClaimsPrincipal UserFor(AuthSession session) =>
        new(new ClaimsIdentity(
            [
                new Claim(TuvimaClaimTypes.PrincipalKind, PrincipalKind.Human.ToString()),
                new Claim(TuvimaClaimTypes.AccountId, session.AccountId.ToString("D")),
                new Claim(TuvimaClaimTypes.ActiveProfileId, session.ActiveProfileId.ToString("D")),
                new Claim(TuvimaClaimTypes.SessionId, session.Id.ToString("D")),
            ],
            "test"));

    private static JsonElement Body((int StatusCode, MemoryStream Body) response)
    {
        response.Body.Position = 0;
        using var document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }

    private async Task<(int StatusCode, MemoryStream Body)> GetAsync(string pattern)
    {
        var endpoint = Assert.Single(((IEndpointRouteBuilder)_app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>(), candidate =>
                candidate.RoutePattern.RawText == pattern &&
                candidate.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("GET") == true);
        var responseBody = new MemoryStream();
        var context = new DefaultHttpContext
        {
            RequestServices = _app.Services,
            Request = { Method = "GET", Path = pattern },
            Response = { Body = responseBody },
        };
        await endpoint.RequestDelegate!(context);
        return (context.Response.StatusCode, responseBody);
    }

    private Task<(int StatusCode, MemoryStream Body)> InvokeAsync(string pattern, object request, ClaimsPrincipal? user = null) =>
        InvokeBytesAsync(pattern, JsonSerializer.SerializeToUtf8Bytes(request, request.GetType()), user);

    private Task<(int StatusCode, MemoryStream Body)> InvokeJsonAsync(string pattern, string json, ClaimsPrincipal? user = null) =>
        InvokeBytesAsync(pattern, System.Text.Encoding.UTF8.GetBytes(json), user);

    private async Task<(int StatusCode, MemoryStream Body)> InvokeBytesAsync(string pattern, byte[] json, ClaimsPrincipal? user)
    {
        var endpoint = Assert.Single(((IEndpointRouteBuilder)_app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>(), candidate =>
                candidate.RoutePattern.RawText == pattern &&
                candidate.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);
        var requestBody = new MemoryStream(json);
        var responseBody = new MemoryStream();
        var context = new DefaultHttpContext
        {
            RequestServices = _app.Services,
            Request =
            {
                Method = "POST",
                Path = pattern,
                ContentType = "application/json",
                ContentLength = requestBody.Length,
                Body = requestBody,
            },
            Response = { Body = responseBody },
        };
        if (user is not null)
        {
            context.User = user;
        }

        context.Features.Set<IHttpRequestBodyDetectionFeature>(new RequestBodyDetectionFeature());
        await endpoint.RequestDelegate!(context);
        return (context.Response.StatusCode, responseBody);
    }

    private sealed record World(SessionIssueResult Shy, Account Mom);

    private sealed class RequestBodyDetectionFeature : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _current = now;

        public override DateTimeOffset GetUtcNow() => _current;

        public void Advance(TimeSpan duration) => _current += duration;
    }

    private sealed class FixedPolicy : IAuthenticationPolicyProvider
    {
        public AuthSettings GetCurrent() => new();
    }

    private sealed class SpyNameSync : ITuvimaIdNameSync
    {
        public List<(Guid AccountId, string Subject, string? Held)> Healed { get; } = [];

        public Task SyncProfileAsync(Guid profileId, CancellationToken ct = default) => Task.CompletedTask;

        public Task SyncIfDifferentAsync(Guid accountId, string issuer, string subject, string? nameTuvimaIdHolds, CancellationToken ct = default)
        {
            Healed.Add((accountId, subject, nameTuvimaIdHolds));
            return Task.CompletedTask;
        }
    }

    /// <summary>Answers what the test says about Tuvima ID being on.</summary>
    private sealed class SpyAvailability : ITuvimaIdAvailability
    {
        public TuvimaIdSignInAvailability SignIn { get; set; } = new();

        public Task<TuvimaIdSignInAvailability> GetSignInAsync(CancellationToken ct = default) => Task.FromResult(SignIn);

        public Task<TuvimaIdAccountResponse> GetForAccountAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(new TuvimaIdAccountResponse { SignIn = SignIn });

        public Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SpySync : ITuvimaIdSync
    {
        public int ChangesChecksRequested { get; private set; }

        public void RequestChangesCheck() => ChangesChecksRequested++;

        public Task<TuvimaIdSyncRun> RunDueWorkAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public TuvimaIdSyncHealth Health => new(false, 0, null);
    }

    /// <summary>A hand-written Tuvima ID service: answers what the test says, and records what it was asked.</summary>
    private sealed class SpyTuvimaIdSignIn : ITuvimaIdSignInService
    {
        public bool IsAvailable => true;

        public TuvimaIdSignInStart? LastStart { get; private set; }

        public TuvimaIdSignInCompletion Completion { get; set; } = new(TuvimaIdSignInCompleteOutcomes.StateInvalid, "Nothing was set up.");

        public Task<bool> AcceptsIdentityAsync(string provider, string issuer, bool verifiedByEngine, CancellationToken ct = default) =>
            Task.FromResult(verifiedByEngine && provider == TuvimaIdSignInRoutes.Provider && issuer == Issuer);

        public Task<BeginTuvimaIdSignInResponse> BeginAsync(TuvimaIdSignInStart start, CancellationToken ct = default)
        {
            LastStart = start;
            return Task.FromResult(new BeginTuvimaIdSignInResponse
            {
                Outcome = TuvimaIdSignInBeginOutcomes.Started,
                AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Aone",
                BrowserBinding = "binding",
            });
        }

        public Task<TuvimaIdSignInCompletion> CompleteAsync(string state, string? code, string? error, string browserBinding, CancellationToken ct = default) =>
            Task.FromResult(Completion);
    }
}
