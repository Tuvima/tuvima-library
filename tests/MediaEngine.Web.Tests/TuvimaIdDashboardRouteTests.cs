using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Web.Services.Configuration;
using MediaEngine.Web.Services.Integration;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The Dashboard's two routes for signing in with Tuvima ID (spec tuvima-id-sign-in, ID-WP2): <c>POST /auth/tuvima/start</c> and
/// <c>GET /auth/tuvima/callback</c>, against a hand-written Engine that answers what each test says. The Dashboard only relays and keeps a
/// per-browser cookie; every check lives in the Engine.
/// </summary>
public sealed class TuvimaIdDashboardRouteTests : IDisposable
{
    private const string BindingCookie = "Tuvima.TuvimaIdSignIn";
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"tuvima-id-dash-{Guid.NewGuid():N}");

    public TuvimaIdDashboardRouteTests() => Directory.CreateDirectory(_configDirectory);

    public void Dispose()
    {
        if (Directory.Exists(_configDirectory))
        {
            Directory.Delete(_configDirectory, recursive: true);
        }
    }

    // ---- start -------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Start_SendsTheBrowserToTuvimaId_KeepsAPrivateBindingCookie_AndPutsTheEmailInTheBodyNotTheAddress()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.Started,
            AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Aone",
            BrowserBinding = "secret-binding",
        });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>
        {
            ["returnUrl"] = "/read",
            ["email"] = "sam@example.com",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Aone", response.Headers.Location!.ToString());
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(BindingCookie + "=", StringComparison.Ordinal));
        Assert.Contains("secret-binding", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/auth/tuvima", cookie, StringComparison.OrdinalIgnoreCase);
        var sent = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Begin).Body).RootElement;
        Assert.Equal("sam@example.com", sent.GetProperty("email_check").GetString());
        Assert.Equal("/read", sent.GetProperty("return_path").GetString());
        Assert.False(sent.TryGetProperty("purpose", out _), "The begin request no longer carries a purpose: the action it is sent to decides.");
        Assert.Equal(world.Address.GetLeftPart(UriPartial.Authority), sent.GetProperty("callback_origin").GetString());
        Assert.DoesNotContain("sam", response.Headers.Location.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(engine.Received, call => call.Path == TuvimaIdSignInRoutes.BeginLink);
    }

    [Fact]
    public async Task Start_ForALink_GoesToTheEnginesLinkAction_AndNeverToTheSignInAction()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.Started,
            AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Atwo",
            BrowserBinding = "link-binding",
        });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>
        {
            ["purpose"] = ExternalIdentityTransactionPurposes.Link,
            ["returnUrl"] = "/settings/overview",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var sent = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.BeginLink).Body).RootElement;
        Assert.Equal("/settings/overview", sent.GetProperty("return_path").GetString());
        Assert.DoesNotContain(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Begin);
    }

    [Fact]
    public async Task Start_WhenTuvimaIdCannotBeReached_ShowsAClearPage_WithTheWaitAndNoCookie()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.Unreachable,
            Message = "Tuvima ID can't be reached right now. Your Library sign-in still works.",
            RetryAfterSeconds = 30,
        });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("30", Assert.Single(response.Headers.GetValues("Retry-After")));
        Assert.DoesNotContain(response.Headers, header => header.Key == "Set-Cookie" && header.Value.Any(value => value.StartsWith(BindingCookie, StringComparison.Ordinal)));
        Assert.Contains("Your Library sign-in still works", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Start_WhenTheEngineRefuses_ShowsItsPlainSentence_WithNoCookie()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse { Outcome = TuvimaIdSignInBeginOutcomes.NotLinked, Message = "This server isn't linked to Tuvima ID." });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("linked to Tuvima ID", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(response.Headers, header => header.Key == "Set-Cookie" && header.Value.Any(value => value.StartsWith(BindingCookie, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Start_WithoutTheFormsAntiforgeryToken_NeverReachesTheEngine()
    {
        var engine = new FakeEngine();
        await using var world = await StartWorldAsync(engine);

        using var response = await world.Client.PostAsync(new Uri(world.Address, "/auth/tuvima/start"), new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.False(response.IsSuccessStatusCode || (int)response.StatusCode is >= 300 and < 400);
        Assert.Empty(engine.Received);
    }

    // ---- callback ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Callback_ForALinkedPerson_ForwardsTheBrowserBinding_SignsThemIn_AndLandsWhereTheyWereGoing()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-1");
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=the-state&code=the-code"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/read", response.Headers.Location!.OriginalString);
        var complete = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Complete).Body).RootElement;
        Assert.Equal("the-state", complete.GetProperty("state").GetString());
        Assert.Equal("the-code", complete.GetProperty("code").GetString());
        Assert.Equal("secret-binding", complete.GetProperty("browser_binding").GetString());
        var session = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == "/auth/external-session").Body).RootElement;
        Assert.Equal("ticket-1", session.GetProperty("transaction_ticket").GetString());
        // The browser's binding cookie is used once and cleared.
        var cookies = response.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(cookies, value => value.StartsWith(BindingCookie + "=;", StringComparison.Ordinal) && value.Contains("1970", StringComparison.Ordinal));
        Assert.Contains(cookies, value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Callback_WithAStateTheEngineDoesNotKnow_ShowsStartAgain_AndSignsNobodyIn()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => Json(new CompleteTuvimaIdSignInResponse { Outcome = TuvimaIdSignInCompleteOutcomes.StateInvalid, Message = "That sign-in ran out or was already used. Start again." });
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=guessed&code=c"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Start again", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(engine.Received, call => call.Path == "/auth/external-session");
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Cookies", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("another-browsers-secret")]
    [InlineData(null)]
    public async Task Callback_FromAnotherBrowser_SendsWhatItHasToTheEngine_WhichRefuses_AndNobodyIsSignedIn(string? cookieValue)
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => JsonDocument.Parse(body).RootElement.GetProperty("browser_binding").GetString() == "secret-binding"
            ? Verified(body, "ticket-1")
            : Json(new CompleteTuvimaIdSignInResponse { Outcome = TuvimaIdSignInCompleteOutcomes.StateInvalid, Message = "That sign-in was started in another browser. Start again." });
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        if (cookieValue is not null)
        {
            world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=" + cookieValue);
        }

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("another browser", await response.Content.ReadAsStringAsync());
        var complete = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Complete).Body).RootElement;
        Assert.Equal(cookieValue ?? string.Empty, complete.GetProperty("browser_binding").GetString());
        Assert.DoesNotContain(engine.Received, call => call.Path == "/auth/external-session");
    }

    [Fact]
    public async Task Callback_ForAPersonNobodyLinked_SaysToSignInLocallyOrUseTheInvitation_AndStartsNoSession()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-1", person: TuvimaIdPersonStates.Unknown);
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var page = await response.Content.ReadAsStringAsync();
        Assert.Contains("Sign in with your Library password", page);
        Assert.Contains("open your invitation link instead", page);
        Assert.DoesNotContain(engine.Received, call => call.Path == "/auth/external-session");
    }

    [Fact]
    public async Task Callback_WhenTuvimaIdSentAnError_PassesItToTheEngine_AndShowsItsAnswer()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => Json(new CompleteTuvimaIdSignInResponse { Outcome = TuvimaIdSignInCompleteOutcomes.Denied, Message = "Tuvima ID didn't let this sign-in through." });
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&error=access_denied"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var complete = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Complete).Body).RootElement;
        Assert.Equal("access_denied", complete.GetProperty("error").GetString());
        Assert.Contains("let this sign-in through", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Callback_WhenTheEngineCannotBeReached_SaysSo_Plainly()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => new FakeAnswer(HttpStatusCode.BadGateway, "{}");
        await using var world = await StartWorldAsync(engine);

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("could not reach its Engine", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Callback_WhenTheSignInExpiredOnTheEngineSide_SaysSignInExpired_NotThatTheEngineIsUnreachable()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => Json(new CompleteTuvimaIdSignInResponse { Outcome = TuvimaIdSignInCompleteOutcomes.StateInvalid, Message = "Your sign-in expired. Start again." });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("sign-in expired", html);
        Assert.DoesNotContain("could not reach its Engine", html);
    }

    [Fact]
    public async Task Callback_ForAnAdministratorWithoutTwoStep_ShowsTheEnginesWayForward_AndSignsNobodyIn()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-1");
        engine.OnSession = _ => Json(
            new
            {
                type = "about:blank",
                title = "Access denied.",
                status = 403,
                detail = "Use your Library password or passkey to sign in as an administrator, or sign in to Tuvima ID with two-step.",
                code = TuvimaIdSignInRefusalCodes.AdministratorNeedsTwoStep,
            },
            HttpStatusCode.Forbidden);
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Use your Library password or passkey to sign in as an administrator", html);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Cookies", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Callback_ForALink_LinksWithTheTicket_AndStartsNoSession()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-link", purpose: ExternalIdentityTransactionPurposes.Link);
        engine.OnLink = _ => Json(new AccountExternalLoginDto { Provider = "tuvima_id", Issuer = "https://id.test/" });
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/read", response.Headers.Location!.OriginalString);
        var link = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == "/auth/external-link").Body).RootElement;
        Assert.Equal("ticket-link", link.GetProperty("transaction_ticket").GetString());
        Assert.DoesNotContain(engine.Received, call => call.Path == "/auth/external-session");
    }

    // ---- ID-WP6: plain words when Tuvima ID can't help ------------------------------------------------------------------------------

    [Theory]
    [InlineData(TuvimaIdSignInBeginOutcomes.Rejected, "paused for this server")]
    [InlineData(TuvimaIdSignInBeginOutcomes.UnlinkedByTuvimaId, "unlinked from Tuvima ID")]
    [InlineData(TuvimaIdSignInBeginOutcomes.NeedsLinkAgain, "linked to Tuvima ID again")]
    [InlineData(TuvimaIdSignInBeginOutcomes.NotLinked, "linked to Tuvima ID, so Tuvima ID sign-in is off")]
    public async Task Start_WhenTuvimaIdSignInIsOff_SaysWhy_AndPointsToTheLibrarySignIn(string outcome, string expected)
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse { Outcome = outcome });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>());
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, html);
        Assert.Contains("Library sign-in", html);
        Assert.DoesNotContain(response.Headers, header => header.Key == "Set-Cookie" && header.Value.Any(value => value.StartsWith(BindingCookie, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Start_WhenTheEngineGivesNoAnswer_SaysTuvimaIdCantBeReached_AndLibrarySignInStillWorks()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => new FakeAnswer(HttpStatusCode.BadGateway, "{}");
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(WebUtility.HtmlEncode("Tuvima ID can't be reached right now. Use your Library sign-in."), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Callback_WhenTuvimaIdRefuses_ExplainsThePlanMayBePaused_ThatTheServerMayBeUnlinked_AndThatLibrarySignInWorks()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => Json(new CompleteTuvimaIdSignInResponse { Outcome = TuvimaIdSignInCompleteOutcomes.Denied });
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&error=access_denied"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("paused for this server", html);
        Assert.Contains("removed this server from your Tuvima ID account", html);
        Assert.Contains("Use your Library sign-in", html);
    }

    [Theory]
    [InlineData("outside_needs_password", "This person has no password or passkey yet, so they can only sign in at home. Set a password first.")]
    [InlineData("outside_access_off", "Away-from-home access is switched off, so Library can only be used at home right now.")]
    public async Task Callback_WhenTheEngineRefusesAnOutsideSignIn_ShowsItsPlainSentence_AndSignsNobodyIn(string code, string sentence)
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-1");
        engine.OnSession = _ => Json(new { type = "about:blank", title = "Access denied.", status = 403, detail = sentence, code }, HttpStatusCode.Forbidden);
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(sentence), html);
        Assert.DoesNotContain("could not sign you in here", html);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Cookies", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Callback_WhenTheEngineRefusesAnOutsideSignInWithoutWords_StillSaysSomethingPlain()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-1");
        engine.OnSession = _ => Json(new { status = 403, code = "outside_access_off" }, HttpStatusCode.Forbidden);
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Contains("Away-from-home access is switched off", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Callback_ForALink_WhenALibrarySignInIsNeededFirst_SaysSo()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-link", purpose: ExternalIdentityTransactionPurposes.Link);
        engine.OnLink = _ => Json(
            new { status = 403, detail = "Sign in once with your Library password or passkey to link Tuvima ID.", code = TuvimaIdSignInRefusalCodes.LocalSignInNeeded },
            HttpStatusCode.Forbidden);
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Sign in once with your Library password or passkey", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LinkPage_SaysWhatIsSentToTuvimaId_AndPostsALinkStartWithAnAntiforgeryToken_AndAnUnsafeReturnPathBecomesHome()
    {
        await using var world = await StartWorldAsync(new FakeEngine());

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/link?returnUrl=//evil.example"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("send the email address it holds for your profile to Tuvima ID, only so Tuvima ID can check that the address is yours", html);
        Assert.Contains("action=\"/auth/tuvima/start\"", html);
        Assert.Contains("name=\"purpose\" value=\"link\"", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);
        Assert.Contains("name=\"returnUrl\" value=\"/\"", html);
        Assert.DoesNotContain("evil.example", html);
    }

    // ---- ID-WP4: invitations -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Start_ForAnInvitation_SendsOnlyTheCodeToTheEngine_NotAnEmail()
    {
        var engine = new FakeEngine();
        engine.OnInvitationBegin = _ => Json(new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.Started,
            AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Atwo",
            BrowserBinding = "secret-binding",
        });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>
        {
            ["purpose"] = ExternalIdentityTransactionPurposes.Invitation,
            ["code"] = "ABCDE-FGHIJ",
            ["email"] = "attacker@example.com",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var sent = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.BeginInvitation).Body).RootElement;
        Assert.Equal("ABCDE-FGHIJ", sent.GetProperty("code").GetString());
        Assert.DoesNotContain("attacker", sent.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Begin);
    }

    [Fact]
    public async Task Callback_ForAnInvitation_AcceptsWithTheTicket_AndOpensTheSession()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-invite", purpose: ExternalIdentityTransactionPurposes.Invitation);
        engine.OnInvitationAccept = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var accepted = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.AcceptInvitation).Body).RootElement;
        Assert.Equal("ticket-invite", accepted.GetProperty("transaction_ticket").GetString());
        Assert.DoesNotContain(engine.Received, call => call.Path == "/auth/external-session");
    }

    [Fact]
    public async Task Callback_ForAnInvitationTheEngineRefuses_ShowsAReasonAndStartsNoSession()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-invite", purpose: ExternalIdentityTransactionPurposes.Invitation);
        engine.OnInvitationAccept = _ => new FakeAnswer(HttpStatusCode.Unauthorized, "{}");
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Cookies", StringComparison.Ordinal));
    }

    // ---- setup ---------------------------------------------------------------------------------------------------------------------------

    private static FakeAnswer Json(object body, HttpStatusCode status = HttpStatusCode.OK) => new(status, JsonSerializer.Serialize(body, body.GetType()));

    private static FakeAnswer Verified(
        string requestBody,
        string ticket,
        string person = TuvimaIdPersonStates.Known,
        string purpose = ExternalIdentityTransactionPurposes.SignIn) =>
        Json(new CompleteTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInCompleteOutcomes.Verified,
            TransactionTicket = ticket,
            Purpose = purpose,
            Person = person,
            ReturnPath = "/read",
        });

    private static AuthSessionResponse SessionFor() => new()
    {
        SessionId = Guid.NewGuid(),
        SessionToken = "session-token",
        AccountId = Guid.NewGuid(),
        ActiveProfileId = Guid.NewGuid(),
        DisplayName = "Sam",
        AuthenticationMethod = "Oidc",
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(8),
        Authority = new DashboardAuthorityResponse(Guid.NewGuid(), Guid.NewGuid(), true, true, 1, 1, false, false, null, 0, [], [], ["profile.switch"]),
    };

    private async Task<World> StartWorldAsync(FakeEngine engine)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAntiforgery();
        builder.Services.AddSingleton(new DashboardConfigurationReader(_configDirectory));
        builder.Services.AddSingleton(new IngressClassifier(proxyPort: null, trustedLocalNetworks: null));
        builder.Services.AddAuthentication().AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(new MediaEngine.Domain.Configuration.PasswordResetDeliverySettings());
        builder.Services.AddSingleton<PasswordResetEmailSender>();
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(new SignInAttemptLimiter(new IngressClassifier(proxyPort: null, trustedLocalNetworks: null)));
        builder.Services.AddScoped(sp => new DashboardIdentityClient(sp.GetRequiredService<IHttpClientFactory>()));

        // The Engine this Dashboard talks to.
        var engineApp = WebApplication.CreateBuilder();
        engineApp.WebHost.UseUrls("http://127.0.0.1:0");
        var engineHost = engineApp.Build();
        engineHost.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            var answer = engine.Answer(context.Request.Path.Value ?? string.Empty, body);
            context.Response.StatusCode = (int)answer.Status;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(answer.Body);
        });
        await engineHost.StartAsync();
        var engineAddress = new Uri(engineHost.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        builder.Services.AddHttpClient("EngineIdentity", client => client.BaseAddress = engineAddress);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/test/antiforgery", (HttpContext context, IAntiforgery antiforgery) =>
            Results.Text(antiforgery.GetAndStoreTokens(context).RequestToken ?? string.Empty));
        app.MapDashboardAuthenticationEndpoints([]);
        await app.StartAsync();
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        return new World(app, engineHost, address, new HttpClient(handler));
    }

    private sealed record FakeAnswer(HttpStatusCode Status, string Body);

    private sealed record ReceivedCall(string Path, string Body);

    private sealed class FakeEngine
    {
        private readonly List<ReceivedCall> _received = [];

        public IReadOnlyList<ReceivedCall> Received
        {
            get { lock (_received) { return _received.ToArray(); } }
        }

        public Func<string, FakeAnswer>? OnBegin { get; set; }

        public Func<string, FakeAnswer>? OnComplete { get; set; }

        public Func<string, FakeAnswer>? OnSession { get; set; }

        public Func<string, FakeAnswer>? OnLink { get; set; }

        public Func<string, FakeAnswer>? OnInvitationBegin { get; set; }

        public Func<string, FakeAnswer>? OnInvitationAccept { get; set; }

        public FakeAnswer Answer(string path, string body)
        {
            lock (_received)
            {
                _received.Add(new ReceivedCall(path, body));
            }

            var handler = path switch
            {
                TuvimaIdSignInRoutes.Begin or TuvimaIdSignInRoutes.BeginLink => OnBegin,
                TuvimaIdSignInRoutes.Complete => OnComplete,
                "/auth/external-session" => OnSession,
                "/auth/external-link" => OnLink,
                TuvimaIdSignInRoutes.BeginInvitation => OnInvitationBegin,
                TuvimaIdSignInRoutes.AcceptInvitation => OnInvitationAccept,
                _ => null,
            };
            return handler?.Invoke(body) ?? new FakeAnswer(HttpStatusCode.NotFound, "{}");
        }
    }

    private sealed class World(WebApplication dashboard, WebApplication engine, Uri address, HttpClient client) : IAsyncDisposable
    {
        public Uri Address { get; } = address;

        public HttpClient Client { get; } = client;

        /// <summary>Posts the start form the way the sign-in page does: with the antiforgery cookie and field the Dashboard issued.</summary>
        public async Task<HttpResponseMessage> PostStartAsync(Dictionary<string, string> fields)
        {
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(Address, "/test/antiforgery"));
            using var tokenResponse = await Client.SendAsync(tokenRequest);
            var token = await tokenResponse.Content.ReadAsStringAsync();
            var antiforgeryCookie = tokenResponse.Headers.GetValues("Set-Cookie")
                .Select(value => value.Split(';')[0])
                .Single(value => value.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
            fields["__RequestVerificationToken"] = token;
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Address, "/auth/tuvima/start")) { Content = new FormUrlEncodedContent(fields) };
            request.Headers.Add("Cookie", antiforgeryCookie);
            return await Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await dashboard.StopAsync();
            await dashboard.DisposeAsync();
            await engine.StopAsync();
            await engine.DisposeAsync();
        }
    }
}
