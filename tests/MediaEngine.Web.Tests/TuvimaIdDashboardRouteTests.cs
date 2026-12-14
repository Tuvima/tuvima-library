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
    public async Task Start_SendsTheBrowserToTuvimaId_KeepsAPrivateBindingCookie_AndNeverPassesAnEmailOn()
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
            ["profileName"] = "Sam",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Aone", response.Headers.Location!.ToString());
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith(BindingCookie + "=", StringComparison.Ordinal));
        Assert.Contains("secret-binding", cookie);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/auth/tuvima", cookie, StringComparison.OrdinalIgnoreCase);
        var sent = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Begin).Body).RootElement;
        Assert.False(sent.TryGetProperty("email_check", out _), "Library never sends an email to Tuvima ID: a household is linked by a local sign-in.");
        Assert.DoesNotContain("sam@example.com", sent.GetRawText(), StringComparison.OrdinalIgnoreCase);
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
    public async Task Callback_ForAPersonNobodyLinked_SaysAskTheOwner_AndStartsNoSession()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-1", person: TuvimaIdPersonStates.Unknown);
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("Ask the owner for an invitation.", await response.Content.ReadAsStringAsync());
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

    // ---- from an invitation (spec tuvima-id-sign-in, ID-WP4 and ID-WP6) ----------------------------------------------------------------------

    [Fact]
    public async Task Start_FromAnInvitation_GoesToTheInvitationAction_WithTheCodeAndTheEmailedReference_AndNoEmail()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.Started,
            AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Athree",
            BrowserBinding = "invite-binding",
        });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>
        {
            ["purpose"] = ExternalIdentityTransactionPurposes.Invitation,
            ["code"] = "WD5N8RB3CJ",
            ["inviteRef"] = "inv_abc123",
            ["email"] = "sam@example.com",
            ["profileName"] = "Somebody else",
        });

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var sent = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.BeginInvitation).Body).RootElement;
        Assert.Equal("WD5N8RB3CJ", sent.GetProperty("code").GetString());
        Assert.Equal("inv_abc123", sent.GetProperty("invite_ref").GetString());
        Assert.True(sent.TryGetProperty("original_client_ingress", out var ingress) && !string.IsNullOrWhiteSpace(ingress.GetString())); // the Engine decides about outside invitations
        Assert.DoesNotContain("sam@example.com", sent.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Somebody else", sent.GetRawText(), StringComparison.Ordinal); // the Engine looks the invited profile's name up itself
        Assert.DoesNotContain(engine.Received, call => call.Path is TuvimaIdSignInRoutes.Begin or TuvimaIdSignInRoutes.BeginLink);
    }

    [Fact]
    public async Task Start_FromAnInvitation_WithACodeThatIsNoLongerValid_SaysSoPlainly_WithNoCookie()
    {
        var engine = new FakeEngine();
        engine.OnBegin = _ => Json(new BeginTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInBeginOutcomes.InvitationInvalid,
            Message = "That invitation code is not valid, has expired, or was already used.",
        });
        await using var world = await StartWorldAsync(engine);

        using var response = await world.PostStartAsync(new Dictionary<string, string>
        {
            ["purpose"] = ExternalIdentityTransactionPurposes.Invitation,
            ["code"] = "AAAAAAAAAA",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invitation code is not valid", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(response.Headers, header => header.Key == "Set-Cookie" && header.Value.Any(value => value.StartsWith(BindingCookie, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Callback_ForAnInvitation_AcceptsWithTheTicket_SignsThemIn_AndNeverUsesTheOrdinarySessionRoute()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-invite", purpose: ExternalIdentityTransactionPurposes.Invitation, person: TuvimaIdPersonStates.Unknown);
        engine.OnAccept = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var accepted = JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.AcceptInvitation).Body).RootElement;
        Assert.Equal("ticket-invite", accepted.GetProperty("transaction_ticket").GetString());
        Assert.DoesNotContain(engine.Received, call => call.Path is "/auth/external-session" or "/auth/external-link");
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Callback_ForAnInvitation_ThatTheEngineRefuses_ShowsItsSentence_AndSignsNobodyIn()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => Verified(body, ticket: "ticket-invite", purpose: ExternalIdentityTransactionPurposes.Invitation, person: TuvimaIdPersonStates.Unknown);
        engine.OnAccept = _ => new FakeAnswer(HttpStatusCode.Conflict, """{"title":"Conflict","detail":"This Tuvima ID is already linked on this server. Sign in with it instead."}""");
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("already linked on this server", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Callback_ForAnEmailedInvitation_SignedInByAnotherPerson_SaysTheInvitationWentToAnotherAddress()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => Json(new CompleteTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInCompleteOutcomes.InvitationEmailMismatch,
            Message = "This invitation was sent to a different email address. Sign in with that Tuvima ID, or ask the owner for a new invitation.",
        });
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=secret-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&code=c"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("different email address", await response.Content.ReadAsStringAsync());
        Assert.DoesNotContain(engine.Received, call => call.Path == TuvimaIdSignInRoutes.AcceptInvitation);
    }

    [Fact]
    public async Task TheInvitationPage_AtTheAddressAnEmailedInvitationReturnsTo_OffersTuvimaId_WithTheReference()
    {
        var engine = new FakeEngine();
        engine.OnPreview = _ => Json(new AccountInvitationPreviewResponse("kid@example.test", DateTimeOffset.UtcNow.AddDays(1)));
        engine.OnMethods = _ => Json(new SignInMethodsResponse(true, false, [], true, new TuvimaIdSignInAvailability { Available = true }));
        await using var world = await StartWorldAsync(engine);

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/invite/WD5N8RB3CJ?tuvima_invite=inv_abc123"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("name=\"purpose\" value=\"invitation\"", html);
        Assert.Contains("name=\"inviteRef\" value=\"inv_abc123\"", html);
        Assert.Contains("name=\"password\"", html); // the password is still the default way
        Assert.DoesNotContain("type=\"email\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-referrer", string.Join(',', response.Headers.GetValues("Referrer-Policy")));
    }

    [Fact]
    public async Task TheInvitationPage_OffersNoTuvimaId_WhenTheEngineSaysItIsNotAvailable()
    {
        var engine = new FakeEngine();
        engine.OnPreview = _ => Json(new AccountInvitationPreviewResponse("kid@example.test", DateTimeOffset.UtcNow.AddDays(1)));
        engine.OnMethods = _ => Json(new SignInMethodsResponse(true, false, [], true, new TuvimaIdSignInAvailability { Available = false }));
        await using var world = await StartWorldAsync(engine);

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/invite?code=WD5N8RB3CJ"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Use Tuvima ID", html, StringComparison.Ordinal);
        Assert.Contains("name=\"password\"", html);
    }

    [Fact]
    public async Task TheInvitationPage_AtTheEmailedAddress_WithAWrongCode_SaysSo_AndOffersNoTuvimaId()
    {
        var engine = new FakeEngine();
        engine.OnMethods = _ => Json(new SignInMethodsResponse(true, false, [], true, new TuvimaIdSignInAvailability { Available = true }));
        await using var world = await StartWorldAsync(engine);

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/invite/AAAAAAAAAA?tuvima_invite=inv_abc123"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("Use Tuvima ID", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    // ---- the chat pass (spec watch-together-v4 D28) ------------------------------------------------------------------------------------

    [Fact]
    public async Task Callback_WithAChatPass_KeepsItForThatSessionOnly_AndServesItNoStoreToThatBrowser()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => VerifiedWithPass("pass-secret-1", DateTimeOffset.UtcNow.AddHours(6));
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        var signedIn = await world.SignInAsync();

        using var served = await world.GetAsync("/api/chat/pass", signedIn.SessionCookie);

        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Contains("no-store", Assert.Single(served.Headers.GetValues("Cache-Control")));
        var body = JsonDocument.Parse(await served.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("pass-secret-1", body.GetProperty("pass").GetString());
        Assert.True(body.GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddHours(5));
        // The pass never rides in an address, a cookie or the redirect that finishes the sign-in.
        Assert.DoesNotContain("pass-secret-1", signedIn.Location, StringComparison.Ordinal);
        Assert.DoesNotContain(signedIn.SetCookies, value => value.Contains("pass-secret-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChatPass_WithoutASignedInSession_Is401_AndNeverShowsAnotherSessionsPass()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => VerifiedWithPass("pass-secret-2", DateTimeOffset.UtcNow.AddHours(6));
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        await world.SignInAsync();

        using var anonymous = await world.GetAsync("/api/chat/pass", cookie: null);
        using var anonymousStatus = await world.GetAsync("/api/chat/pass/status", cookie: null);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousStatus.StatusCode);
        Assert.DoesNotContain("pass-secret-2", await anonymous.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatPass_ForADifferentSignedInSession_IsNoContent()
    {
        var engine = new FakeEngine();
        var passes = 0;
        engine.OnComplete = body => passes++ == 0 ? VerifiedWithPass("pass-secret-3", DateTimeOffset.UtcNow.AddHours(6)) : Verified(body, "ticket-2");
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        await world.SignInAsync();
        var second = await world.SignInAsync();

        using var served = await world.GetAsync("/api/chat/pass", second.SessionCookie);

        Assert.Equal(HttpStatusCode.NoContent, served.StatusCode);
        Assert.Contains("no-store", Assert.Single(served.Headers.GetValues("Cache-Control")));
    }

    [Fact]
    public async Task ChatPass_FromAnotherSite_IsRefused_EvenWithTheSignInCookie()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => VerifiedWithPass("pass-secret-4", DateTimeOffset.UtcNow.AddHours(6));
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        var signedIn = await world.SignInAsync();

        using var crossSite = await world.GetAsync("/api/chat/pass", signedIn.SessionCookie, fetchSite: "cross-site");
        using var sameOrigin = await world.GetAsync("/api/chat/pass", signedIn.SessionCookie, fetchSite: "same-origin");

        Assert.Equal(HttpStatusCode.Forbidden, crossSite.StatusCode);
        Assert.DoesNotContain("pass-secret-4", await crossSite.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, sameOrigin.StatusCode);
    }

    [Fact]
    public void ChatPass_IsForgotten_WhenItsOwnExpiryPasses()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var store = new DashboardChatPassStore(clock);
        var session = Guid.NewGuid();

        store.Put(session, "short-lived", clock.GetUtcNow().AddMinutes(30));
        Assert.Equal("short-lived", store.Get(session)!.Pass);
        clock.Advance(TimeSpan.FromMinutes(31));

        Assert.Null(store.Get(session));
    }

    [Fact]
    public async Task ChatPass_IsDeletedAtSignOut_AndNeverServedAfterwards()
    {
        var engine = new FakeEngine();
        engine.OnComplete = body => VerifiedWithPass("pass-secret-5", DateTimeOffset.UtcNow.AddHours(6));
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        var signedIn = await world.SignInAsync();
        using (var before = await world.GetAsync("/api/chat/pass", signedIn.SessionCookie))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        using var signedOut = await world.PostLogoutAsync(signedIn.SessionCookie);
        using var after = await world.GetAsync("/api/chat/pass", signedIn.SessionCookie);

        Assert.True((int)signedOut.StatusCode is >= 300 and < 400);
        Assert.Equal(HttpStatusCode.NoContent, after.StatusCode);
        Assert.Equal(0, world.Passes.HeldCount);
    }

    [Fact]
    public async Task ChatPassStatus_SaysWhetherAPassIsHeld_AndOffersTuvimaIdOnlyToALocalSignInWithoutOne()
    {
        var engine = new FakeEngine();
        engine.OnMethods = _ => Json(new SignInMethodsResponse(true, false, [], true, new TuvimaIdSignInAvailability { Available = true }));
        engine.OnComplete = body => VerifiedWithPass("pass-secret-6", DateTimeOffset.UtcNow.AddHours(6));
        engine.OnSession = _ => Json(SessionFor());
        await using var world = await StartWorldAsync(engine);
        var withPass = await world.SignInAsync();
        engine.OnComplete = body => Verified(body, "ticket-2");
        engine.OnSession = _ => Json(SessionFor(method: "Password"));
        var local = await world.SignInAsync();
        engine.OnSession = _ => Json(SessionFor(method: "Oidc"));
        var tuvimaWithoutPass = await world.SignInAsync();

        var held = await world.StatusAsync(withPass.SessionCookie);
        var offered = await world.StatusAsync(local.SessionCookie);
        var notOffered = await world.StatusAsync(tuvimaWithoutPass.SessionCookie);

        Assert.True(held.GetProperty("hasPass").GetBoolean());
        Assert.False(held.GetProperty("canOffer").GetBoolean());
        Assert.False(offered.GetProperty("hasPass").GetBoolean());
        Assert.True(offered.GetProperty("canOffer").GetBoolean());
        Assert.False(notOffered.GetProperty("hasPass").GetBoolean());
        Assert.False(notOffered.GetProperty("canOffer").GetBoolean());
        Assert.DoesNotContain("pass-secret-6", held.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatPassStatus_DoesNotOfferTuvimaId_WhenItIsNotAvailableOnThisServer()
    {
        var engine = new FakeEngine();
        engine.OnMethods = _ => Json(new SignInMethodsResponse(true, false, [], true, new TuvimaIdSignInAvailability { Available = false }));
        engine.OnComplete = body => Verified(body, "ticket-1");
        engine.OnSession = _ => Json(SessionFor(method: "Password"));
        await using var world = await StartWorldAsync(engine);
        var local = await world.SignInAsync();

        var status = await world.StatusAsync(local.SessionCookie);

        Assert.False(status.GetProperty("canOffer").GetBoolean());
    }

    [Fact]
    public async Task Callback_WhenTheEngineBeganTheSignInAgainWithoutChat_SendsTheBrowserOn_WithTheNewBindingCookie()
    {
        var engine = new FakeEngine();
        engine.OnComplete = _ => Json(new CompleteTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInCompleteOutcomes.RetryWithoutChat,
            AuthorizationUrl = "https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Atwo",
            BrowserBinding = "second-binding",
        });
        await using var world = await StartWorldAsync(engine);
        world.Client.DefaultRequestHeaders.Add("Cookie", BindingCookie + "=first-binding");

        using var response = await world.Client.GetAsync(new Uri(world.Address, "/auth/tuvima/callback?state=s&error=consent_required"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://id.test/connect/authorize?client_id=srv_1&request_uri=urn%3Atwo", response.Headers.Location!.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), value => value.StartsWith(BindingCookie + "=second-binding", StringComparison.Ordinal));
        Assert.DoesNotContain(engine.Received, call => call.Path == "/auth/external-session");
        Assert.Equal("consent_required", JsonDocument.Parse(Assert.Single(engine.Received, call => call.Path == TuvimaIdSignInRoutes.Complete).Body).RootElement.GetProperty("error").GetString());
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

    private static FakeAnswer VerifiedWithPass(string pass, DateTimeOffset expiresAt) =>
        Json(new CompleteTuvimaIdSignInResponse
        {
            Outcome = TuvimaIdSignInCompleteOutcomes.Verified,
            TransactionTicket = "ticket-pass",
            Purpose = ExternalIdentityTransactionPurposes.SignIn,
            Person = TuvimaIdPersonStates.Known,
            ReturnPath = "/read",
            ChatPass = pass,
            ChatPassExpiresAt = expiresAt,
        });

    private static AuthSessionResponse SessionFor(string method = "Oidc") => new()
    {
        SessionId = Guid.NewGuid(),
        SessionToken = "session-token",
        AccountId = Guid.NewGuid(),
        ActiveProfileId = Guid.NewGuid(),
        DisplayName = "Sam",
        AuthenticationMethod = method,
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
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(new SignInAttemptLimiter(new IngressClassifier(proxyPort: null, trustedLocalNetworks: null)));
        builder.Services.AddScoped(sp => new DashboardIdentityClient(sp.GetRequiredService<IHttpClientFactory>()));
        var passes = new DashboardChatPassStore();
        builder.Services.AddSingleton(passes);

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
        return new World(app, engineHost, address, new HttpClient(handler), passes);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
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

        public Func<string, FakeAnswer>? OnAccept { get; set; }

        public Func<string, FakeAnswer>? OnPreview { get; set; }

        public Func<string, FakeAnswer>? OnMethods { get; set; }

        public FakeAnswer Answer(string path, string body)
        {
            lock (_received)
            {
                _received.Add(new ReceivedCall(path, body));
            }

            var handler = path switch
            {
                TuvimaIdSignInRoutes.Begin or TuvimaIdSignInRoutes.BeginLink or TuvimaIdSignInRoutes.BeginInvitation => OnBegin,
                TuvimaIdSignInRoutes.AcceptInvitation => OnAccept,
                "/auth/invitations/preview" => OnPreview,
                "/auth/sign-in-methods" => OnMethods,
                TuvimaIdSignInRoutes.Complete => OnComplete,
                "/auth/external-session" => OnSession,
                "/auth/external-link" => OnLink,
                _ => null,
            };
            return handler?.Invoke(body) ?? new FakeAnswer(HttpStatusCode.NotFound, "{}");
        }
    }

    private sealed record SignedIn(string SessionCookie, string Location, string[] SetCookies);

    private sealed class World(WebApplication dashboard, WebApplication engine, Uri address, HttpClient client, DashboardChatPassStore passes) : IAsyncDisposable
    {
        public Uri Address { get; } = address;

        public DashboardChatPassStore Passes { get; } = passes;

        /// <summary>Finishes a Tuvima ID sign-in at the callback, as the browser would, and returns the sign-in cookie it was given.</summary>
        public async Task<SignedIn> SignInAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Address, "/auth/tuvima/callback?state=s&code=c"));
            request.Headers.Add("Cookie", BindingCookie + "=secret-binding");
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var cookies = response.Headers.GetValues("Set-Cookie").ToArray();
            var session = cookies.Single(value => value.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal)).Split(';')[0];
            return new SignedIn(session, response.Headers.Location!.OriginalString, cookies);
        }

        public async Task<HttpResponseMessage> GetAsync(string path, string? cookie, string? fetchSite = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Address, path));
            if (cookie is not null)
            {
                request.Headers.Add("Cookie", cookie);
            }

            if (fetchSite is not null)
            {
                request.Headers.Add("Sec-Fetch-Site", fetchSite);
            }

            return await Client.SendAsync(request);
        }

        public async Task<JsonElement> StatusAsync(string cookie)
        {
            using var response = await GetAsync("/api/chat/pass/status", cookie);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", Assert.Single(response.Headers.GetValues("Cache-Control")));
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        }

        public async Task<HttpResponseMessage> PostLogoutAsync(string sessionCookie)
        {
            // The form token is made for the signed-in person, as the page does.
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(Address, "/test/antiforgery"));
            tokenRequest.Headers.Add("Cookie", sessionCookie);
            using var tokenResponse = await Client.SendAsync(tokenRequest);
            var token = await tokenResponse.Content.ReadAsStringAsync();
            var antiforgeryCookie = tokenResponse.Headers.GetValues("Set-Cookie")
                .Select(value => value.Split(';')[0])
                .Single(value => value.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Address, "/auth/logout"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
            };
            request.Headers.Add("Cookie", $"{antiforgeryCookie}; {sessionCookie}");
            return await Client.SendAsync(request);
        }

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
