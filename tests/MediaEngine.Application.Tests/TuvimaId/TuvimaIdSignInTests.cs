using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Spec tuvima-id-sign-in, ID-WP2 (adapter): the pushed, signed request, the callback, and the complete check of the ID token, against a fake
/// Tuvima ID that follows the contract. Contract 4.1, 4.2 and 4.5.
/// </summary>
public sealed class TuvimaIdSignInTests : IDisposable
{
    private const string Email = "sam@example.com";
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private FakeTuvimaId Fake => _world.Fake;

    private static TuvimaIdSignInStart Start(
        string? email = Email, string? name = "Sam", string origin = TuvimaIdWorld.HomeOrigin, string purpose = "sign_in", string? returnPath = "/read", Guid? account = null, Guid? session = null) =>
        new(purpose, origin, returnPath, email, name, account, session);

    private async Task<BeginTuvimaIdSignInResponse> BeginLinkedAsync(TuvimaIdSignInStart? start = null)
    {
        if (!_world.Fake.HasServers)
        {
            await _world.LinkAsync();
        }

        return await _world.SignIn.BeginAsync(start ?? Start());
    }

    /// <summary>Begins, lets the person's browser visit Tuvima ID, and finishes at the callback.</summary>
    private async Task<(BeginTuvimaIdSignInResponse Begun, TuvimaIdSignInCompletion Completed)> SignInAsync(
        FakeTuvimaId.FakePerson? person = null, TuvimaIdSignInStart? start = null)
    {
        var begun = await BeginLinkedAsync(start);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, begun.Outcome);
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), person ?? new FakeTuvimaId.FakePerson("p1", Email, Mfa: false));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        var completed = await _world.SignIn.CompleteAsync(query["state"] ?? string.Empty, query["code"], query["error"], begun.BrowserBinding!);
        return (begun, completed);
    }

    // ---- the pushed request ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheEmailAndTheProfileName_TravelOnlyInsideThePushedRequest()
    {
        var (begun, completed) = await SignInAsync();

        var pushed = Assert.Single(Fake.PushedRequests);
        Assert.Equal(Email, pushed["tuvima_email_check"]);
        Assert.Equal("Sam", pushed["tuvima_profile_name"]);
        Assert.DoesNotContain(Email, begun.AuthorizationUrl!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Sam", begun.AuthorizationUrl!, StringComparison.Ordinal);
        Assert.DoesNotContain(Fake.Requests.Where(request => request.Path != "/connect/par"), request => request.Form.ContainsKey("tuvima_email_check") || request.Form.ContainsKey("tuvima_profile_name"));
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
    }

    [Fact]
    public async Task TheBrowserAddress_CarriesOnlyTheClientIdAndTheOneTimeRequestReference()
    {
        var begun = await BeginLinkedAsync();

        var url = new Uri(begun.AuthorizationUrl!);
        Assert.Equal("https://id.test/connect/authorize", url.GetLeftPart(UriPartial.Path));
        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal(["client_id", "request_uri"], query.AllKeys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal(Fake.LastRegisteredClientId, query["client_id"]);
    }

    [Fact]
    public async Task WithNoEmailOrName_NeitherFieldIsSent()
    {
        await SignInAsync(start: Start(email: null, name: null));

        var pushed = Assert.Single(Fake.PushedRequests);
        Assert.DoesNotContain("tuvima_email_check", pushed.Keys);
        Assert.DoesNotContain("tuvima_profile_name", pushed.Keys);
    }

    [Fact]
    public async Task ThePushedRequest_UsesS256Pkce_AFreshStateAndNonce_AndTheRegisteredReturnAddress()
    {
        await BeginLinkedAsync();
        await _world.SignIn.BeginAsync(Start());

        Assert.Equal(2, Fake.PushedRequests.Count);
        Assert.All(Fake.PushedRequests, pushed =>
        {
            Assert.Equal("S256", pushed["code_challenge_method"]);
            Assert.Equal(43, pushed["code_challenge"].Length);
            Assert.Equal("openid profile", pushed["scope"]);
            Assert.Equal("code", pushed["response_type"]);
            Assert.Equal(TuvimaIdWorld.HomeOrigin + "/auth/tuvima/callback", pushed["redirect_uri"]);
            Assert.True(pushed["state"].Length >= 43 && pushed["nonce"].Length >= 43);
        });
        Assert.NotEqual(Fake.PushedRequests[0]["state"], Fake.PushedRequests[1]["state"]);
        Assert.NotEqual(Fake.PushedRequests[0]["nonce"], Fake.PushedRequests[1]["nonce"]);
        Assert.NotEqual(Fake.PushedRequests[0]["code_challenge"], Fake.PushedRequests[1]["code_challenge"]);
    }

    [Fact]
    public async Task TheCodeExchange_SendsTheVerifierThatMatchesTheChallenge_AndTheSameReturnAddress()
    {
        var (_, completed) = await SignInAsync();

        // The fake refuses an exchange whose verifier does not hash to the pushed challenge, so reaching a verified result proves PKCE end to end.
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, completed.Outcome);
        Assert.Equal(1, Fake.CodeExchangeCount);
        Assert.Equal(TuvimaIdWorld.HomeOrigin + "/auth/tuvima/callback", Fake.LastCodeExchange!["redirect_uri"]);
        Assert.Equal("authorization_code", Fake.LastCodeExchange["grant_type"]);
    }

    [Fact]
    public async Task EveryCallToTuvimaId_CarriesANewAssertion_SoAJtiIsNeverReused()
    {
        await SignInAsync();
        await SignInAsync();

        var ids = Fake.Requests
            .Where(request => request.Form.ContainsKey("client_assertion"))
            .Select(request => JtiOf(request.Form["client_assertion"]))
            .ToList();
        Assert.True(ids.Count >= 5, "Two sign-ins make a pushed request and a code exchange each, and a server token request.");
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Empty(Fake.AssertionRejections);
    }

    private static string JtiOf(string assertion)
    {
        var payload = JsonNode.Parse(Base64Url.DecodeFromChars(assertion.Split('.')[1]))!.AsObject();
        return (string)payload["jti"]!;
    }

    // ---- the callback and the ID token -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ACheckedToken_GivesThePersonsPrivateId_Name_EmailMatch_AndMfa()
    {
        var (_, completed) = await SignInAsync(new FakeTuvimaId.FakePerson("p1", "SAM@example.com ", Mfa: true));

        var verified = completed.Verified!;
        Assert.Equal(FakeTuvimaId.SubjectFor(Fake.LastRegisteredClientId!, "p1"), verified.Subject);
        Assert.Equal(FakeTuvimaId.Issuer.AbsoluteUri, verified.Issuer);
        Assert.Equal("Sam", verified.DisplayName);
        Assert.True(verified.EmailMatch);
        Assert.True(verified.Mfa);
        Assert.Equal("sign_in", verified.Purpose);
        Assert.Equal("/read", verified.ReturnPath);
    }

    [Fact]
    public async Task AnEmailThatDoesNotMatch_IsFalse_NotMissing()
    {
        var (_, completed) = await SignInAsync(new FakeTuvimaId.FakePerson("p1", "someone-else@example.com"));

        Assert.False(completed.Verified!.EmailMatch);
        Assert.False(completed.Verified.Mfa);
    }

    [Fact]
    public async Task AMissingEmailMatchClaim_MeansAskLocally_WhetherNoEmailWasOfferedOrTheLimitWasReached()
    {
        var noEmail = await SignInAsync(start: Start(email: null));
        Fake.EmailChecksExhausted = true;
        var exhausted = await SignInAsync();

        Assert.Null(noEmail.Completed.Verified!.EmailMatch);
        Assert.Null(exhausted.Completed.Verified!.EmailMatch);
    }

    [Fact]
    public async Task AMissingMfaClaim_IsFalse()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload.Remove("tuvima_mfa");

        var (_, completed) = await SignInAsync(new FakeTuvimaId.FakePerson("p1", Email, Mfa: true));

        Assert.False(completed.Verified!.Mfa);
    }

    [Fact]
    public async Task TheSameSignIn_ElsewhereGivesADifferentPrivateId_AndNoTuvimaTokenIsKept()
    {
        var (_, completed) = await SignInAsync();

        Assert.NotEqual("p1", completed.Verified!.Subject);
        foreach (var file in Directory.EnumerateFiles(_world.Root, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Assert.DoesNotContain("user-access-token", reader.ReadToEnd(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AnIdTokenWithABadSignature_IsRefused()
    {
        using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Fake.SignNextIdTokenWith = stranger;

        var (_, completed) = await SignInAsync();

        AssertRefused(completed);
    }

    [Fact]
    public async Task AnIdTokenForAnotherClient_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["aud"] = "srv_someoneelse";

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenFromAnotherIssuer_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["iss"] = "https://id.evil.test/";

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnExpiredIdToken_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["exp"] = _world.Clock.GetUtcNow().AddMinutes(-5).ToUnixTimeSeconds();

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenWithTheWrongNonce_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["nonce"] = "a-nonce-from-another-sign-in";

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenWithNoNonce_OrNoSubject_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload.Remove("nonce");
        AssertRefused((await SignInAsync()).Completed);

        Fake.ShapeNextIdToken = (_, payload) => payload.Remove("sub");
        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenSignedWithAnAlgorithmTheKeyDoesNotPublish_IsRefused()
    {
        Fake.ShapeNextIdToken = (header, _) => header["alg"] = "HS256";
        AssertRefused((await SignInAsync()).Completed);

        Fake.ShapeNextIdToken = (header, _) => header["alg"] = "none";
        AssertRefused((await SignInAsync()).Completed);

        // RS256 is allowed in general, but this key is published as an EC key for ES256, so it cannot vouch for an RS256 token.
        Fake.ShapeNextIdToken = (header, _) => header["alg"] = "RS256";
        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenWhoseSignatureIsDerShapedInsteadOfFixedSize_IsRefused()
    {
        // JOSE wants the fixed 64-byte ES256 signature; a DER sequence is another encoding of a signature that does check out mathematically.
        Fake.SignNextIdTokenAsDer = true;

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenIssuedInTheFuture_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["iat"] = _world.Clock.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds();

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenNotValidYet_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["nbf"] = _world.Clock.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds();

        AssertRefused((await SignInAsync()).Completed);
    }

    [Theory]
    [InlineData("exp")]
    [InlineData("iat")]
    [InlineData("nbf")]
    public async Task AnIdTokenWithATimeTooLargeToBeADate_IsRefused_AndNeverThrows(string claim)
    {
        Fake.ShapeNextIdToken = (_, payload) => payload[claim] = long.MaxValue;

        AssertRefused((await SignInAsync()).Completed);
    }

    [Fact]
    public async Task AnIdTokenWithAHugeNegativeExpiry_IsRefused()
    {
        Fake.ShapeNextIdToken = (_, payload) => payload["exp"] = long.MinValue;

        AssertRefused((await SignInAsync()).Completed);
    }

    private static void AssertRefused(TuvimaIdSignInCompletion completed)
    {
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.InvalidToken, completed.Outcome);
        Assert.Null(completed.Verified);
    }

    [Fact]
    public async Task ANewSigningKeyTuvimaIdPublishes_IsFoundByReadingTheListAgain_ButNotMoreOftenThanOnceAMinute()
    {
        await SignInAsync();
        Assert.Equal(1, Fake.JwksRequestCount);

        Fake.RotateIdTokenKey();
        var tooSoon = await SignInAsync();
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.InvalidToken, tooSoon.Completed.Outcome);
        Assert.Equal(1, Fake.JwksRequestCount);

        _world.Clock.Advance(TimeSpan.FromSeconds(61));
        var later = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, later.Completed.Outcome);
        Assert.Equal(2, Fake.JwksRequestCount);
    }

    [Fact]
    public async Task WhenTheSigningKeysCannotBeRead_TheSignInIsUnreachable_NotTrusted()
    {
        Fake.JwksDown = true;

        var (_, completed) = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Unreachable, completed.Outcome);
        Assert.Null(completed.Verified);
    }

    [Fact]
    public async Task AFailedReadOfTheSigningKeys_IsRememberedForAMinute_SoCompletionsDoNotEachAskAgain()
    {
        Fake.JwksDown = true;

        var first = await SignInAsync();
        var second = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Unreachable, first.Completed.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Unreachable, second.Completed.Outcome);
        Assert.Equal(1, Fake.JwksRequestCount);

        Fake.JwksDown = false;
        _world.Clock.Advance(TimeSpan.FromSeconds(61));
        var later = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, later.Completed.Outcome);
        Assert.Equal(2, Fake.JwksRequestCount);
    }

    [Fact]
    public async Task WhenAnHourOldListOfSigningKeysCannotBeRefreshed_TheKeysAlreadyHeldAreStillUsed()
    {
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, (await SignInAsync()).Completed.Outcome);
        Fake.JwksDownAfterFirstRead = true;
        _world.Clock.Advance(TimeSpan.FromMinutes(61));

        var stale = await SignInAsync();
        var again = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, stale.Completed.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, again.Completed.Outcome);
        Assert.Equal(2, Fake.JwksRequestCount);
    }

    // ---- state ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AFloodOfStartedSignIns_StaysBounded_AndLetsTheOldestGoFirst()
    {
        var first = await BeginLinkedAsync();
        var firstCallback = Fake.CompleteBrowserSignIn(new Uri(first.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", Email));
        BeginTuvimaIdSignInResponse last = first;
        for (var i = 0; i < 205; i++)
        {
            _world.Clock.Advance(TimeSpan.FromSeconds(1));
            last = await _world.SignIn.BeginAsync(Start());
            Assert.Equal(TuvimaIdSignInBeginOutcomes.Started, last.Outcome);
        }

        var lastCallback = Fake.CompleteBrowserSignIn(new Uri(last.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", Email));
        var oldest = System.Web.HttpUtility.ParseQueryString(firstCallback.Query);
        var newest = System.Web.HttpUtility.ParseQueryString(lastCallback.Query);

        var dropped = await _world.SignIn.CompleteAsync(oldest["state"]!, oldest["code"], null, first.BrowserBinding!);
        var kept = await _world.SignIn.CompleteAsync(newest["state"]!, newest["code"], null, last.BrowserBinding!);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, dropped.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, kept.Outcome);
    }

    [Fact]
    public async Task AStateThatWasAlreadyUsed_IsRefused_AndNoSecondCodeIsExchanged()
    {
        var begun = await BeginLinkedAsync();
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", Email));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);

        var first = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);
        var replay = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Verified, first.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, replay.Outcome);
        Assert.Equal(1, Fake.CodeExchangeCount);
    }

    [Fact]
    public async Task AStateNobodyStarted_IsRefused_WithoutTalkingToTuvimaId()
    {
        await _world.LinkAsync();
        var before = Fake.Requests.Count;

        var completed = await _world.SignIn.CompleteAsync("a-guessed-state", "a-code", null, "binding");

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, completed.Outcome);
        Assert.Equal(before, Fake.Requests.Count);
    }

    [Fact]
    public async Task ASignInThatRanOut_IsRefused()
    {
        var begun = await BeginLinkedAsync();
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", Email));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);
        _world.Clock.Advance(TimeSpan.FromMinutes(11));

        var completed = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, completed.Outcome);
        Assert.Equal(0, Fake.CodeExchangeCount);
    }

    [Fact]
    public async Task ASignInFinishedInAnotherBrowser_IsRefused_AndTheStateIsUsedUp()
    {
        var begun = await BeginLinkedAsync();
        var callback = Fake.CompleteBrowserSignIn(new Uri(begun.AuthorizationUrl!), new FakeTuvimaId.FakePerson("p1", Email));
        var query = System.Web.HttpUtility.ParseQueryString(callback.Query);

        var other = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, "another-browsers-secret");
        var owner = await _world.SignIn.CompleteAsync(query["state"]!, query["code"], null, begun.BrowserBinding!);

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, other.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, owner.Outcome);
        Assert.Equal(0, Fake.CodeExchangeCount);
    }

    // ---- Tuvima ID says no ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhenTuvimaIdSendsAccessDenied_TheSignInIsDenied_WithNoCodeExchange()
    {
        Fake.RefuseSignIn = true;

        var (_, completed) = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Denied, completed.Outcome);
        Assert.Equal(0, Fake.CodeExchangeCount);
    }

    [Fact]
    public async Task WhenTheChecksRunAgainAtTheCodeExchange_AndFail_TheSignInIsDenied()
    {
        Fake.RefuseCodeExchange = true;

        var (_, completed) = await SignInAsync();

        Assert.Equal(TuvimaIdSignInCompleteOutcomes.Denied, completed.Outcome);
        Assert.Null(completed.Verified);
    }

    // ---- never while unlinked, never in a loop -------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhileUnlinked_BeginningAndCompleting_SendNothing()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy);

        var begun = await world.SignIn.BeginAsync(Start());
        var completed = await world.SignIn.CompleteAsync("state", "code", null, "binding");

        Assert.Equal(0, spy.Count);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.NotLinked, begun.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.StateInvalid, completed.Outcome);
        Assert.False(await world.SignIn.AcceptsIdentityAsync("tuvima_id", FakeTuvimaId.Issuer.AbsoluteUri, verifiedByEngine: true));
    }

    [Fact]
    public async Task WithTuvimaIdNotConfigured_NothingIsSent_AndItSaysComingSoon()
    {
        var spy = new SpyHandler();
        using var world = new TuvimaIdWorld(spy, enabled: false);

        var begun = await world.SignIn.BeginAsync(Start());
        var completed = await world.SignIn.CompleteAsync("state", "code", null, "binding");

        Assert.Equal(0, spy.Count);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.ComingSoon, begun.Outcome);
        Assert.Equal(TuvimaIdSignInCompleteOutcomes.ComingSoon, completed.Outcome);
        Assert.False(world.SignIn.IsAvailable);
    }

    [Fact]
    public async Task OnlyTheLinkedServersOwnTuvimaIdIdentity_IsAccepted()
    {
        await _world.LinkAsync();

        Assert.True(await _world.SignIn.AcceptsIdentityAsync("tuvima_id", FakeTuvimaId.Issuer.AbsoluteUri, verifiedByEngine: true));
        Assert.False(await _world.SignIn.AcceptsIdentityAsync("tuvima_id", "https://id.evil.test/", verifiedByEngine: true));
        Assert.False(await _world.SignIn.AcceptsIdentityAsync("oidc", FakeTuvimaId.Issuer.AbsoluteUri, verifiedByEngine: true));
    }

    [Fact]
    public async Task AnIdentityTheEngineDidNotVerifyItself_IsNeverTakenAsTuvimaIds_WhateverItsProviderIsCalled()
    {
        await _world.LinkAsync();

        Assert.False(await _world.SignIn.AcceptsIdentityAsync("tuvima_id", FakeTuvimaId.Issuer.AbsoluteUri, verifiedByEngine: false));
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_TheAnswerIsTyped_AndAnotherTryWaitsInsteadOfLooping()
    {
        await _world.LinkAsync();
        var pushes = 0;
        _world.Network.Intercept = request =>
        {
            if (request.RequestUri!.AbsolutePath != "/connect/par")
            {
                return null;
            }

            pushes++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        };

        var first = await _world.SignIn.BeginAsync(Start());
        var second = await _world.SignIn.BeginAsync(Start());

        Assert.Equal(TuvimaIdSignInBeginOutcomes.Unreachable, first.Outcome);
        Assert.Equal(30, first.RetryAfterSeconds);
        Assert.Equal(TuvimaIdSignInBeginOutcomes.Unreachable, second.Outcome);
        Assert.Equal(1, pushes);

        _world.Clock.Advance(TimeSpan.FromSeconds(31));
        await _world.SignIn.BeginAsync(Start());
        Assert.Equal(2, pushes);
    }

    [Fact]
    public async Task WhenTheServerWasUnlinkedOnTuvimaIdsSide_BeginningSaysSo()
    {
        await _world.LinkAsync();
        Fake.UnlinkOnTuvimaSide(Fake.LastRegisteredClientId!);

        var begun = await _world.SignIn.BeginAsync(Start());

        Assert.Equal(TuvimaIdSignInBeginOutcomes.UnlinkedByTuvimaId, begun.Outcome);
        Assert.Empty(Fake.PushedRequests);
    }

    [Fact]
    public async Task AnAddressThatIsNotRegistered_IsRefusedBeforeAnythingIsPushed()
    {
        await _world.LinkAsync();

        var begun = await _world.SignIn.BeginAsync(Start(origin: "http://203.0.113.9:5016"));

        Assert.Equal(TuvimaIdSignInBeginOutcomes.AddressNotRegistered, begun.Outcome);
        Assert.Empty(Fake.PushedRequests);
    }

    [Fact]
    public async Task ARequestThatIsNotUsable_IsRefusedBeforeAnythingIsSent()
    {
        await _world.LinkAsync();
        var before = Fake.Requests.Count;

        var badPath = await _world.SignIn.BeginAsync(Start(returnPath: "//evil.example"));
        var badEmail = await _world.SignIn.BeginAsync(Start(email: "not-an-email"));
        var longEmail = await _world.SignIn.BeginAsync(Start(email: new string('a', 250) + "@example.com"));
        var longName = await _world.SignIn.BeginAsync(Start(name: new string('n', 41)));
        var linkWithoutSession = await _world.SignIn.BeginAsync(Start(purpose: "link"));
        var oddPurpose = await _world.SignIn.BeginAsync(Start(purpose: "admin"));

        Assert.All(
            new[] { badPath, badEmail, longEmail, longName, linkWithoutSession, oddPurpose },
            answer => Assert.Equal(TuvimaIdSignInBeginOutcomes.BadRequest, answer.Outcome));
        Assert.Equal(before, Fake.Requests.Count);
    }

    [Fact]
    public async Task ALinkSignIn_CarriesTheLiveSession_ToTheVerifiedResult()
    {
        var account = Guid.NewGuid();
        var session = Guid.NewGuid();

        var (_, completed) = await SignInAsync(start: Start(purpose: "link", account: account, session: session));

        Assert.Equal("link", completed.Verified!.Purpose);
        Assert.Equal(account, completed.Verified.AccountId);
        Assert.Equal(session, completed.Verified.SessionId);
    }

    [Fact]
    public async Task WhenTuvimaIdRefusesThePushedRequest_TheAnswerIsRejected()
    {
        await _world.LinkAsync();
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/connect/par"
            ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_request\"}", Encoding.UTF8, "application/json") }
            : null;

        var begun = await _world.SignIn.BeginAsync(Start());

        Assert.Equal(TuvimaIdSignInBeginOutcomes.Rejected, begun.Outcome);
        Assert.Null(begun.AuthorizationUrl);
    }

    [Fact]
    public async Task ASubjectThatIsNeverShown_DoesNotAppearInAnyMessage()
    {
        var (begun, completed) = await SignInAsync();

        var sub = completed.Verified!.Subject;
        Assert.DoesNotContain(sub, begun.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(sub, completed.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(sub, begun.AuthorizationUrl!, StringComparison.Ordinal);
    }
}
