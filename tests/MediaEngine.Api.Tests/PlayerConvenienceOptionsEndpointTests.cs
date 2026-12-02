using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// <c>/api/v1/playback/conveniences/options</c> (spec player-conveniences D4, D5, D8): the one list of skipping choices every app draws, on the real route
/// with a real temp data store and the real playback settings service. The caller's profile comes from the token claim alone and only the
/// choices the list offers can be saved.
/// </summary>
public sealed class PlayerConvenienceOptionsEndpointTests : IAsyncLifetime
{
    private const string Route = "/api/v1/playback/conveniences/options";

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tuvima-conveniences-{Guid.NewGuid():N}.db");
    private readonly Guid _mary = Guid.NewGuid();
    private readonly Guid _tom = Guid.NewGuid();
    private readonly Actor _actor = new();
    private DatabaseConnection _database = null!;
    private UserPlaybackSettingsService _settings = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _database = new DatabaseConnection(_path);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        foreach (var (id, name) in new[] { (_mary, "Mary"), (_tom, "Tom") })
        {
            await ProfileTestData.InsertAsync(_database, new Profile
            {
                Id = id,
                DisplayName = name,
                AvatarColor = "#7C4DFF",
                Role = ProfileRole.StandardUser,
                CreatedAt = DateTimeOffset.UtcNow,
            });
        }

        _settings = new UserPlaybackSettingsService(_database, new ProfileRepository(_database));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddAuthorization(options =>
            options.AddPolicy(AuthPolicies.Authenticated, policy => policy.RequireAuthenticatedUser()));
        builder.Services.AddSingleton(_actor);
        builder.Services.AddSingleton<IUserPlaybackSettingsService>(_settings);
        builder.Services.AddSingleton<IRequestAuthorityResolver, ActorAuthorityResolver>();
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, ScopeEvaluator>();
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapPlayerConvenienceEndpoints();
        await _app.StartAsync();
        var address = new Uri(_app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        _client = new HttpClient { BaseAddress = address };

        _actor.ProfileId = _mary;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _database.Dispose();
        using (var pool = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path}"))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(pool);
        }

        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }

    [Fact]
    public async Task ANewPerson_SeesTheSixRowsWithAskAndTheDefaultSkipLengths()
    {
        var list = await _client.GetFromJsonAsync<VideoPlaybackOptionsDto>(Route);

        Assert.NotNull(list);
        Assert.Equal(
            [
                PlayerConvenienceOptionIds.AutoSkipIntro, PlayerConvenienceOptionIds.AutoSkipCredits, PlayerConvenienceOptionIds.AutoSkipRecap,
                PlayerConvenienceOptionIds.AutoSkipCommercials, PlayerConvenienceOptionIds.SkipBackSeconds, PlayerConvenienceOptionIds.SkipForwardSeconds,
            ],
            list.Options.Select(option => option.Id));
        Assert.Equal(["ask", "ask", "ask", "ask", "10", "30"], list.Options.Select(option => option.Value));
    }

    [Fact]
    public async Task AChoice_IsSavedOnTheCallersProfileAndComesBackInTheRefreshedList()
    {
        using var saved = await _client.PutAsJsonAsync(Route, new SetVideoOptionRequest { Id = PlayerConvenienceOptionIds.AutoSkipIntro, Value = "auto" });
        using var length = await _client.PutAsJsonAsync(Route, new SetVideoOptionRequest { Id = PlayerConvenienceOptionIds.SkipForwardSeconds, Value = "60" });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var refreshed = await length.Content.ReadFromJsonAsync<VideoPlaybackOptionsDto>();
        Assert.Equal("auto", refreshed!.Options.Single(option => option.Id == PlayerConvenienceOptionIds.AutoSkipIntro).Value);
        Assert.Equal("60", refreshed.Options.Single(option => option.Id == PlayerConvenienceOptionIds.SkipForwardSeconds).Value);

        var mary = await _settings.GetAsync(_mary);
        Assert.Equal("auto", mary.Watching.AutoSkipIntro);
        Assert.Equal(60, mary.Watching.SkipForwardSeconds);
        var tom = await _settings.GetAsync(_tom);
        Assert.Equal("ask", tom.Watching.AutoSkipIntro);
        Assert.Equal(30, tom.Watching.SkipForwardSeconds);
    }

    [Theory]
    [InlineData("skip_forward_seconds", "90")]
    [InlineData("skip_back_seconds", "7")]
    [InlineData("auto_skip_credits", "sometimes")]
    [InlineData("max_resolution", "auto")]
    public async Task AChoiceTheListDoesNotOffer_IsRefusedAndNothingIsSaved(string id, string value)
    {
        using var response = await _client.PutAsJsonAsync(Route, new SetVideoOptionRequest { Id = id, Value = value });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var mary = await _settings.GetAsync(_mary);
        Assert.Equal(30, mary.Watching.SkipForwardSeconds);
        Assert.Equal(10, mary.Watching.SkipBackSeconds);
        Assert.Equal("ask", mary.Watching.AutoSkipCredits);
    }

    [Fact]
    public async Task ARequestWithoutAProfile_CannotSaveAChoice()
    {
        _actor.ProfileId = null;

        using var response = await _client.PutAsJsonAsync(Route, new SetVideoOptionRequest { Id = PlayerConvenienceOptionIds.AutoSkipIntro, Value = "auto" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ASaveNeedsPlaybackWrite_AndAReadNeedsPlaybackRead()
    {
        _actor.Denied = ClientApiScopes.PlaybackWrite;
        using var write = await _client.PutAsJsonAsync(Route, new SetVideoOptionRequest { Id = PlayerConvenienceOptionIds.AutoSkipIntro, Value = "auto" });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.Contains("insufficient_scope", await write.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        _actor.Denied = ClientApiScopes.PlaybackRead;
        using var read = await _client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
    }

    [Fact]
    public async Task ThePersonCannotChooseWhoseListTheySee_NoQueryOrHeaderSelectsAProfile()
    {
        var tom = await _settings.GetAsync(_tom);
        tom.Watching.AutoSkipIntro = "auto";
        await _settings.UpdateAsync(_tom, tom);

        var list = await _client.GetFromJsonAsync<VideoPlaybackOptionsDto>($"{Route}?profileId={_tom:D}");

        Assert.Equal("ask", list!.Options.Single(option => option.Id == PlayerConvenienceOptionIds.AutoSkipIntro).Value);
    }

    private sealed class Actor
    {
        public Guid? ProfileId { get; set; }
        public string? Denied { get; set; }
    }

    private sealed class ActorAuthorityResolver(Actor actor) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(new RequestAuthority(
                PrincipalKind.DelegatedUserClient, true, Guid.NewGuid(), actor.ProfileId,
                ApplicationId: BuiltInApplicationIds.NativeClient, DeviceId: Guid.NewGuid()));
    }

    private sealed class ScopeEvaluator(Actor actor) : MediaEngine.Domain.Contracts.IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(RequestAuthority authority,
            AuthorizationRequirement requirement, ResourceAuthorizationContext? resource,
            CancellationToken ct = default) =>
            ValueTask.FromResult(requirement.ApplicationPermission is { } permission && permission.Value == actor.Denied
                ? AuthorizationDecision.Deny(AuthorizationDenialReason.MissingPermission)
                : AuthorizationDecision.Allow());
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, Actor actor)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "conveniences-test") };
            if (actor.ProfileId is { } profileId)
            {
                claims.Add(new Claim(TuvimaClaimTypes.ActiveProfileId, profileId.ToString("D")));
            }

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
