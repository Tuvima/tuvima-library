using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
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
    private readonly FakeFfmpeg _ffmpeg = new();
    private readonly ConversionSpeedMeasurementRunner _runner;

    public MobileVersionEndpointTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "config"));
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(Path.Combine(_root, "library.db"));
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(Path.Combine(_root, "config"));
        _runner = new ConversionSpeedMeasurementRunner(
            _ffmpeg, _configuration, new ConversionSpeedMeasurementRepository(_database), TimeProvider.System,
            NullLogger<ConversionSpeedMeasurementRunner>.Instance);
    }

    public void Dispose()
    {
        _runner.Dispose();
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
    public async Task AFreshComputer_ReportsNotMeasured_AndMeasureAnswersAcceptedAndReallyStartsTheMeasurement()
    {
        await using var app = await StartAsync();

        var status = (await app.Client.GetFromJsonAsync<MobileVersionStatusDto>("/settings/mobile-versions/status"))!;
        using var measure = await app.Client.PostAsync("/settings/mobile-versions/measure", null);

        Assert.Equal("not_measured", status.State);
        Assert.True(status.NeedsMeasuring);
        Assert.Empty(status.Measurements);
        Assert.Equal(HttpStatusCode.Accepted, measure.StatusCode);

        MobileVersionStatusDto measured;
        var give = DateTime.UtcNow.AddSeconds(15);
        do
        {
            await Task.Delay(25);
            measured = (await app.Client.GetFromJsonAsync<MobileVersionStatusDto>("/settings/mobile-versions/status"))!;
        }
        while (measured.Measurements.Count < 2 && DateTime.UtcNow < give);

        Assert.Equal([MobileVersionWire.LabelMobile, MobileVersionWire.LabelHigh], measured.Measurements.Select(row => row.Quality));
        Assert.All(measured.Measurements, row => Assert.True(row.TimesRealTime > 0));
        Assert.False(measured.NeedsMeasuring);
        Assert.Equal(2, _ffmpeg.Runs);
    }

    [Fact]
    public async Task MeasureWhenTheVideoToolIsNotReady_IsStillAccepted_ButNothingIsMeasured()
    {
        _ffmpeg.Available = false;
        await using var app = await StartAsync();

        using var measure = await app.Client.PostAsync("/settings/mobile-versions/measure", null);
        var answer = (await measure.Content.ReadFromJsonAsync<MobileVersionStatusDto>())!;

        Assert.Equal(HttpStatusCode.Accepted, measure.StatusCode);
        Assert.Equal(("not_measured", false), (answer.State, answer.Measuring));
        Assert.Equal(0, _ffmpeg.Runs);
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
            _runner,
            _runner,
            _configuration,
            new NoFolders(),
            TimeProvider.System,
            new NobodyBusy(),
            new NoKnownDevices(),
            new HighVersionRuleMatcher(_database, new NoProfiles(), TimeProvider.System),
            new NoJobs(),
            new MobileVersionCleanupReader(new MediaVersionRepository(_database), _configuration)));
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapMobileVersionEndpoints();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        return new TestApplication(app, new Uri(addresses!.Addresses.Single()));
    }

    /// <summary>A video tool whose test conversions all succeed after a short wait.</summary>
    private sealed class FakeFfmpeg : IFFmpegService
    {
        private int _runs;

        public bool Available { get; set; } = true;

        public int Runs => Volatile.Read(ref _runs);

        public string? FfmpegPath => null;

        public string? FfprobePath => null;

        public bool IsAvailable => Available;

        public HardwareCapabilities HardwareCapabilities { get; } = new();

        public Task<MediaProbeResult?> ProbeAsync(string filePath, CancellationToken ct = default) => Task.FromResult<MediaProbeResult?>(null);

        public async Task<(int ExitCode, string Output, string Error)> RunAsync(string arguments, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _runs);
            await Task.Delay(20, ct);
            return (0, string.Empty, string.Empty);
        }
    }

    private sealed class NobodyBusy : IMobileVersionActivity
    {
        public bool IsSomeonePlaying => false;

        public bool IsIngesting => false;

        public int RunningCount => 0;

        public bool RunNowActive => false;

        public void SetRunNow(bool active)
        {
        }
    }

    private sealed class NoKnownDevices : IKnownDevicePlayback
    {
        public Task<IReadOnlyList<MediaEngine.Contracts.Authentication.ClientCapabilitiesDto>> ListAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MediaEngine.Contracts.Authentication.ClientCapabilitiesDto>>([]);
    }

    private sealed class NoJobs : IMobileVersionJobControl
    {
        public bool CancelRunning(Guid assetId, string label) => false;
    }

    private sealed class NoProfiles : MediaEngine.Domain.Contracts.IProfileRepository
    {
        public Task<IReadOnlyList<MediaEngine.Domain.Aggregates.Profile>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaEngine.Domain.Aggregates.Profile>>([]);

        public Task<MediaEngine.Domain.Aggregates.Profile?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<MediaEngine.Domain.Aggregates.Profile?>(null);

        public Task<bool> UpdateAsync(MediaEngine.Domain.Aggregates.Profile profile, CancellationToken ct = default) => Task.FromResult(false);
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
