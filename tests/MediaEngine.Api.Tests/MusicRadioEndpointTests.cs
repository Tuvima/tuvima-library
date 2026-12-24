using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dapper;
using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Models;
using MediaEngine.Api.Security;
using MediaEngine.Application.Music;
using MediaEngine.Application.Security;
using MediaEngine.Contracts.Music;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.TestSupport;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// The similar songs, radio and internet radio routes of spec music-similar-songs-and-radio through the real routes and a real data store.
/// Only who is calling is faked: the profile comes from the caller's claim, an administrator from a header.
/// </summary>
public sealed class MusicRadioEndpointTests : IDisposable
{
    private const string ProfileHeader = "X-Test-Profile";
    private const string AdministratorHeader = "X-Test-Administrator";

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_music_radio_endpoints_{Guid.NewGuid():N}.db");
    private readonly DatabaseConnection _database;
    private readonly Guid _library = Guid.NewGuid();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _vaultLibrary = Guid.NewGuid();
    private readonly Guid _profile = MediaEngine.Domain.Aggregates.Profile.SeedProfileId;

    public MusicRadioEndpointTests()
    {
        DapperConfiguration.Configure();
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        ReadyWorks.TreatEveryWorkAsReady(_database);
        using var connection = _database.CreateConnection();
        connection.Execute(
            "INSERT INTO vault_libraries(library_id, lookup_source, adults_confirmed_at, created_at, updated_at) VALUES(@vault,'none',@now,@now,@now);",
            new { vault = _vaultLibrary.ToString("D"), now = DateTimeOffset.UtcNow.ToString("O") });
    }

    [Fact]
    public async Task EveryRoute_RefusesACallerWhoIsNotSignedIn()
    {
        await using var app = await StartAsync();
        var song = SeedSong("One", "Artist");

        using var cue = await app.Anonymous.GetAsync($"/api/v1/music/songs/{song:D}/cue");
        Assert.Equal(HttpStatusCode.Unauthorized, cue.StatusCode);
        using var similar = await app.Anonymous.GetAsync($"/api/v1/music/songs/{song:D}/similar");
        using var radio = await app.Anonymous.PostAsJsonAsync("/api/v1/music/radio", new StartRadioRequest { Kind = "song", Id = song });
        using var internet = await app.Anonymous.GetAsync("/api/v1/internet-radio");

        Assert.Equal(HttpStatusCode.Unauthorized, similar.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, radio.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, internet.StatusCode);
    }

    [Fact]
    public async Task SimilarSongs_ForAVisibleSong_ListsTheOtherSongsAndSaysTheyAreMatchedOnTagsOnly()
    {
        var one = SeedSong("One", "Same Artist");
        SeedSong("Two", "Same Artist");
        SeedSong("Three", "Other Artist");
        await using var app = await StartAsync();

        var answer = await app.Signed.GetFromJsonAsync<SimilarSongsResponse>($"/api/v1/music/songs/{one:D}/similar?count=5", MediaEngineJson.Web);

        Assert.NotNull(answer);
        Assert.True(answer.TagsOnly);
        Assert.DoesNotContain(answer.Items, item => item.WorkId == one);
    }

