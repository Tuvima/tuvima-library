using System.Net;
using System.Text;
using MediaEngine.Domain.Authorization;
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
/// Signing in from outside without Tuvima ID (spec sign-in-without-email AC4, D4): the Dashboard's anonymous sign-in routes run against a
/// hand-written Engine, with the visitor's address set by a test header. Five tries a minute from one outside address, on every route that
/// takes a guess (password, two-step, passkey), the same refusal for an unknown name and a wrong password, and nothing for this computer.
/// </summary>
public sealed class OutsideSignInEndpointTests : IDisposable
{
    private const string AddressHeader = "X-Test-Remote-Address";
    private const string GenericRefusal = "That name or password isn&#39;t right.";
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"tuvima-outside-{Guid.NewGuid():N}");

    public OutsideSignInEndpointTests() => Directory.CreateDirectory(_configDirectory);

    public void Dispose()
    {
        if (Directory.Exists(_configDirectory))
        {
            Directory.Delete(_configDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task PasswordForm_FromOutside_IsSlowedAfterFiveTries_AndAnotherVisitorIsNotAffected()
    {
        await using var world = await StartWorldAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var answered = await world.PostLoginAsync("203.0.113.9", "sam", "wrong password");
            Assert.Equal(HttpStatusCode.Unauthorized, answered.StatusCode);
        }

        using var slowed = await world.PostLoginAsync("203.0.113.9", "sam", "wrong password");
        Assert.Equal(HttpStatusCode.TooManyRequests, slowed.StatusCode);
        Assert.True(slowed.Headers.TryGetValues("Retry-After", out var wait) && int.Parse(wait.Single()) >= 1);
        Assert.Equal(5, world.Engine.Count("/auth/login"));

        using var someoneElse = await world.PostLoginAsync("203.0.113.10", "sam", "wrong password");
        Assert.Equal(HttpStatusCode.Unauthorized, someoneElse.StatusCode);
    }

    [Fact]
    public async Task PasswordForm_AtHome_AllowsMoreThanFiveTries()
    {
        await using var world = await StartWorldAsync();

        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var answered = await world.PostLoginAsync("192.168.1.20", "sam", "wrong password");
            Assert.Equal(HttpStatusCode.Unauthorized, answered.StatusCode);
        }
    }

    [Fact]
    public async Task PasskeyRoutes_FromOutside_ShareTheSameFiveTriesAMinute()
    {
        await using var world = await StartWorldAsync();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var options = await world.PostJsonAsync("/auth/passkeys/login/options", "203.0.113.20", """{"sign_in_name":"sam"}""");
            Assert.NotEqual(HttpStatusCode.TooManyRequests, options.StatusCode);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var complete = await world.PostJsonAsync("/auth/passkeys/login/complete", "203.0.113.20", PasskeyCompleteBody);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, complete.StatusCode);
        }

        using var optionsSlowed = await world.PostJsonAsync("/auth/passkeys/login/options", "203.0.113.20", """{"sign_in_name":"sam"}""");
        using var completeSlowed = await world.PostJsonAsync("/auth/passkeys/login/complete", "203.0.113.20", PasskeyCompleteBody);
        Assert.Equal(HttpStatusCode.TooManyRequests, optionsSlowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, completeSlowed.StatusCode);
        // Only the two answered tries reached the Engine; the slowed ones never did.
        Assert.Equal(2, world.Engine.Count("/auth/passkeys/login/complete"));
    }

    [Fact]
    public async Task TwoStepAndRecoveryRoutes_FromOutside_AreCountedLikeThePasswordForm()
    {
        await using var world = await StartWorldAsync();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var twoStep = await world.PostFormAsync("/auth/login/two-step", "203.0.113.30", new() { ["pendingToken"] = "t", ["code"] = "000000" });
            Assert.NotEqual(HttpStatusCode.TooManyRequests, twoStep.StatusCode);
        }

        using var twoStepSlowed = await world.PostFormAsync("/auth/login/two-step", "203.0.113.30", new() { ["pendingToken"] = "t", ["code"] = "000000" });
        using var recoverSlowed = await world.PostFormAsync("/auth/recover", "203.0.113.30", new() { ["signInName"] = "sam" });
        using var loginSlowed = await world.PostLoginAsync("203.0.113.30", "sam", "guess");
        Assert.Equal(HttpStatusCode.TooManyRequests, twoStepSlowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, recoverSlowed.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, loginSlowed.StatusCode);
    }

    [Fact]
    public async Task AnUnknownNameAndAWrongPassword_GetTheSameRefusalFromOutside()
    {
        await using var world = await StartWorldAsync();

        var unknown = await world.LoginRefusalAsync("203.0.113.40", "nobody-here");
        var wrongPassword = await world.LoginRefusalAsync("203.0.113.41", "sam");

        Assert.Equal((HttpStatusCode.Unauthorized, true), (unknown.Status, unknown.Body.Contains(GenericRefusal, StringComparison.Ordinal)));
        Assert.Equal(unknown, wrongPassword);
    }

    [Fact]
    public async Task APausedSignIn_SaysTooManyTries_NotThatThePasswordWasWrong()
    {
        await using var world = await StartWorldAsync();

        var paused = await world.LoginRefusalAsync("203.0.113.42", "locked-out");

        Assert.Equal(HttpStatusCode.Unauthorized, paused.Status);
        Assert.Equal(SignInLockout.PageMessage, paused.Body);
    }

    [Fact]
    public async Task ThisComputerChoice_FromOutside_NeverReachesTheEngine()
    {
        await using var world = await StartWorldAsync();

        using var answered = await world.PostFormAsync("/auth/login", "203.0.113.50", new() { ["action"] = "this-computer", ["returnUrl"] = "/" });

        Assert.Equal(HttpStatusCode.Unauthorized, answered.StatusCode);
        Assert.Contains("Sign in with your name and password instead.", await answered.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, world.Engine.Count("/auth/this-computer"));
    }

    [Fact]
    public async Task ThisComputerChoice_FromAHomeAddress_IsStillPassedToTheEngine_WhichDecides()
    {
        await using var world = await StartWorldAsync();

        using var answered = await world.PostFormAsync("/auth/login", "192.168.1.20", new() { ["action"] = "this-computer", ["returnUrl"] = "/" });

        Assert.Equal(1, world.Engine.Count("/auth/this-computer"));
        Assert.Equal(HttpStatusCode.Unauthorized, answered.StatusCode);
    }

    [Fact]
    public async Task ARequestWithNoAddress_IsRefusedNotCountedInASharedBucket()
    {
        await using var world = await StartWorldAsync();

        using var refused = await world.PostLoginAsync(address: null, "sam", "guess");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(0, world.Engine.Count("/auth/login"));
    }

    private const string PasskeyCompleteBody = """{"credential_json":"{}","state":"s","device_id":"d","device_name":"n"}""";

    private async Task<World> StartWorldAsync()
    {
        var engine = new FakeEngine();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAntiforgery();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(new DashboardConfigurationReader(_configDirectory));
        var classifier = new IngressClassifier(proxyPort: null, trustedLocalNetworks: null);
        builder.Services.AddSingleton(classifier);
        builder.Services.AddAuthentication().AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(new MediaEngine.Domain.Configuration.PasswordResetDeliverySettings());
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(new SignInAttemptLimiter(classifier));
        builder.Services.AddScoped(sp => new DashboardIdentityClient(
            sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<IHttpContextAccessor>(), null, classifier));

        var engineApp = WebApplication.CreateBuilder();
        engineApp.WebHost.UseUrls("http://127.0.0.1:0");
        var engineHost = engineApp.Build();
        engineHost.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var answer = engine.Answer(context.Request.Path.Value ?? string.Empty, await reader.ReadToEndAsync());
            context.Response.StatusCode = (int)answer.Status;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(answer.Body);
        });
        await engineHost.StartAsync();
        var engineAddress = new Uri(engineHost.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        builder.Services.AddHttpClient("EngineIdentity", client => client.BaseAddress = engineAddress);

        var app = builder.Build();
        // The test sets where the visitor "is": no header means the connection has no address at all.
        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue(AddressHeader, out var value) && IPAddress.TryParse(value, out var address)
                ? address
                : null;
            await next();
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/test/antiforgery", (HttpContext context, IAntiforgery antiforgery) =>
            Results.Text(antiforgery.GetAndStoreTokens(context).RequestToken ?? string.Empty));
        app.MapDashboardAuthenticationEndpoints([]);
        await app.StartAsync();
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        return new World(app, engineHost, address, new HttpClient(handler), engine);
    }

    private sealed record Refusal(HttpStatusCode Status, string Body);

    private sealed class FakeEngine
    {
        private readonly List<string> _paths = [];

        public IReadOnlyList<string> Paths
        {
            get { lock (_paths) { return _paths.ToArray(); } }
        }

        public int Count(string path) => Paths.Count(candidate => candidate == path);

        public (HttpStatusCode Status, string Body) Answer(string path, string body)
        {
            lock (_paths)
            {
                _paths.Add(path);
            }

            return path switch
            {
                // What the Engine's password route really says: one sentence for everything except a locked account.
                "/auth/login" when body.Contains("locked-out", StringComparison.Ordinal) =>
                    (HttpStatusCode.Unauthorized, """{"title":"Authentication failed.","detail":"The credential is temporarily locked."}"""),
                "/auth/login" => (HttpStatusCode.Unauthorized, """{"title":"Authentication failed.","detail":"Invalid credentials."}"""),
                "/auth/this-computer" => (HttpStatusCode.NotFound, """{"title":"Not found."}"""),
                _ => (HttpStatusCode.NotFound, "{}"),
            };
        }
    }

    private sealed class World(WebApplication dashboard, WebApplication engineHost, Uri address, HttpClient client, FakeEngine engine) : IAsyncDisposable
    {
        public FakeEngine Engine { get; } = engine;

        public Task<HttpResponseMessage> PostLoginAsync(string? address, string signInName, string password) =>
            PostFormAsync("/auth/login", address, new()
            {
                ["action"] = "login",
                ["signInName"] = signInName,
                ["password"] = password,
                ["returnUrl"] = "/",
            });

        public async Task<Refusal> LoginRefusalAsync(string address, string signInName)
        {
            using var response = await PostLoginAsync(address, signInName, "not the password");
            // The page carries a fresh form token and device id; only the sentence the person reads is compared.
            var page = await response.Content.ReadAsStringAsync();
            var sentence = page.Contains(GenericRefusal, StringComparison.Ordinal) ? GenericRefusal
                : page.Contains(SignInLockout.PageMessage, StringComparison.Ordinal) ? SignInLockout.PageMessage
                : page;
            return new Refusal(response.StatusCode, sentence);
        }

        public async Task<HttpResponseMessage> PostFormAsync(string path, string? address, Dictionary<string, string> fields)
        {
            using var tokenRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(Address, "/test/antiforgery"));
            using var tokenResponse = await Client.SendAsync(tokenRequest);
            var token = await tokenResponse.Content.ReadAsStringAsync();
            var cookie = tokenResponse.Headers.GetValues("Set-Cookie")
                .Select(value => value.Split(';')[0])
                .Single(value => value.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
            fields["__RequestVerificationToken"] = token;
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Address, path)) { Content = new FormUrlEncodedContent(fields) };
            request.Headers.Add("Cookie", cookie);
            if (address is not null)
            {
                request.Headers.Add(AddressHeader, address);
            }

            return await Client.SendAsync(request);
        }

        public async Task<HttpResponseMessage> PostJsonAsync(string path, string address, string json)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Address, path)) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Add(AddressHeader, address);
            return await Client.SendAsync(request);
        }

        private Uri Address { get; } = address;

        private HttpClient Client { get; } = client;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await dashboard.StopAsync();
            await dashboard.DisposeAsync();
            await engineHost.StopAsync();
            await engineHost.DisposeAsync();
        }
    }
}
