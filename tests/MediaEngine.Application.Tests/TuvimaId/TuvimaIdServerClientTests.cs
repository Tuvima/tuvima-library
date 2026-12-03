using System.Buffers.Text;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// The server access token and the one client later packets call Tuvima ID with (contract 3.3): the exact client assertion rules, the token kept
/// for its life, and the fake Tuvima ID's own strictness (which later packets rely on).
/// </summary>
public sealed class TuvimaIdServerClientTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task ALinkedServer_GetsAServerTokenAndCallsItsOwnRecord()
    {
        await _world.LinkAsync();

        var result = await _world.ServerClient.GetAsync("me");

        Assert.True(result.Succeeded);
        Assert.Equal(_world.Fake.LastRegisteredClientId, TuvimaIdJsonForTests.Read(result.Body, "clientId"));
        var tokenRequest = _world.Fake.Requests.Last(request => request.Path == "/connect/token");
        Assert.Equal("client_credentials", tokenRequest.Form["grant_type"]);
        Assert.Equal("server", tokenRequest.Form["scope"]);
        Assert.Equal(_world.Fake.LastRegisteredClientId, tokenRequest.Form["client_id"]);
        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", tokenRequest.Form["client_assertion_type"]);
        Assert.Empty(_world.Fake.AssertionRejections);
    }

    [Fact]
    public async Task TheClientAssertion_FollowsEveryRuleOfTheContract()
    {
        await _world.LinkAsync();
        using var key = await _world.Keys.LoadAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        var now = _world.Clock.GetUtcNow();

        var assertion = TuvimaIdJose.CreateClientAssertion(key!, clientId, FakeTuvimaId.Issuer.AbsoluteUri, now);

        var parts = assertion.Split('.');
        var header = JsonNode.Parse(Base64Url.DecodeFromChars(parts[0]))!.AsObject();
        var payload = JsonNode.Parse(Base64Url.DecodeFromChars(parts[1]))!.AsObject();
        Assert.Equal("ES256", (string?)header["alg"]);
        Assert.Equal("client-authentication+jwt", (string?)header["typ"]);
        Assert.Equal("https://id.test/", (string?)payload["aud"]);
        Assert.Equal(clientId, (string?)payload["iss"]);
        Assert.Equal(clientId, (string?)payload["sub"]);
        Assert.Equal(now.ToUnixTimeSeconds(), (long)payload["iat"]!);
        Assert.InRange((long)payload["exp"]! - (long)payload["iat"]!, 1, 300);
        Assert.False(string.IsNullOrEmpty((string?)payload["jti"]));
        Assert.Equal(64, Base64Url.DecodeFromChars(parts[2]).Length);
    }

    [Fact]
    public async Task EveryAssertion_HasItsOwnJti()
    {
        await _world.LinkAsync();
        using var key = await _world.Keys.LoadAsync();
        var jtis = Enumerable.Range(0, 50)
            .Select(_ => TuvimaIdJose.CreateClientAssertion(key!, "srv_x", FakeTuvimaId.Issuer.AbsoluteUri, _world.Clock.GetUtcNow()))
            .Select(assertion => (string?)JsonNode.Parse(Base64Url.DecodeFromChars(assertion.Split('.')[1]))!["jti"])
            .ToList();

        Assert.Equal(50, jtis.Distinct().Count());
    }

    [Fact]
    public async Task TheServerToken_IsKeptForItsLife_ThenAskedForAgainWithANewAssertion()
    {
        await _world.LinkAsync();
        var before = _world.Fake.TokenRequestCount;

        await _world.ServerClient.GetAsync("me");
        await _world.ServerClient.GetAsync("me");
        Assert.Equal(before + 1, _world.Fake.TokenRequestCount);

        _world.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.True((await _world.ServerClient.GetAsync("me")).Succeeded);

        Assert.Equal(before + 2, _world.Fake.TokenRequestCount);
        Assert.Empty(_world.Fake.AssertionRejections);
    }

    [Fact]
    public async Task ATokenTuvimaIdEndedEarly_IsReplacedOnceAndTheCallRepeated()
    {
        await _world.LinkAsync();
        await _world.ServerClient.GetAsync("me");
        var first = true;
        _world.Network.Intercept = request =>
        {
            if (first && request.RequestUri!.AbsolutePath == "/api/servers/me")
            {
                first = false;
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            return null;
        };

        var result = await _world.ServerClient.GetAsync("me");

        Assert.True(result.Succeeded);
        Assert.Equal(2, _world.Fake.Requests.Count(request => request.Path == "/connect/token" && request.Form.GetValueOrDefault("grant_type") == "client_credentials"));
    }

    [Fact]
    public async Task TheClient_OffersGetPatchPutAndDelete_WithTheBearerToken()
    {
        await _world.LinkAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;

        var renamed = await _world.ServerClient.PatchAsync("me", new { name = "New name" });
        var person = await _world.ServerClient.PutAsync("me/people/abc", new { name = "Alex" });
        var proof = await _world.ServerClient.GetAsync("me/plan-proof");

        Assert.Equal(204, renamed.StatusCode);
        Assert.Equal("New name", _world.Fake.ServerName(clientId));
        Assert.Equal(404, person.StatusCode); // contract 3.4: a person this server has never seen sign in is not_found
        Assert.Equal("plan-proof-1", TuvimaIdJsonForTests.Read(proof.Body, "planProof"));
        Assert.All(_world.Fake.Requests.Where(request => request.Path.StartsWith("/api/servers/me", StringComparison.Ordinal)), request => Assert.True(request.HadBearer));

        var gone = await _world.ServerClient.DeleteAsync("me");
        Assert.Equal(204, gone.StatusCode);
        Assert.False(_world.Fake.HasServers);
    }

    [Fact]
    public async Task ASuspendedServer_GetsTheReasonFromTuvimaId()
    {
        await _world.LinkAsync();
        _world.Fake.SuspendServer(_world.Fake.LastRegisteredClientId!, "Payment problem");

        var result = await _world.ServerClient.GetAsync("me/plan-proof");

        Assert.Equal(403, result.StatusCode);
        Assert.Equal("suspended", result.ErrorCode);
    }

    [Theory]
    [InlineData("/api/servers/me")]
    [InlineData("https://elsewhere.example/steal")]
    [InlineData("../other")]
    [InlineData("me/../../x")]
    [InlineData("\\me")]
    public async Task APathThatLeavesTheServersApi_IsRefusedBeforeAnythingIsSent(string path)
    {
        await _world.LinkAsync();
        var before = _world.Fake.Requests.Count;

        await Assert.ThrowsAsync<ArgumentException>(() => _world.ServerClient.GetAsync(path));

        Assert.Equal(before, _world.Fake.Requests.Count);
    }

    [Fact]
    public async Task WhenTuvimaIdCannotBeReached_TheCallSaysSo_AndTheLinkStays()
    {
        await _world.LinkAsync();
        _world.Network.Intercept = _ => throw new HttpRequestException("network down");

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.Unreachable, result.Outcome);
        Assert.True((await _world.Repository.GetAsync())!.IsLinked);
    }

    [Fact]
    public async Task ATokenEndpointThatIsDown_IsNotTakenForAnUnlink()
    {
        await _world.LinkAsync();
        _world.Fake.TokenEndpointDown = true;

        var result = await _world.ServerClient.GetAsync("me");

        Assert.Equal(TuvimaIdCallOutcome.Unreachable, result.Outcome);
        Assert.True((await _world.Repository.GetAsync())!.IsLinked);
        Assert.Equal(TuvimaIdKeyState.Present, await _world.Keys.GetStateAsync());
    }

    // ---- the fake's strictness: later packets rely on it ---------------------------------------------------------------------------------

    [Fact]
    public async Task TheFakeRefusesAReusedJti_AWrongAudience_ALongLife_AndAWrongType()
    {
        await _world.LinkAsync();
        using var key = await _world.Keys.LoadAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        var now = _world.Clock.GetUtcNow();
        var life = TimeSpan.FromSeconds(120);
        var audience = FakeTuvimaId.Issuer.AbsoluteUri;

        var good = FakeTuvimaId.SignAssertion(key!, clientId, audience, now, life, jti: "once");
        Assert.Equal(HttpStatusCode.OK, await PostTokenAsync(clientId, good));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostTokenAsync(clientId, good));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostTokenAsync(clientId, FakeTuvimaId.SignAssertion(key!, clientId, "https://id.test", now, life)));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostTokenAsync(clientId, FakeTuvimaId.SignAssertion(key!, clientId, "https://id.test/connect/token", now, life)));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostTokenAsync(clientId, FakeTuvimaId.SignAssertion(key!, clientId, audience, now, TimeSpan.FromMinutes(10))));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostTokenAsync(clientId, FakeTuvimaId.SignAssertion(key!, clientId, audience, now, life, type: "JWT")));

        using var stranger = TuvimaIdJose.NewKey();
        Assert.Equal(HttpStatusCode.Unauthorized, await PostTokenAsync(clientId, FakeTuvimaId.SignAssertion(stranger, clientId, audience, now, life)));
        Assert.Equal(
            ["jti_reused", "wrong_aud", "wrong_aud", "exp_too_long", "wrong_typ", "bad_signature"],
            _world.Fake.AssertionRejections);
    }

    [Fact]
    public async Task TheFakePushedAuthorizationEndpoint_AcceptsTheServersAssertion()
    {
        await _world.LinkAsync();
        using var key = await _world.Keys.LoadAsync();
        var clientId = _world.Fake.LastRegisteredClientId!;
        var assertion = TuvimaIdJose.CreateClientAssertion(key!, clientId, FakeTuvimaId.Issuer.AbsoluteUri, _world.Clock.GetUtcNow());
        using var http = new HttpClient(_world.Fake);

        var response = await http.PostAsync(
            "https://id.test/connect/par",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["client_assertion_type"] = TuvimaIdJose.AssertionType,
                ["client_assertion"] = assertion,
                ["response_type"] = "code",
                ["redirect_uri"] = TuvimaIdWorld.HomeOrigin + "/auth/tuvima/callback",
                ["code_challenge"] = new string('a', 43),
                ["code_challenge_method"] = "S256",
                ["state"] = "s",
                ["nonce"] = "n",
                ["scope"] = "openid profile",
            }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task TheFakeChangesFeed_ReturnsQueuedChangesToTheServer()
    {
        await _world.LinkAsync();
        _world.Fake.QueueChange(new JsonObject { ["type"] = "plan_changed" });

        var result = await _world.ServerClient.GetAsync("me/changes?after=cur-1-0");

        Assert.True(result.Succeeded);
        Assert.Contains("plan_changed", result.Body, StringComparison.Ordinal);
    }

    private async Task<HttpStatusCode> PostTokenAsync(string clientId, string assertion)
    {
        using var http = new HttpClient(_world.Fake);
        var response = await http.PostAsync(
            "https://id.test/connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = clientId,
                ["scope"] = "server",
                ["client_assertion_type"] = TuvimaIdJose.AssertionType,
                ["client_assertion"] = assertion,
            }));
        return response.StatusCode;
    }
}

internal static class TuvimaIdJsonForTests
{
    public static string? Read(string? body, string name) => (string?)JsonNode.Parse(body ?? "{}")?[name];
}