    [Fact]
    public async Task SimilarSongs_ForASongThatIsNotThere_IsNotFound()
    {
        await using var app = await StartAsync();

        using var response = await app.Signed.GetAsync($"/api/v1/music/songs/{Guid.NewGuid():D}/similar");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task SimilarSongs_ForASongInAHiddenVault_LooksLikeASongThatIsNotThere()
    {
        var hidden = SeedSong("Hidden", "Artist", library: _vaultLibrary);
        await using var app = await StartAsync();

        using var response = await app.Signed.GetAsync($"/api/v1/music/songs/{hidden:D}/similar");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        foreach (var sound in new[] { "false", "true" })
        {
            using var trial = await app.Signed.GetAsync($"/api/v1/music/songs/{hidden:D}/similar?comparisonSound={sound}");
            Assert.Equal(HttpStatusCode.NotFound, trial.StatusCode);
        }
    }

    [Fact]
    public async Task StartingARadio_FromASong_OpensWithTheSeed_AndTheNextSongsComeFromTheSameRadio()
    {
        var seed = SeedSong("Seed", "Artist");
        for (var number = 1; number <= 14; number++)
        {
            SeedSong($"Other {number}", number % 2 == 0 ? "Artist" : "Someone Else");
        }

        await using var app = await StartAsync();

        using var started = await app.Signed.PostAsJsonAsync("/api/v1/music/radio", new StartRadioRequest { Kind = "song", Id = seed });
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var first = (await started.Content.ReadFromJsonAsync<RadioBatchResponse>(MediaEngineJson.Web))!;
        using var next = await app.Signed.PostAsync($"/api/v1/music/radio/{first.SessionId:D}/next", null);
        var second = (await next.Content.ReadFromJsonAsync<RadioBatchResponse>(MediaEngineJson.Web))!;

        Assert.Equal(seed, first.Items[0].WorkId);
        Assert.Equal("Mixed", first.Variety);
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Empty(first.Items.Select(item => item.WorkId).Intersect(second.Items.Select(item => item.WorkId)));
    }

    [Fact]
    public async Task ARadio_BelongsToThePersonWhoStartedIt()
    {
        var seed = SeedSong("Seed", "Artist");
        SeedSong("Other", "Artist");
        await using var app = await StartAsync();
        var first = (await (await app.Signed.PostAsJsonAsync("/api/v1/music/radio", new StartRadioRequest { Kind = "song", Id = seed }))
            .Content.ReadFromJsonAsync<RadioBatchResponse>(MediaEngineJson.Web))!;

        using var someoneElse = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/music/radio/{first.SessionId:D}/next");
        someoneElse.Headers.Add(ProfileHeader, Guid.NewGuid().ToString("D"));
        using var theirs = await app.Signed.SendAsync(someoneElse);
        using var mine = await app.Signed.DeleteAsync($"/api/v1/music/radio/{first.SessionId:D}");
        using var again = await app.Signed.PostAsync($"/api/v1/music/radio/{first.SessionId:D}/next", null);

        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, mine.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task StartingARadio_FromAnUnknownKindOrAnEmptyPlace_IsRefusedOrNotFound()
    {
        await using var app = await StartAsync();

        using var kind = await app.Signed.PostAsJsonAsync("/api/v1/music/radio", new StartRadioRequest { Kind = "weather" });
        using var empty = await app.Signed.PostAsJsonAsync("/api/v1/music/radio", new StartRadioRequest { Kind = "song", Id = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.BadRequest, kind.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, empty.StatusCode);
    }

    [Fact]
    public async Task TheRadioChoice_StartsAsMixed_SavesPerProfile_AndRefusesAnUnknownChoice()
    {
        await using var app = await StartAsync();

        var before = await app.Signed.GetFromJsonAsync<RadioSettingsDto>("/api/v1/music/radio/settings", MediaEngineJson.Web);
        using var saved = await app.Signed.PutAsJsonAsync("/api/v1/music/radio/settings", new SaveRadioSettingsRequest { Variety = "Adventurous" });
        var after = await app.Signed.GetFromJsonAsync<RadioSettingsDto>("/api/v1/music/radio/settings", MediaEngineJson.Web);
        using var bad = await app.Signed.PutAsJsonAsync("/api/v1/music/radio/settings", new SaveRadioSettingsRequest { Variety = "Chaos" });

        Assert.Equal("Mixed", before!.Variety);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("Adventurous", after!.Variety);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task InternetRadio_IsOffUntilAnAdministratorTurnsItOn_AndOnlyThenKeepsFavourites()
    {
        await using var app = await StartAsync();
        var station = new InternetRadioStationDto { StationId = "s-1", Name = "Jazz FM", StreamUrl = "https://stream.example/jazz" };

        var off = await app.Signed.GetFromJsonAsync<InternetRadioStatusDto>("/api/v1/internet-radio", MediaEngineJson.Web);
        using var search = await app.Signed.GetAsync("/api/v1/internet-radio/stations?name=jazz");
        using var favouriteWhileOff = await app.Signed.PutAsJsonAsync("/api/v1/internet-radio/favourites", station);
        using var plainEnable = await app.Signed.PutAsJsonAsync("/api/v1/internet-radio", new SetInternetRadioEnabledRequest { Enabled = true });

        Assert.False(off!.Enabled);
        Assert.Equal(HttpStatusCode.Forbidden, search.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, favouriteWhileOff.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, plainEnable.StatusCode);

        using var enable = new HttpRequestMessage(HttpMethod.Put, "/api/v1/internet-radio")
        {
            Content = JsonContent.Create(new SetInternetRadioEnabledRequest { Enabled = true }),
        };
        enable.Headers.Add(AdministratorHeader, "true");
        using var enabled = await app.Signed.SendAsync(enable);
        var on = await app.Signed.GetFromJsonAsync<InternetRadioStatusDto>("/api/v1/internet-radio", MediaEngineJson.Web);
        using var favourite = await app.Signed.PutAsJsonAsync("/api/v1/internet-radio/favourites", station);
        var listed = await app.Signed.GetFromJsonAsync<InternetRadioStationsResponse>("/api/v1/internet-radio/favourites", MediaEngineJson.Web);
        using var removed = await app.Signed.DeleteAsync("/api/v1/internet-radio/favourites/s-1");

        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        Assert.True(on!.Enabled);
        Assert.Equal(HttpStatusCode.NoContent, favourite.StatusCode);
        Assert.Equal("Jazz FM", Assert.Single(listed!.Stations).Name);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
    }

    [Fact]
    public async Task AFavouriteStation_NeedsAnHttpOrHttpsStreamAddress()
    {
        await using var app = await StartAsync();
        using var enable = new HttpRequestMessage(HttpMethod.Put, "/api/v1/internet-radio")
        {
            Content = JsonContent.Create(new SetInternetRadioEnabledRequest { Enabled = true }),
        };
        enable.Headers.Add(AdministratorHeader, "true");
        (await app.Signed.SendAsync(enable)).Dispose();

        using var response = await app.Signed.PutAsJsonAsync(
            "/api/v1/internet-radio/favourites",
            new InternetRadioStationDto { StationId = "s-2", Name = "Bad", StreamUrl = "file:///etc/passwd" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CueBoundariesKeepFramePrecisionAndRespectLibraryVisibility()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "album.flac");
            await File.WriteAllBytesAsync(file, [0]);
            await File.WriteAllTextAsync(Path.ChangeExtension(file, ".cue"), """
                FILE "album.flac" WAVE
                  TRACK 01 AUDIO
                    INDEX 01 00:00:00
                  TRACK 02 AUDIO
                    INDEX 01 00:05:01
                """);
            var song = SeedSong("Album", "Artist", file: file);
            var hidden = SeedSong("Hidden", "Artist", _vaultLibrary, file);
            await using var app = await StartAsync();
            var answer = await app.Signed.GetFromJsonAsync<CueTracksResponse>($"/api/v1/music/songs/{song:D}/cue", MediaEngineJson.Web);
            Assert.NotNull(answer);
            Assert.Equal(5 + 1d / 75, answer.Tracks[1].StartSeconds, 10);
            Assert.Equal(answer.Tracks[0].DurationSeconds, answer.Tracks[1].StartSeconds);
            using var denied = await app.Signed.GetAsync($"/api/v1/music/songs/{hidden:D}/cue");
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private Guid SeedSong(string title, string artist, Guid? library = null, string? file = null)
    {
        var album = Guid.NewGuid();
        var track = Guid.NewGuid();
        var editionId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        using var connection = _database.CreateConnection();
        connection.Execute("""
            INSERT INTO works (id, media_type, work_kind, curator_state) VALUES (@album, 'Music', 'parent', 'accepted');
            INSERT INTO works (id, media_type, work_kind, parent_work_id, curator_state) VALUES (@track, 'Music', 'child', @album, 'accepted');
            INSERT INTO editions (id, work_id) VALUES (@editionId, @track);
            INSERT INTO media_assets (id, edition_id, content_hash, file_path_root, presented_at, library_id)
            VALUES (@assetId, @editionId, @hash, @path, CURRENT_TIMESTAMP, @library);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'title', @title, CURRENT_TIMESTAMP);
            INSERT INTO canonical_values (entity_id, key, value, last_scored_at) VALUES (@assetId, 'artist', @artist, CURRENT_TIMESTAMP);
            """, new
        {
            album,
            track,
            editionId,
            assetId,
            hash = Guid.NewGuid().ToString("N"),
            path = file ?? $"C:/library/{assetId:N}.flac",
            library = (library ?? _library).ToString("D"),
            title,
            artist,
        });
        return track;
    }

    private async Task<TestApplication> StartAsync()
    {
        var authority = new RequestAuthority(
            PrincipalKind.ServiceApplication,
            true,
            AccountId: _account,
            ActiveProfileId: _profile,
            ApplicationId: Guid.NewGuid(),
            DeviceId: Guid.NewGuid(),
            AccountEnabled: true,
            ActiveProfileInUserHousehold: true,
            ApplicationEnabled: true,
            AccountAuthorizationVersion: 1,
            ProfileAuthorizationVersion: 1,
            ApplicationAuthorizationVersion: 1);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder("test").RequireAuthenticatedUser().Build();
            options.AddPolicy(AuthPolicies.Authenticated, policy => policy.AddAuthenticationSchemes("test").RequireAuthenticatedUser());
            options.AddPolicy(AuthPolicies.Administrator, policy =>
                policy.AddAuthenticationSchemes("test").RequireAuthenticatedUser().RequireClaim("test-administrator", "true"));
        });
        builder.Services.AddLogging();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHttpClient();
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<IDatabaseConnection>(_database);
        builder.Services.AddTuvimaStorage();
        builder.Services.AddTuvimaDisplay();
        builder.Services.AddSingleton<MediaEngine.Storage.Playback.MusicPlayStatsRepository>();
        builder.Services.AddSingleton<ISongSoundAnalyser>(new TagsOnly());
        builder.Services.AddTuvimaMusicRadio();
        // The built-in values stand in for config/music-radio.json.
        builder.Services.AddSingleton(new MusicRadioConfigurationProvider((Func<string?>)(() => null)));
        builder.Services.AddSingleton<IVaultLibraryRepository>(new FixedVaultLibraries(_vaultLibrary.ToString("D")));
        builder.Services.AddSingleton<IHouseholdLibraryAccessRepository, TestLibraryVisibility.NoHouseholdLibraries>();
        builder.Services.AddSingleton<LibraryVisibilityRule>();
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new FixedAuthorityResolver(authority));
        builder.Services.AddSingleton<IAccountAccessDecisionService>(new LibraryAccess(_library));
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, AllowAuthorizationEvaluator>();
        builder.Services.AddScoped<CatalogueResourceAuthorizationService>();
        builder.Services.AddSingleton<IArtworkPaletteService, MediaEngine.Providers.Services.ArtworkPaletteService>();
        // The shipped modules also start background workers (including the song analysis job); only the web server is needed here.
        foreach (var worker in builder.Services
                     .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                         && descriptor.ImplementationType?.Name != "GenericWebHostService")
                     .ToList())
        {
            builder.Services.Remove(worker);
        }

        var app = builder.Build();
        // Report an unexpected error in the answer so a failing test says why.
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (Exception ex)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync(ex.ToString());
            }
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapMusicRadioEndpoints();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        return new TestApplication(app, new Uri(addresses!.Addresses.Single()), _profile);
    }

    public void Dispose()
    {
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { _database.Dispose(); } catch (ObjectDisposedException) { /* Already closed by the pool sweep. */ }
        try { File.Delete(_databasePath); } catch (IOException) { /* The OS temp sweep removes a handle SQLite releases late. */ }
    }

    private sealed class TagsOnly : ISongSoundAnalyser
    {
        public bool IsAvailable => false;
        public string Name => "tags-only";
        public Task<float[]?> AnalyseAsync(Guid assetId, CancellationToken ct) =>
            throw new InvalidOperationException("Tag-only requests must not decode audio.");
    }

    private sealed class FixedAuthorityResolver(RequestAuthority authority) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default) =>
            ValueTask.FromResult(authority);
    }

    private sealed class LibraryAccess(Guid libraryId) : IAccountAccessDecisionService
    {
        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(
            RequestAuthority authority, AccountFeatureId feature, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(
            RequestAuthority authority, Guid requestedLibraryId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(requestedLibraryId == libraryId
                ? AuthorizationDecision.Allow()
                : AuthorizationDecision.Deny(AuthorizationDenialReason.LibraryNotVisible));

        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(
            RequestAuthority authority, bool requireSurfaceUnlock, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    private sealed class AllowAuthorizationEvaluator : MediaEngine.Domain.Contracts.IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(
            RequestAuthority authority,
            AuthorizationRequirement requirement,
            ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    /// <summary>Signs in as the profile named by the profile header (the test's own profile when none), an administrator when the administrator header says so. A request marked anonymous is not signed in.</summary>
    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey(TestApplication.SignedInHeader))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, "music-radio-test"),
                new(TuvimaClaimTypes.ActiveProfileId, Request.Headers[ProfileHeader].FirstOrDefault() ?? Request.Headers[TestApplication.SignedInHeader].ToString()),
            };
            if (Request.Headers[AdministratorHeader] == "true")
            {
                claims.Add(new Claim("test-administrator", "true"));
            }

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class TestApplication : IAsyncDisposable
    {
        public const string SignedInHeader = "X-Test-Signed-In";

        private readonly WebApplication _app;

        public TestApplication(WebApplication app, Uri address, Guid profile)
        {
            _app = app;
            Signed = new HttpClient { BaseAddress = address };
            Signed.DefaultRequestHeaders.Add(SignedInHeader, profile.ToString("D"));
            Anonymous = new HttpClient { BaseAddress = address };
        }

        public HttpClient Signed { get; }

        public HttpClient Anonymous { get; }

        public async ValueTask DisposeAsync()
        {
            Signed.Dispose();
            Anonymous.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
