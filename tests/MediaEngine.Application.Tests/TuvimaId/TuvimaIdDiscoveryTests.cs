using System.Net;
using System.Text;
using System.Text.Json;
using MediaEngine.Application.TuvimaId;

namespace MediaEngine.Application.Tests.TuvimaId;

/// <summary>
/// Discovery is trusted only when it stays on the issuer's own site (contract 2): every address that receives the server's assertions or tokens
/// must have the issuer's scheme, host and port, and the issuer the document announces must be the one asked.
/// </summary>
public sealed class TuvimaIdDiscoveryTests : IDisposable
{
    private readonly TuvimaIdWorld _world = new();

    public void Dispose() => _world.Dispose();

    private static Dictionary<string, object?> Document() => new()
    {
        ["issuer"] = "https://id.test/",
        ["authorization_endpoint"] = "https://id.test/connect/authorize",
        ["pushed_authorization_request_endpoint"] = "https://id.test/connect/par",
        ["token_endpoint"] = "https://id.test/connect/token",
        ["device_authorization_endpoint"] = "https://id.test/connect/device",
        ["end_session_endpoint"] = "https://id.test/connect/logout",
        ["jwks_uri"] = "https://id.test/.well-known/jwks",
        ["tuvima_plan_proof_keys_uri"] = "https://id.test/.well-known/plan-proof-keys",
        ["tuvima_servers_api"] = "https://id.test/api/servers/",
    };

    private void Serve(Dictionary<string, object?> document, int? paddingBytes = null)
    {
        var json = JsonSerializer.Serialize(document.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value));
        if (paddingBytes is { } padding)
        {
            json = json[..^1] + ",\"padding\":\"" + new string('x', padding) + "\"}";
        }

        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/.well-known/openid-configuration"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
            : null;
    }

    [Fact]
    public async Task ADocumentThatStaysOnTheIssuersSite_IsAccepted()
    {
        Serve(Document());

        var result = await _world.Discovery.GetAsync();

        Assert.Equal(TuvimaIdDiscoveryFailure.None, result.Failure);
        Assert.Equal("https://id.test/connect/token", result.Endpoints!.Token.AbsoluteUri);
        Assert.Equal("https://id.test/api/servers/", result.Endpoints.ServersApi.AbsoluteUri);
    }

    [Theory]
    [InlineData("issuer", "https://evil.test/")]
    [InlineData("issuer", "https://id.test/other/")]
    [InlineData("token_endpoint", "https://evil.test/connect/token")]
    [InlineData("device_authorization_endpoint", "https://evil.test/connect/device")]
    [InlineData("tuvima_servers_api", "https://evil.test/api/servers/")]
    [InlineData("pushed_authorization_request_endpoint", "https://evil.test/connect/par")]
    [InlineData("authorization_endpoint", "https://evil.test/connect/authorize")]
    [InlineData("token_endpoint", "https://id.test.evil.test/connect/token")]
    [InlineData("token_endpoint", "http://id.test/connect/token")]
    [InlineData("tuvima_servers_api", "http://id.test/api/servers/")]
    [InlineData("token_endpoint", "https://id.test:8443/connect/token")]
    [InlineData("tuvima_servers_api", "https://id.test:8443/api/servers/")]
    [InlineData("token_endpoint", "https://user:secret@id.test/connect/token")]
    [InlineData("token_endpoint", "not an address")]
    [InlineData("token_endpoint", null)]
    [InlineData("device_authorization_endpoint", null)]
    [InlineData("tuvima_servers_api", null)]
    public async Task AnAddressOnAnotherSite_SchemePortOrWithoutOne_MakesTheWholeDocumentUntrusted(string name, string? value)
    {
        var document = Document();
        document[name] = value;
        Serve(document);

        var result = await _world.Discovery.GetAsync();

        Assert.Equal(TuvimaIdDiscoveryFailure.Invalid, result.Failure);
        Assert.Null(result.Endpoints);
    }

    [Fact]
    public async Task ADocumentLargerThanItNeedsToBe_IsRefused()
    {
        Serve(Document(), paddingBytes: 300 * 1024);

        var result = await _world.Discovery.GetAsync();

        Assert.Equal(TuvimaIdDiscoveryFailure.Invalid, result.Failure);
    }

    [Fact]
    public async Task ADocumentThatIsNotJson_IsRefused()
    {
        _world.Network.Intercept = request => request.RequestUri!.AbsolutePath == "/.well-known/openid-configuration"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>captive portal</html>") }
            : null;

        Assert.Equal(TuvimaIdDiscoveryFailure.Invalid, (await _world.Discovery.GetAsync()).Failure);
    }

    [Fact]
    public async Task AnUntrustedDocument_MeansNothingIsSentToItsAddresses_WhenLinkingIsStarted()
    {
        var document = Document();
        document["device_authorization_endpoint"] = "https://evil.test/connect/device";
        Serve(document);
        var reached = false;
        var serve = _world.Network.Intercept;
        _world.Network.Intercept = request =>
        {
            reached |= request.RequestUri!.Host == "evil.test";
            return serve!(request);
        };

        var started = await _world.Links.StartLinkAsync(TuvimaIdWorld.ServerName);

        Assert.Equal(MediaEngine.Contracts.TuvimaId.TuvimaIdStartOutcomes.Unreachable, started.Outcome);
        Assert.False(reached);
        Assert.Empty(_world.Fake.Requests);
    }

    [Theory]
    [InlineData("ftp://localhost/jwks")]
    [InlineData("file://localhost/jwks")]
    [InlineData("javascript:alert(1)")]
    public async Task AnOptionalAddressThatIsNeitherHttpsNorHttpToThisComputer_IsLeftOut(string address)
    {
        var document = Document();
        document["jwks_uri"] = address;
        document["end_session_endpoint"] = address;
        Serve(document);

        var result = await _world.Discovery.GetAsync();

        Assert.Equal(TuvimaIdDiscoveryFailure.None, result.Failure);
        Assert.Null(result.Endpoints!.Jwks);
        Assert.Null(result.Endpoints.EndSession);
    }

    [Fact]
    public async Task AnOptionalAddressOnHttps_IsKept()
    {
        Serve(Document());

        var result = await _world.Discovery.GetAsync();

        Assert.Equal("https://id.test/.well-known/jwks", result.Endpoints!.Jwks!.AbsoluteUri);
    }
}
