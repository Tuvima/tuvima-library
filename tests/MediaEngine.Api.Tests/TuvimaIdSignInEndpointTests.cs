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
    private readonly SpyPlan _plan = new();
    private readonly AccountExternalLoginService _externalLogins;
    private readonly RaceLogins _logins;
    private readonly InvitationDoor _door;
    private readonly TuvimaIdMemberRule _memberRule;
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
        _logins = new RaceLogins(_externalLogins);
        _door = new InvitationDoor(_identity);
        _memberRule = new TuvimaIdMemberRule(new AccountExternalLoginRepository(_database), new IdentityRepository(_database));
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

    // ---- /auth/tuvima/begin and /auth/tuvima/link/begin -----------------------------------------------------------------------------

    [Fact]
    public async Task Begin_ForASignIn_PassesTheRequestOn_WithNoSessionAndNoAccount()
    {
        var response = await InvokeAsync(TuvimaIdSignInRoutes.Begin, new BeginTuvimaIdSignInRequest
        {
            CallbackOrigin = "http://192.168.1.20:5016",
            ReturnPath = "/read",
            ProfileName = "Sam",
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
    public async Task Begin_ForASignIn_AsksForTheChatPass_OnlyWhenThePlanNamesWatchChat()
    {
        var request = new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016" };

        _plan.Features = [TuvimaIdPlanFeatures.SignIn];
        await InvokeAsync(TuvimaIdSignInRoutes.Begin, request);
        Assert.False(_signIn.LastStart!.RequestChatPass);

        _plan.Features = [TuvimaIdPlanFeatures.SignIn, TuvimaIdPlanFeatures.WatchChat];
        await InvokeAsync(TuvimaIdSignInRoutes.Begin, request);
        Assert.True(_signIn.LastStart!.RequestChatPass);
    }

    [Fact]
    public async Task BeginLink_NeverAsksForTheChatPass_EvenWhenThePlanNamesWatchChat()
    {
        var world = await WorldAsync();
        _plan.Features = [TuvimaIdPlanFeatures.SignIn, TuvimaIdPlanFeatures.WatchChat];
        var mom = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "laptop", "Laptop", "Dashboard", ingress: ClientIngress.HomeNetwork);

        await InvokeAsync(TuvimaIdSignInRoutes.BeginLink, new BeginTuvimaIdSignInRequest { CallbackOrigin = "http://192.168.1.20:5016" }, UserFor(mom.Session));

        Assert.False(_signIn.LastStart!.RequestChatPass);
    }

    [Fact]
    public async Task Complete_HandsTheChatPassToTheDashboardInTheAnswer_AndKeepsItNowhereElse()
    {
        await WorldAsync();
        var expiresAt = DateTimeOffset.UtcNow.AddHours(6);
        _signIn.Completion = Verified("never-seen", mfa: false) with { ChatPass = new TuvimaIdChatPass("the-chat-pass-secret", expiresAt) };

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal("the-chat-pass-secret", body.GetProperty("chat_pass").GetString());
        Assert.Equal(expiresAt, body.GetProperty("chat_pass_expires_at").GetDateTimeOffset());
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            Assert.DoesNotContain("the-chat-pass-secret", reader.ReadToEnd(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Complete_WithNoChatPass_SaysNothingAboutOne()
    {
        await WorldAsync();
        _signIn.Completion = Verified("never-seen", mfa: false);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.False(body.TryGetProperty("chat_pass", out var pass) && pass.ValueKind == JsonValueKind.String);
    }

    [Fact]
    public async Task Complete_WhenTheServiceBeganTheSignInAgainWithoutChat_SendsTheBrowserOnToTheNewOne()
    {
        _signIn.Completion = new TuvimaIdSignInCompletion(
            TuvimaIdSignInCompleteOutcomes.RetryWithoutChat,
            Retry: new BeginTuvimaIdSignInResponse
            {
                Outcome = TuvimaIdSignInBeginOutcomes.Started,
                AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Atwo",
                BrowserBinding = "second-binding",
            });

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.RetryWithoutChat, body.GetProperty("outcome").GetString());
        Assert.Equal("https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Atwo", body.GetProperty("authorization_url").GetString());
        Assert.Equal("second-binding", body.GetProperty("browser_binding").GetString());
        Assert.False(body.TryGetProperty("transaction_ticket", out var ticket) && ticket.ValueKind == JsonValueKind.String);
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
        _signIn.Completion = Verified("private-id-1", mfa: true);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, body.GetProperty("outcome").GetString());
        Assert.Equal(TuvimaIdPersonStates.Known, body.GetProperty("person").GetString());
        Assert.False(body.TryGetProperty("email_match", out _), "No email is ever offered to Tuvima ID, so there is no email answer to hand on.");
        Assert.True(body.GetProperty("mfa").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("transaction_ticket").GetString()));
        Assert.DoesNotContain("private-id-1", body.GetRawText());
    }

    [Fact]
    public async Task Complete_ForAPersonNobodyLinked_SaysUnknown_AndCreatesNothing()
    {
        await WorldAsync();
        var accountsBefore = (await _accounts.GetAllAsync()).Count;
        _signIn.Completion = Verified("never-seen", mfa: false);

        var body = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));

        Assert.Equal(TuvimaIdPersonStates.Unknown, body.GetProperty("person").GetString());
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
        _signIn.Completion = Verified("private-id-1", mfa: true, issuer: "http://id.local/");

        var response = await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest());

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.InvalidToken, Body(response).GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Complete_ForALinkThatLostItsSession_AnswersSignInExpired_NotABare401()
    {
        _signIn.Completion = Verified("private-id-1", mfa: true, purpose: ExternalIdentityTransactionPurposes.Link, accountId: null, sessionId: null);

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
        _signIn.Completion = Verified("mom-private-id", mfa: false);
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
            tuvimaMfa: false, accountId: null, sessionId: null).Ticket;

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
            tuvimaMfa: true, accountId: null, sessionId: null).Ticket;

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
            tuvimaMfa: true, accountId: world.Mom.Id, sessionId: mom.Session.Id).Ticket;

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
            tuvimaMfa: true, accountId: world.Mom.Id, sessionId: mom.Session.Id).Ticket;

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(other.Session));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"));
    }

    // ---- one Tuvima ID covers a household (spec sign-in-without-email D3 and AC3) -----------------------------------------------------

    [Fact]
    public async Task TwoProfilesOfOneHousehold_ShareOneTuvimaId_AndChooseBetweenThemAfterSigningIn()
    {
        var world = await WorldAsync();
        var kid = await AddUserAsync("kid@example.com", "Kid", ProfileRole.RestrictedProfile, await HouseholdOfAsync(world.Mom));
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");

        var response = await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("household-id", mfa: false)));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var session = Body(response);
        Assert.Equal(world.Mom.Id, session.GetProperty("account_id").GetGuid());
        Assert.True(session.GetProperty("choose_profile").GetBoolean(), "The household's profile choice is what appears, not a profile.");
        Assert.Equal(
            new[] { world.Shy.Profile.Id, world.Mom.ProfileId, kid.ProfileId }.Order(),
            (await _accounts.GetProfileIdsAsync(world.Mom.Id)).Order());

        // The one sign-in opens Mom's profile and the Kids profile in turn, with no second sign-in.
        var token = session.GetProperty("session_token").GetString()!;
        var asKid = await _identity.SwitchActiveProfileAsync(token, kid.ProfileId, null, currentIngress: ClientIngress.HomeNetwork);
        Assert.Equal(kid.ProfileId, asKid.ActiveProfile.Id);
        var asMom = await _identity.SwitchActiveProfileAsync(token, world.Mom.ProfileId, null, currentIngress: ClientIngress.HomeNetwork);
        Assert.Equal(world.Mom.ProfileId, asMom.ActiveProfile.Id);
    }

    [Fact]
    public async Task ASecondHousehold_SignedInThroughItsOwnTuvimaId_NeverSeesTheFirstHouseholdsProfiles_AndCannotTakeItsId()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        var neighbour = await AddUserAsync("neighbour@example.com", "Neighbour", ProfileRole.StandardUser, householdId: null, newHouseholdName: "Neighbours");
        await _externalLogins.LinkAsync(neighbour.Id, TuvimaIdSignInRoutes.Provider, Issuer, "neighbour-id", null, "Neighbour");

        var response = await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("neighbour-id", mfa: true)));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        var session = Body(response);
        Assert.Equal(neighbour.Id, session.GetProperty("account_id").GetGuid());
        Assert.Equal([neighbour.ProfileId], await _accounts.GetProfileIdsAsync(neighbour.Id));
        foreach (var other in new[] { world.Shy.Profile.Id, world.Mom.ProfileId })
        {
            Assert.False(await _accounts.HasProfileAccessAsync(neighbour.Id, other));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _identity.SwitchActiveProfileAsync(
                session.GetProperty("session_token").GetString()!, other, null, currentIngress: ClientIngress.HomeNetwork));
        }

        // The neighbour cannot take the first household's Tuvima ID, and the refusal does not say whose it is.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _externalLogins.LinkAsync(neighbour.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Neighbour"));
        Assert.Equal(AccountExternalLoginService.AlreadyLinkedMessage, refused.Message);
        Assert.Equal(world.Mom.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "household-id"))!.AccountId);
    }

    [Fact]
    public async Task ATuvimaIdNoHouseholdLinked_GetsTheUnlinkedAnswer_AndNoSessionOpens()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        var sessionsBefore = (await _identity.GetSessionsAsync(world.Mom.Id)).Count;
        _signIn.Completion = Verified("stranger-id", mfa: true);

        var completed = Body(await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest()));
        var response = await InvokeAsync("/auth/external-session", SessionRequest(completed.GetProperty("transaction_ticket").GetString()!));

        Assert.Equal(TuvimaIdPersonStates.Unknown, completed.GetProperty("person").GetString());
        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Equal(sessionsBefore, (await _identity.GetSessionsAsync(world.Mom.Id)).Count);
    }

    [Fact]
    public async Task KidsLimitsHold_WhenAHouseholdsTuvimaIdOpensAKidsProfile()
    {
        var world = await WorldAsync();
        var kid = await AddUserAsync("kid@example.com", "Kid", ProfileRole.RestrictedProfile, await HouseholdOfAsync(world.Mom));
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        var session = Body(await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("household-id", mfa: true))));

        var asKid = await _identity.SwitchActiveProfileAsync(
            session.GetProperty("session_token").GetString()!, kid.ProfileId, null, currentIngress: ClientIngress.HomeNetwork);

        var access = await _accounts.GetActiveProfileAccessAsync(world.Mom.Id, asKid.ActiveProfile.Id);
        Assert.Equal(ProfileRole.RestrictedProfile, access!.Role);
        Assert.False(await IsAdministratorAsync(world.Mom.Id, kid.ProfileId));
        Assert.True(new RequestAuthority(PrincipalKind.Human, true, world.Mom.Id, kid.ProfileId, AccountEnabled: true).WithActiveProfile(access).ActiveProfileIsRestricted);
    }

    [Fact]
    public async Task AKidsProfile_CannotLinkTheHouseholdsTuvimaId()
    {
        var world = await WorldAsync();
        var kid = await AddUserAsync("kid@example.com", "Kid", ProfileRole.RestrictedProfile, await HouseholdOfAsync(world.Mom));
        var kidSession = await _identity.CreateExternalSessionAsync(kid.Id, "google", "tablet", "Tablet", "Dashboard", ingress: ClientIngress.HomeNetwork);
        var ticket = _transactions.BeginVerified(
            ExternalIdentityTransactionPurposes.Link, TuvimaIdSignInRoutes.Provider, Issuer, "kid-id", "Kid",
            tuvimaMfa: true, accountId: kid.Id, sessionId: kidSession.Session.Id).Ticket;

        var response = await InvokeAsync("/auth/external-link", new LinkAccountExternalLoginRequest { TransactionTicket = ticket }, UserFor(kidSession.Session));

        Assert.Equal(StatusCodes.Status409Conflict, response.StatusCode);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "kid-id"));
    }

    [Fact]
    public async Task AHouseholdKeepsOneTuvimaId_AndWhoeverLinksTheSameOneAgainBecomesTheProfileItOpens()
    {
        var world = await WorldAsync();
        // Mom can still sign in away without the household's Tuvima ID, so it may move to Shy.
        await _identity.SetTemporaryPasswordAsync(world.Mom.Id, ShyPassword, DateTimeOffset.UtcNow.AddDays(1), mustChange: false);
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "another-id", null, "Shy"));
        Assert.Equal(AccountExternalLoginService.HouseholdAlreadyLinkedMessage, refused.Message);
        Assert.Null(await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "another-id"));

        // Shy links the household's own Tuvima ID again, from their profile: it now opens Shy's profile, and still only one link exists.
        var moved = await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy");
        Assert.Equal(world.Shy.Account.Id, moved.AccountId);
        Assert.Equal(world.Shy.Account.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "household-id"))!.AccountId);
        Assert.Empty(await _externalLogins.GetByAccountAsync(world.Mom.Id));
        Assert.Single(await _externalLogins.GetByAccountAsync(world.Shy.Account.Id));
    }

    [Fact]
    public async Task MovingTheHouseholdsTuvimaId_IsRefused_WhenItsHolderHasNoOtherWayToSignInAway()
    {
        var world = await WorldAsync();
        var linked = await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        var momSession = await _identity.CreateExternalSessionAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy"));

        Assert.Equal(AccountExternalLoginService.HolderNeedsAnotherSignInMessage, refused.Message);
        Assert.Equal(linked.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "household-id"))!.Id);
        Assert.Equal(world.Mom.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "household-id"))!.AccountId);
        Assert.Null((await new IdentityRepository(_database).GetSessionByIdAsync(momSession.Session.Id))!.RevokedAt);
    }

    [Fact]
    public async Task MovingTheHouseholdsTuvimaId_EndsThePreviousHoldersTuvimaIdSignIns_AndNoOthers()
    {
        var world = await WorldAsync();
        await _identity.SetTemporaryPasswordAsync(world.Mom.Id, ShyPassword, DateTimeOffset.UtcNow.AddDays(1), mustChange: false);
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        var viaTuvimaId = await _identity.CreateExternalSessionAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote);
        var viaOtherProvider = await _identity.CreateExternalSessionAsync(world.Mom.Id, "google", "tablet", "Tablet", "Dashboard", ingress: ClientIngress.HomeNetwork);

        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy");

        var sessions = new IdentityRepository(_database);
        var ended = (await sessions.GetSessionByIdAsync(viaTuvimaId.Session.Id))!;
        Assert.NotNull(ended.RevokedAt);
        Assert.Equal(AccountExternalLoginRepository.LinkMovedSessionReason, ended.RevokedReason);
        Assert.Null((await sessions.GetSessionByIdAsync(viaOtherProvider.Session.Id))!.RevokedAt);
    }

    [Fact]
    public async Task AdministratorProfiles_StillAskForTheirPinAway_ForSomeoneSignedInWithTheHouseholdsTuvimaId()
    {
        var world = await WorldAsync();
        await _identity.SetTemporaryPasswordAsync(world.Mom.Id, ShyPassword, DateTimeOffset.UtcNow.AddDays(1), mustChange: false);
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        var away = await _identity.CreateExternalSessionAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.Remote);
        var shyProfile = world.Shy.Profile.Id;

        var noPin = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _identity.SwitchActiveProfileAsync(away.PlaintextToken, shyProfile, null, currentIngress: ClientIngress.Remote));
        Assert.Equal(FirstPartyIdentityService.AdministratorNeedsPinAwayMessage, noPin.Message);

        await _identity.SetProfilePinAsync(shyProfile, "2468");
        await Assert.ThrowsAsync<ProfilePinRequiredException>(() =>
            _identity.SwitchActiveProfileAsync(away.PlaintextToken, shyProfile, null, currentIngress: ClientIngress.Remote));
        var switched = await _identity.SwitchActiveProfileAsync(away.PlaintextToken, shyProfile, "2468", currentIngress: ClientIngress.Remote);
        Assert.Equal(shyProfile, switched.ActiveProfile.Id);
    }

    // ---- the linked profile: the one profile a Tuvima ID stands for (contract 4.5 rule 5, Tuvima reply 2026-12-04) --------------------------

    [Fact]
    public async Task TheLinkedProfile_IsRecordedWithTheLink_AndMovingTheLinkChangesIt()
    {
        var world = await WorldAsync();
        await _identity.SetTemporaryPasswordAsync(world.Mom.Id, ShyPassword, DateTimeOffset.UtcNow.AddDays(1), mustChange: false);

        var linked = await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");

        Assert.Equal(world.Mom.ProfileId, linked.LinkedProfileId);
        Assert.Equal(world.Mom.ProfileId, Assert.Single(await _externalLogins.GetByAccountAsync(world.Mom.Id)).LinkedProfileId);

        var moved = await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy");

        Assert.Equal(world.Shy.Profile.Id, moved.LinkedProfileId);
        Assert.Equal(world.Shy.Profile.Id, Assert.Single(await _externalLogins.GetByAccountAsync(world.Shy.Account.Id)).LinkedProfileId);
    }

    [Fact]
    public async Task ChoosingAnotherProfileAfterATuvimaIdSignIn_NeverGrantsAdministrator_EvenForAnAdministratorProfileWithAPin()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        await _identity.SetProfilePinAsync(world.Shy.Profile.Id, "2468");
        var signedIn = Body(await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("mom-private-id", mfa: true))));
        var token = signedIn.GetProperty("session_token").GetString()!;
        var sessionId = signedIn.GetProperty("session_id").GetGuid();

        // Mom picks Shy's administrator profile and gives its PIN: the PIN prompt is unchanged, and it opens the profile.
        var switched = await _identity.SwitchActiveProfileAsync(token, world.Shy.Profile.Id, "2468", currentIngress: ClientIngress.HomeNetwork);
        Assert.Equal(world.Shy.Profile.Id, switched.ActiveProfile.Id);

        // The session acts as a normal member of that profile: the Engine's authority and the Dashboard's both withhold the administrator powers.
        Assert.False((await AuthorityAsync(world.Mom.Id, world.Shy.Profile.Id, sessionId)).IsEffectiveAdministrator);
        Assert.False((await ProjectedAsync(world.Mom.Id, world.Shy.Profile.Id, sessionId)).EffectiveAdministrator);

        // The same profile reached by a session no Tuvima ID opened is still an administrator's.
        Assert.True((await AuthorityAsync(world.Mom.Id, world.Shy.Profile.Id, sessionId, tuvimaIdSession: false)).IsEffectiveAdministrator);
    }

    [Fact]
    public async Task TheLinkedProfile_KeepsAdministratorPowers_WhenItHoldsTheRoleAndSignedInWithTwoStep()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", null, "Shy");
        var signedIn = Body(await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("shy-private-id", mfa: true))));
        var sessionId = signedIn.GetProperty("session_id").GetGuid();

        Assert.True((await AuthorityAsync(world.Shy.Account.Id, world.Shy.Profile.Id, sessionId)).IsEffectiveAdministrator);
        Assert.True((await ProjectedAsync(world.Shy.Account.Id, world.Shy.Profile.Id, sessionId)).EffectiveAdministrator);
    }

    [Fact]
    public async Task WhenTheLinkMovesToAnotherPerson_AdministratorPowersMoveWithIt_AndStayWithThatProfilesOwnRole()
    {
        var world = await WorldAsync();
        await _identity.SetTemporaryPasswordAsync(world.Mom.Id, ShyPassword, DateTimeOffset.UtcNow.AddDays(1), mustChange: false);
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom");
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy");
        var signedIn = Body(await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("household-id", mfa: true))));
        var sessionId = signedIn.GetProperty("session_id").GetGuid();

        // The account the sign-in opens is now Shy's, the linked profile is Shy's, and Shy's administrator role stands.
        Assert.Equal(world.Shy.Account.Id, signedIn.GetProperty("account_id").GetGuid());
        Assert.True((await AuthorityAsync(world.Shy.Account.Id, world.Shy.Profile.Id, sessionId)).IsEffectiveAdministrator);
        // Mom's profile is a member's whichever way it is reached.
        Assert.False((await AuthorityAsync(world.Shy.Account.Id, world.Mom.ProfileId, sessionId)).IsEffectiveAdministrator);
    }

    [Fact]
    public async Task ALinkWithNoRecordedProfile_GrantsNobodyAdministratorPowers()
    {
        var world = await WorldAsync();
        await new AccountExternalLoginRepository(_database).InsertAsync(new AccountExternalLogin
        {
            Id = Guid.NewGuid(),
            AccountId = world.Shy.Account.Id,
            Provider = TuvimaIdSignInRoutes.Provider,
            Issuer = Issuer,
            Subject = "shy-private-id",
            LinkedProfileId = null,
        });
        var signedIn = Body(await InvokeAsync("/auth/external-session", SessionRequest(SignInTicket("shy-private-id", mfa: true))));

        Assert.False((await AuthorityAsync(world.Shy.Account.Id, world.Shy.Profile.Id, signedIn.GetProperty("session_id").GetGuid())).IsEffectiveAdministrator);
    }

    // ---- from an invitation: begin ------------------------------------------------------------------------------------------------------------

    private const string InvitationCodeText = "WD5N8RB3CJ";

    [Fact]
    public async Task InvitationBegin_NamesTheInvitedProfile_PassesTheCodeOn_AndUsesNothingUp()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.BeginInvitation, new BeginTuvimaIdInvitationRequest
        {
            Code = "wd5n8-rb3cj",
            CallbackOrigin = "http://192.168.1.20:5016",
            ReturnPath = "/invite/" + InvitationCodeText,
            OriginalClientIngress = ClientIngressValues.HomeNetwork,
        });

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, Body(response).GetProperty("outcome").GetString());
        var start = Assert.IsType<TuvimaIdSignInStart>(_signIn.LastStart);
        Assert.Equal(ExternalIdentityTransactionPurposes.Invitation, start.Purpose);
        Assert.Equal(InvitationCodeText, start.InvitationCode);
        Assert.Equal("Mom", start.ProfileName); // the invited profile's own name, looked up here
        Assert.Null(start.InviteRef);
        Assert.Null(start.AccountId);
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText)); // not used up
    }

    [Fact]
    public async Task InvitationBegin_IgnoresAnyNameTheBrowserSends_AndPassesTheEmailedReference()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);

        var response = await InvokeJsonAsync(
            TuvimaIdSignInRoutes.BeginInvitation,
            $$"""{"code":"{{InvitationCodeText}}","callback_origin":"http://192.168.1.20:5016","profile_name":"Somebody else","invite_ref":"inv_abc123","original_client_ingress":"home_network"}""");

        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, Body(response).GetProperty("outcome").GetString());
        var start = Assert.IsType<TuvimaIdSignInStart>(_signIn.LastStart);
        Assert.Equal("Mom", start.ProfileName);
        Assert.Equal("inv_abc123", start.InviteRef);
    }

    [Theory]
    [InlineData("AAAAAAAAAA")]
    [InlineData("nonsense")]
    [InlineData("")]
    public async Task InvitationBegin_WithAWrongCode_SaysSo_AndPushesNothing(string code)
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.BeginInvitation, new BeginTuvimaIdInvitationRequest
        {
            Code = code,
            CallbackOrigin = "http://192.168.1.20:5016",
            OriginalClientIngress = ClientIngressValues.HomeNetwork,
        });

        Assert.Equal(TuvimaIdSignInBeginOutcomes.InvitationInvalid, Body(response).GetProperty("outcome").GetString());
        Assert.Null(_signIn.LastStart);
    }

    [Fact]
    public async Task InvitationBegin_ForAnAccountThatAlreadyHasAPassword_SaysTheInvitationIsInvalid()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Shy.Account.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.BeginInvitation, new BeginTuvimaIdInvitationRequest
        {
            Code = InvitationCodeText,
            CallbackOrigin = "http://192.168.1.20:5016",
            OriginalClientIngress = ClientIngressValues.HomeNetwork,
        });

        Assert.Equal(TuvimaIdSignInBeginOutcomes.InvitationInvalid, Body(response).GetProperty("outcome").GetString());
        Assert.Null(_signIn.LastStart);
    }

    [Fact]
    public async Task InvitationBegin_FromOutside_WhileAwayFromHomeAccessIsOff_IsRefused_AndPushesNothing()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.BeginInvitation, new BeginTuvimaIdInvitationRequest
        {
            Code = InvitationCodeText,
            CallbackOrigin = "https://library.example",
            OriginalClientIngress = ClientIngressValues.Outside,
        });

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Null(_signIn.LastStart);
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task InvitationBegin_FromOutside_WhileAwayFromHomeAccessIsOn_Starts()
    {
        var world = await WorldAsync();
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.BeginInvitation, new BeginTuvimaIdInvitationRequest
        {
            Code = InvitationCodeText,
            CallbackOrigin = "https://library.example",
            OriginalClientIngress = ClientIngressValues.Outside,
        });

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.NotNull(_signIn.LastStart);
    }

    // ---- from an invitation: complete and accept --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Complete_ForAnInvitation_KeepsTheCodeInTheOneTimeTicket_NotInTheAnswer()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);
        _signIn.Completion = new TuvimaIdSignInCompletion(
            TuvimaIdSignInCompleteOutcomes.Verified, null,
            new TuvimaIdVerifiedSignIn(ExternalIdentityTransactionPurposes.Invitation, null, null, Issuer, "mom-private-id", "Mom", false, "/invite/x", InvitationCodeText));

        var completed = await InvokeAsync(TuvimaIdSignInRoutes.Complete, CompleteRequest());

        var body = Body(completed);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, body.GetProperty("outcome").GetString());
        Assert.DoesNotContain(InvitationCodeText, body.GetRawText(), StringComparison.Ordinal);
        var accepted = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(body.GetProperty("transaction_ticket").GetString()!));
        Assert.Equal(StatusCodes.Status200OK, accepted.StatusCode);
    }

    [Fact]
    public async Task Accept_LinksTheHousehold_UsesTheCodeUp_OpensTheSession_AndSendsTheName()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);

        var accepted = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("mom-private-id", mfa: false)));

        Assert.Equal(StatusCodes.Status200OK, accepted.StatusCode);
        Assert.Equal(world.Mom.Id, Body(accepted).GetProperty("account_id").GetGuid());
        var link = Assert.Single(await _externalLogins.GetByAccountAsync(world.Mom.Id));
        Assert.Equal(TuvimaIdSignInRoutes.Provider, link.Provider);
        Assert.Equal(world.Mom.ProfileId, link.LinkedProfileId);
        Assert.Null(await _identity.FindInvitationAsync(InvitationCodeText));
        Assert.Equal([(world.Mom.Id, "mom-private-id")], _names.Healed);
    }

    [Fact]
    public async Task Accept_WithATicketThatIsNotAnInvitationOne_IsRefused_AndLinksNothing()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(SignInTicket("mom-private-id", mfa: false)));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Empty(await _externalLogins.GetByAccountAsync(world.Mom.Id));
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task Accept_TheSameTicketTwice_WorksOnlyOnce()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);
        var ticket = InvitationTicket("mom-private-id", mfa: false);

        var first = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(ticket));
        var second = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, second.StatusCode);
    }

    [Fact]
    public async Task Accept_WithATuvimaIdAlreadyLinkedHere_AnswersConflict_AndUsesNothingUp()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Shy");
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("mom-private-id", mfa: true)));

        Assert.Equal(StatusCodes.Status409Conflict, response.StatusCode);
        Assert.Empty(await _externalLogins.GetByAccountAsync(world.Mom.Id));
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task Accept_WhenTheHouseholdsMemberHoldsThisTuvimaIdAMomentLater_AnswersConflict_AndNeverMovesItOrEndsTheirSignIns()
    {
        var world = await WorldAsync();
        // Shy can still sign in away without it, so a plain link would have moved it to Mom.
        var held = await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Shy");
        var shyTuvimaIdSession = await _identity.CreateExternalSessionAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, "phone", "Phone", "Dashboard", ingress: ClientIngress.HomeNetwork);
        await InviteAsync(world.Mom.Id);
        _logins.HideResolve = true; // the race: nobody held it when the first check looked

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("mom-private-id", mfa: true)));

        Assert.Equal(StatusCodes.Status409Conflict, response.StatusCode);
        var still = (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id"))!;
        Assert.Equal(held.Id, still.Id);
        Assert.Equal(world.Shy.Account.Id, still.AccountId);
        Assert.Empty(await _externalLogins.GetByAccountAsync(world.Mom.Id));
        Assert.Empty(_logins.Unlinked);
        Assert.Null((await new IdentityRepository(_database).GetSessionByIdAsync(shyTuvimaIdSession.Session.Id))!.RevokedAt);
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task Accept_WhenTheInvitedProfileAlreadyHoldsThisTuvimaIdAMomentLater_AnswersConflict_AndKeepsTheLink()
    {
        var world = await WorldAsync();
        var held = await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");
        await InviteAsync(world.Mom.Id);
        _logins.HideResolve = true;

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("mom-private-id", mfa: true)));

        Assert.Equal(StatusCodes.Status409Conflict, response.StatusCode);
        Assert.Equal(held.Id, Assert.Single(await _externalLogins.GetByAccountAsync(world.Mom.Id)).Id);
        Assert.Empty(_logins.Unlinked);
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task LinkingForAnInvitation_NeverMovesOrReusesAnExistingLink()
    {
        var world = await WorldAsync();
        var held = await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy");

        var movedRefused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom", requireNewLink: true));
        var sameRefused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Shy", requireNewLink: true));

        Assert.Equal(AccountExternalLoginService.AlreadyLinkedMessage, movedRefused.Message);
        Assert.Equal(AccountExternalLoginService.AlreadyLinkedMessage, sameRefused.Message);
        Assert.Equal(world.Shy.Account.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "household-id"))!.AccountId);
        Assert.Equal(held.Id, (await _externalLogins.ResolveAsync(TuvimaIdSignInRoutes.Provider, Issuer, "household-id"))!.Id);
    }

    [Fact]
    public async Task LinkingForAnInvitation_WhenTheHouseholdHasNoTuvimaId_MakesANewLink()
    {
        var world = await WorldAsync();

        var made = await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "household-id", null, "Mom", requireNewLink: true);

        Assert.Equal(world.Mom.Id, made.AccountId);
        Assert.Equal(made.Id, Assert.Single(await _externalLogins.GetByAccountAsync(world.Mom.Id)).Id);
    }

    [Fact]
    public async Task Accept_WhenTheInvitationDisappearsWhileAccepting_AnswersNotFound_NotAServerError()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);
        _door.ThrowKeyNotFound = true;

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("mom-private-id", mfa: false)));

        Assert.Equal(StatusCodes.Status404NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Accept_WhenTheHouseholdAlreadyHasAnotherTuvimaId_AnswersConflict_AndUsesNothingUp()
    {
        var world = await WorldAsync();
        await _externalLogins.LinkAsync(world.Shy.Account.Id, TuvimaIdSignInRoutes.Provider, Issuer, "shy-private-id", null, "Shy");
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("mom-private-id", mfa: true)));

        Assert.Equal(StatusCodes.Status409Conflict, response.StatusCode);
        Assert.Empty(await _externalLogins.GetByAccountAsync(world.Mom.Id));
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task Accept_ForAnAdministrator_NeedsTwoStep_AndChangesNothingWithout()
    {
        var world = await WorldAsync();
        var second = await AddUserAsync("second@example.com", "Second", ProfileRole.StandardUser, householdId: null, newHouseholdName: "Second household");
        await InviteAsync(second.Id);

        var refused = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("second-private-id", mfa: false)));

        Assert.Equal(StatusCodes.Status403Forbidden, refused.StatusCode);
        Assert.Equal(TuvimaIdAdministratorGate.Code, Body(refused).GetProperty("code").GetString());
        Assert.Empty(await _externalLogins.GetByAccountAsync(second.Id));
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));

        var withTwoStep = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("second-private-id", mfa: true)));
        Assert.Equal(StatusCodes.Status200OK, withTwoStep.StatusCode);
    }

    [Fact]
    public async Task Accept_WhenTheInvitationWasUsedUpMeanwhile_IsRefused_AndLinksNothing()
    {
        var world = await WorldAsync();
        await InviteAsync(world.Mom.Id);
        var ticket = InvitationTicket("mom-private-id", mfa: false);
        var invitation = (await _accounts.GetActiveInvitationAsync(InvitationCode.Hash(InvitationCodeText), DateTimeOffset.UtcNow))!;
        await _accounts.ConsumeInvitationAsync(invitation.Id, DateTimeOffset.UtcNow);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(ticket));

        Assert.Equal(StatusCodes.Status401Unauthorized, response.StatusCode);
        Assert.Empty(await _externalLogins.GetByAccountAsync(world.Mom.Id));
    }

    [Fact]
    public async Task Accept_ForAKidsProfile_IsRefused_AndUsesNothingUp()
    {
        var world = await WorldAsync();
        var kid = await AddUserAsync("kid@example.com", "Kid", ProfileRole.RestrictedProfile, await HouseholdOfAsync(world.Mom));
        await InviteAsync(kid.Id);

        var response = await InvokeAsync(TuvimaIdSignInRoutes.AcceptInvitation, SessionRequest(InvitationTicket("kid-private-id", mfa: true)));

        Assert.NotEqual(StatusCodes.Status200OK, response.StatusCode);
        Assert.Empty(await _externalLogins.GetByAccountAsync(kid.Id));
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    [Fact]
    public async Task Accept_FromOutside_WorksForAPersonWhoIsNotAnAdministrator_BecauseTuvimaIdSignedThemIn()
    {
        var world = await WorldAsync();
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });
        await InviteAsync(world.Mom.Id);

        var response = await InvokeAsync(
            TuvimaIdSignInRoutes.AcceptInvitation,
            SessionRequest(InvitationTicket("mom-private-id", mfa: false), ClientIngressValues.Outside));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Single(await _externalLogins.GetByAccountAsync(world.Mom.Id));
    }

    [Fact]
    public async Task Accept_FromOutside_ForAThisComputerOnlyAccount_IsRefusedWithTheStableCode_AndChangesNothing()
    {
        var world = await WorldAsync();
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });
        var local = await AddThisComputerOnlyUserAsync("local@example.com", await HouseholdOfAsync(world.Mom));
        await InviteAsync(local.Id);

        var response = await InvokeAsync(
            TuvimaIdSignInRoutes.AcceptInvitation,
            SessionRequest(InvitationTicket("local-private-id", mfa: true), ClientIngressValues.Outside));

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Equal(OutsideSignInRefusedException.Code, Body(response).GetProperty("code").GetString());
        Assert.Empty(await _externalLogins.GetByAccountAsync(local.Id));
        Assert.NotNull(await _identity.FindInvitationAsync(InvitationCodeText));
    }

    // ---- outside the home: a Tuvima ID sign-in secures a non-administrator (owner decision, 2026-12-03) ----------------------------------------

    [Fact]
    public async Task ExternalSession_FromOutside_ForALinkedNonAdministrator_OpensWhenTheEngineVerifiedTheTuvimaId()
    {
        var world = await WorldAsync();
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });
        await _externalLogins.LinkAsync(world.Mom.Id, TuvimaIdSignInRoutes.Provider, Issuer, "mom-private-id", null, "Mom");

        var response = await InvokeAsync(
            "/auth/external-session",
            SessionRequest(SignInTicket("mom-private-id", mfa: false), ClientIngressValues.Outside));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
    }

    [Fact]
    public async Task ExternalSession_FromOutside_ForAnAdministrator_StillNeedsAPasswordOrPasskey()
    {
        var world = await WorldAsync();
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });
        var second = await AddUserAsync("second@example.com", "Second", ProfileRole.StandardUser, householdId: null, newHouseholdName: "Second household");
        await _externalLogins.LinkAsync(second.Id, TuvimaIdSignInRoutes.Provider, Issuer, "second-private-id", null, "Second");

        var response = await InvokeAsync(
            "/auth/external-session",
            SessionRequest(SignInTicket("second-private-id", mfa: true), ClientIngressValues.Outside));

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
        Assert.Equal(OutsideSignInRefusedException.Code, Body(response).GetProperty("code").GetString());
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
        builder.Services.AddSingleton<IAccountExternalLoginService>(_logins);
        builder.Services.AddSingleton<ISelfServiceAuthorizationService>(decisions);
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new RequestAuthorityResolver(_accounts, new ApplicationRepository(_database)));
        builder.Services.AddSingleton<ITuvimaIdSignInService>(_signIn);
        builder.Services.AddSingleton<ITuvimaIdPlan>(_plan);
        builder.Services.AddSingleton<IExternalInvitationAcceptance>(_door);
        builder.Services.AddSingleton(new TuvimaIdProfileHints(_accounts, new ProfileRepository(_database)));
        builder.Services.AddSingleton<ITuvimaIdNameSync>(_names);
        builder.Services.AddSingleton(_transactions);
        builder.Services.AddSingleton<RecentSignInGuard>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<AuthenticationPolicyMutationGate>();
        builder.Services.AddSingleton<AuthenticationProviderConfigurationService>();
        builder.Services.AddSingleton(new DashboardAuthorityProjector(
            _accounts, new ProfileRepository(_database), profileAccess,
            new GrantAdminUnlockService(profileAccess, new StubProfilePins(), TimeProvider.System), decisions, _memberRule));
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
        _configuration.SaveNetwork(new NetworkSettings { Remote = { ConnectionMode = NetworkConnectionModes.Custom, PublicHostname = "https://library.example" } });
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
            SignInName = "mom@example.com",
            NormalizedSignInName = "MOM@EXAMPLE.COM",
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await _accounts.CreateAccountAsync(account, new TestGrant(account.Id, momProfile.Id, IsDefault: true, AdminEnabled: false), newProfile: momProfile, householdId: household);
        return new World(shy, (await _accounts.GetByIdAsync(account.Id))!);
    }

    /// <summary>A person with a sign-in of their own, in the given household (or a new one named <paramref name="newHouseholdName"/>).</summary>
    private async Task<Account> AddUserAsync(string signInName, string displayName, ProfileRole role, Guid? householdId, string? newHouseholdName = null)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new Profile { Id = Guid.NewGuid(), DisplayName = displayName, AvatarColor = "#7C4DFF", Role = role, CreatedAt = now };
        var account = new Account
        {
            Id = Guid.NewGuid(),
            SignInName = signInName,
            NormalizedSignInName = signInName.ToUpperInvariant(),
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await _accounts.CreateAccountAsync(
            account, new TestGrant(account.Id, profile.Id, IsDefault: true, AdminEnabled: false),
            newProfile: profile, householdId: householdId, newHouseholdName: newHouseholdName);
        return (await _accounts.GetByIdAsync(account.Id))!;
    }

    private async Task<Account> AddThisComputerOnlyUserAsync(string signInName, Guid householdId)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new Profile { Id = Guid.NewGuid(), DisplayName = "Local", AvatarColor = "#7C4DFF", Role = ProfileRole.StandardUser, CreatedAt = now };
        var account = new Account
        {
            Id = Guid.NewGuid(),
            SignInName = signInName,
            NormalizedSignInName = signInName.ToUpperInvariant(),
            IsEnabled = true,
            AuthorizationVersion = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
        account.MarkThisComputerOnly();
        await _accounts.CreateAccountAsync(
            account, new TestGrant(account.Id, profile.Id, IsDefault: true, AdminEnabled: false), newProfile: profile, householdId: householdId);
        return (await _accounts.GetByIdAsync(account.Id))!;
    }

    private Task InviteAsync(Guid accountId) =>
        _accounts.InsertInvitationAsync(new AccountInvitation
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            TokenHash = InvitationCode.Hash(InvitationCodeText),
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
        });

    private string InvitationTicket(string subject, bool mfa) => _transactions.BeginVerified(
        ExternalIdentityTransactionPurposes.Invitation, TuvimaIdSignInRoutes.Provider, Issuer, subject, "Name", mfa, accountId: null, sessionId: null,
        invitationCode: InvitationCodeText).Ticket;

    private async Task<Guid> HouseholdOfAsync(Account account) => (await _accounts.GetHouseholdIdAsync(_database, account.Id))!.Value;

    private string SignInTicket(string subject, bool mfa) => _transactions.BeginVerified(
        ExternalIdentityTransactionPurposes.SignIn, TuvimaIdSignInRoutes.Provider, Issuer, subject, "Name", mfa, accountId: null, sessionId: null).Ticket;

    /// <summary>The Engine's authority for a request in the session, built the way the authentication handler builds its claims.</summary>
    private async Task<RequestAuthority> AuthorityAsync(Guid accountId, Guid profileId, Guid sessionId, bool? tuvimaIdSession = null)
    {
        var stamp = (await new IdentityRepository(_database).GetSessionByIdAsync(sessionId))!.SecurityStamp;
        var claims = new List<Claim>
        {
            new(TuvimaClaimTypes.PrincipalKind, PrincipalKind.Human.ToString()),
            new(TuvimaClaimTypes.AccountId, accountId.ToString("D")),
            new(TuvimaClaimTypes.ActiveProfileId, profileId.ToString("D")),
            new(TuvimaClaimTypes.SessionId, sessionId.ToString("D")),
        };
        if (tuvimaIdSession ?? TuvimaIdMemberRule.IsTuvimaIdSession(stamp))
        {
            claims.Add(new Claim(TuvimaClaimTypes.TuvimaIdSession, "true"));
            if (await _memberRule.IsOtherThanLinkedProfileAsync(accountId, profileId))
            {
                claims.Add(new Claim(TuvimaClaimTypes.TuvimaIdMemberOnly, "true"));
            }
        }

        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return await new RequestAuthorityResolver(_accounts, new ApplicationRepository(_database)).ResolveAsync(context);
    }

    private Task<DashboardAuthorityResponse> ProjectedAsync(Guid accountId, Guid profileId, Guid sessionId) =>
        _app.Services.GetRequiredService<DashboardAuthorityProjector>().ProjectAsync(accountId, profileId, sessionId);

    private async Task<bool> IsAdministratorAsync(Guid accountId, Guid profileId)
    {
        var profile = await _accounts.GetActiveProfileAccessAsync(accountId, profileId);
        var authority = new RequestAuthority(PrincipalKind.Human, true, accountId, profileId, AccountEnabled: true).WithActiveProfile(profile);
        return authority.IsEffectiveAdministrator;
    }

    private static TuvimaIdSignInCompletion Verified(
        string subject,
        bool mfa,
        string issuer = "https://id.test/",
        string purpose = ExternalIdentityTransactionPurposes.SignIn,
        Guid? accountId = null,
        Guid? sessionId = null) =>
        new(
            TuvimaIdSignInCompleteOutcomes.Verified,
            null,
            new TuvimaIdVerifiedSignIn(purpose, accountId, sessionId, issuer, subject, "Name", mfa, "/read"));

    private static CompleteTuvimaIdSignInRequest CompleteRequest() => new() { State = "state", Code = "code", BrowserBinding = "binding" };

    private static ExternalSessionRequest SessionRequest(string ticket, string ingress = ClientIngressValues.HomeNetwork) => new()
    {
        TransactionTicket = ticket,
        DeviceId = "laptop",
        DeviceName = "Laptop",
        Client = "Library Dashboard Tuvima ID",
        OriginalClientIngress = ingress,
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

    /// <summary>The real linking service, except that a test can make the first "is this identity linked?" check see nothing (a race) and see what was taken back.</summary>
    private sealed class RaceLogins(AccountExternalLoginService inner) : IAccountExternalLoginService
    {
        public bool HideResolve { get; set; }

        public List<Guid> Unlinked { get; } = [];

        public Task<IReadOnlyList<AccountExternalLogin>> GetByAccountAsync(Guid accountId, CancellationToken ct = default) => inner.GetByAccountAsync(accountId, ct);

        public Task<AccountExternalLogin?> ResolveAsync(string provider, string issuer, string subject, CancellationToken ct = default) =>
            HideResolve ? Task.FromResult<AccountExternalLogin?>(null) : inner.ResolveAsync(provider, issuer, subject, ct);

        public Task<AccountExternalLogin> LinkAsync(
            Guid accountId, string provider, string issuer, string subject, string? email, string? displayName, CancellationToken ct = default, bool requireNewLink = false) =>
            inner.LinkAsync(accountId, provider, issuer, subject, email, displayName, ct, requireNewLink);

        public Task<AccountExternalLogin?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);

        public Task<bool> RemoveHouseholdLinkAsync(Guid id, CancellationToken ct = default) => inner.RemoveHouseholdLinkAsync(id, ct);

        public Task<bool> UnlinkAsync(Guid id, CancellationToken ct = default)
        {
            Unlinked.Add(id);
            return inner.UnlinkAsync(id, ct);
        }

        public Task<bool> RecordLoginAsync(Guid id, CancellationToken ct = default) => inner.RecordLoginAsync(id, ct);
    }

    /// <summary>The real invitation acceptance, except that a test can make it say the account vanished.</summary>
    private sealed class InvitationDoor(IExternalInvitationAcceptance inner) : IExternalInvitationAcceptance
    {
        public bool ThrowKeyNotFound { get; set; }

        public Task<InvitationTarget?> FindInvitationAsync(string code, CancellationToken ct = default) => inner.FindInvitationAsync(code, ct);

        public Task<SessionIssueResult> AcceptInvitationExternallyAsync(
            string code, string provider, Func<Guid, CancellationToken, Task<Guid>> linkAsync, Func<Guid, CancellationToken, Task> unlinkAsync,
            string deviceId, string deviceName, string client, CancellationToken ct = default, string ingress = ClientIngress.Remote) =>
            ThrowKeyNotFound
                ? throw new KeyNotFoundException("Account was not found.")
                : inner.AcceptInvitationExternallyAsync(code, provider, linkAsync, unlinkAsync, deviceId, deviceName, client, ct, ingress);
    }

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

    /// <summary>A hand-written name sync: records which sign-ins it was asked to heal.</summary>
    private sealed class SpyNameSync : ITuvimaIdNameSync
    {
        public List<(Guid AccountId, string Subject)> Healed { get; } = [];

        public Task SyncProfileAsync(Guid profileId, CancellationToken ct = default) => Task.CompletedTask;

        public Task SyncIfDifferentAsync(Guid loginAccountId, string issuer, string subject, string? nameTuvimaIdHolds, CancellationToken ct = default)
        {
            Healed.Add((loginAccountId, subject));
            return Task.CompletedTask;
        }
    }

    /// <summary>A hand-written Tuvima ID service: answers what the test says, and records what it was asked.</summary>
    private sealed class SpyPlan : ITuvimaIdPlan
    {
        public IReadOnlyList<string> Features { get; set; } = [];

        public Task<TuvimaIdPlanFacts> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(new TuvimaIdPlanFacts(TuvimaIdPlanState.Active, null, null, null, null, Features, new Dictionary<string, long>()));

        public async Task<bool> IsFeatureAvailableAsync(string feature, CancellationToken ct = default) =>
            (await GetAsync(ct).ConfigureAwait(false)).IsFeatureAvailable(feature);

        public Task<TuvimaIdPlanResponse> GetStatusPlanAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<TuvimaIdLapseNotice> GetLapseNoticeAsync(Guid accountId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task MarkLapseNoticeShownAsync(Guid accountId, CancellationToken ct = default) => throw new NotSupportedException();
    }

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
