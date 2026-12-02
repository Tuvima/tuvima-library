using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The Mobile versions settings, status, pause, resume and measure actions (spec mobile-versions-of-films), run through the real route table
/// on a real temp config folder and data store; only the signed-in administrator is faked. Who may call each action is checked in
/// <c>MappedEndpointInventoryTests</c>; what the film actions do is checked in the Application tests.
/// </summary>
public sealed class MobileVersionEndpointTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"tuvima_mobile_versions_api_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;

    public MobileVersionEndpointTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
    }

    public void Dispose()
    {
        _database.Dispose();
        _configuration.Dispose();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A temp folder that cannot be removed is cleaned up by the operating system later.
        }
    }

    [Fact]
    public async Task TheSettings_StartAsTheSpecDefaults_AndASavedChangeComesBack()
    {
        await using var app = await StartAsync();

        var first = (await app.Client.GetFromJsonAsync<MobileVersionSettingsDto>("/settings/mobile-versions"))!;
        Assert.True(first.Enabled);
        Assert.False(first.AlsoWhenIdle);
        Assert.Equal(0.5, first.BackgroundSlotShare);
        Assert.Equal(7, first.ActiveHours.Count);
        Assert.All(first.ActiveHours, day => Assert.Equal([1, 2, 3, 4], day.Hours));

        first.AlsoWhenIdle = true;
        first.ActiveHours.Single(day => day.Day == "sunday").Hours = [2, 3];
        using var saved = await app.Client.PutAsJsonAsync("/settings/mobile-versions", first);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var again = (await app.Client.GetFromJsonAsync<MobileVersionSettingsDto>("/settings/mobile-versions"))!;
        Assert.True(again.AlsoWhenIdle);
        Assert.Equal([2, 3], again.ActiveHours.Single(day => day.Day == "sunday").Hours);
        Assert.True(File.Exists(Path.Combine(_root, "config", "mobile-versions.json")));
    }

    [Fact]
    public async Task SettingsThatAreNotValid_AreRefusedWithAPlainReason_AndNothingIsSaved()
    {
        await using var app = await StartAsync();
        var page = (await app.Client.GetFromJsonAsync<MobileVersionSettingsDto>("/settings/mobile-versions"))!;
        page.BackgroundSlotShare = 0;

        using var refused = await app.Client.PutAsJsonAsync("/settings/mobile-versions", page);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("share of this computer", await refused.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(_root, "config", "mobile-versions.json")));
    }

    [Fact]
    public async Task AFreshComputer_ReportsNotMeasured_AndMeasureAnswersAcceptedWithoutStartingAnythingYet()
    {
        await using var app = await StartAsync();

        var status = (await app.Client.GetFromJsonAsync<MobileVersionStatusDto>("/settings/mobile-versions/status"))!;
        using var measure = await app.Client.PostAsync("/settings/mobile-versions/measure", null);

        Assert.Equal("not_measured", status.State);
        Assert.Empty(status.Measurements);
        Assert.Equal(HttpStatusCode.Accepted, measure.StatusCode);
        var answer = (await measure.Content.ReadFromJsonAsync<MobileVersionStatusDto>())!;
        Assert.Equal("not_measured", answer.State);
    }

    [Fact]
    public async Task PauseAndResume_ChangeTheStateTheStatusReports()
    {
        await using var app = await StartAsync();

        using var paused = await app.Client.PostAsJsonAsync("/settings/mobile-versions/pause", new MobileVersionPauseRequest { UntilResumed = true });
        var whilePaused = (await app.Client.GetFromJsonAsync<MobileVersionStatusDto>("/settings/mobile-versions/status"))!;
        using var resumed = await app.Client.PostAsync("/settings/mobile-versions/resume", null);
        var afterwards = (await app.Client.GetFromJsonAsync<MobileVersionStatusDto>("/settings/mobile-versions/status"))!;

        Assert.Equal(HttpStatusCode.OK, paused.StatusCode);
        Assert.Equal(("paused", true), (whilePaused.State, whilePaused.PausedUntilResumed));
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.NotEqual("paused", afterwards.State);
    }

    [Fact]
    public async Task APauseWithoutAUsefulLength_IsRefused()
    {
        await using var app = await StartAsync();

        using var refused = await app.Client.PostAsJsonAsync("/settings/mobile-versions/pause", new MobileVersionPauseRequest());

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    private async Task<TestApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthPolicies.Administrator, policy => policy.RequireAuthenticatedUser());
            options.AddPolicy(AuthPolicies.AdministratorEligibility, policy => policy.RequireAuthenticatedUser());
        });
        builder.Services.AddSingleton(new MobileVersionStatusService(
            new MobileVersionSettingsService(_configuration, NullLogger<MobileVersionSettingsService>.Instance),
            new MediaVersionRepository(_database),
            new ConversionSpeedMeasurementRepository(_database),
            new NotYetMeasuredMeasurementRunner(),
            _configuration,
            new NoFolders(),
            TimeProvider.System));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapMobileVersionEndpoints();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        return new TestApplication(app, new Uri(addresses!.Addresses.Single()));
    }

    private sealed class NoFolders : ILibraryFolderResolver
    {
        public LibraryFolderEntry? ResolveById(string libraryId) => null;

        public LibraryFolderEntry? ResolveForPath(string absolutePath) => null;

        public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath) => null;

        public string? ResolveSourcePath(string absolutePath) => null;
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-test")], Scheme.Name)),
                Scheme.Name)));
    }

    private sealed class TestApplication(WebApplication app, Uri address) : IAsyncDisposable
    {
        public HttpClient Client { get; } = new() { BaseAddress = address };

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
