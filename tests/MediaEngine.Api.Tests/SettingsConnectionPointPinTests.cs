using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Application.FileWrites;
using MediaEngine.Application.ProviderStatus;
using MediaEngine.Application.Security;
using MediaEngine.Application.Services;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Identity.Contracts;
using MediaEngine.Ingestion;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Models;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what the settings connection point (<c>/settings</c>: sign-in policy, libraries, write-back, path test, providers, organisation
/// template, hydration, pipelines, media types, provider icons and server name) answers (health pass WP19 file 5, D8): the same requests
/// give the same status codes, messages, order of checks and saved files before and after the logic moved into services. Real route
/// table and real configuration folder; the route policy is the Engine action snapshot's job, so every policy here lets the caller in,
/// and only the outside world (providers, the sign-in services, the file organiser) is faked.
/// </summary>
public sealed class SettingsConnectionPointPinTests : IDisposable
{
    private const string Settings = "/settings";

    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"tuvima_settings_pins_{Guid.NewGuid():N}.db");
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"tuvima_settings_pins_config_{Guid.NewGuid():N}");
    private readonly DatabaseConnection _database;
    private readonly ConfigurationDirectoryLoader _configuration;
    private readonly SpyUsableAdministrators _administrators = new();
    private readonly IFirstPartyIdentityService _identityService;
    private readonly SpyIdentity _identity;
    private readonly SpyOrganizer _organizer = new();
    private readonly SpyProvider _provider = new();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _me = Guid.NewGuid();
    private readonly Counter _resolutions = new();

    public SettingsConnectionPointPinTests()
    {
        DapperConfiguration.Configure();
        Directory.CreateDirectory(_configDirectory);
        _database = new DatabaseConnection(_databasePath);
        _database.InitializeSchema();
        _database.RunStartupChecks();
        _configuration = new ConfigurationDirectoryLoader(_configDirectory);
        (_identityService, _identity) = SpyIdentity.Create();
    }

    // ── Sign-in policy ───────────────────────────────────────────────────────

    [Fact]
    public async Task GettingTheSignInPolicy_AnswersTheSavedPolicyWithNoSecretsAndNoRestartNeeded()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/security/auth");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(_configuration.LoadCore().Auth.Mode, body!["mode"]!.GetValue<string>());
        Assert.False(body["restart_required"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("Maybe", 24, 24, 5, true, "Authentication mode is invalid.")]
    [InlineData("Local", 0, 24, 5, true, "Invitation lifetime must be between 1 and 720 hours.")]
    [InlineData("Local", 721, 24, 5, true, "Invitation lifetime must be between 1 and 720 hours.")]
    [InlineData("Local", 24, 0, 5, true, "Session lifetime must be between 1 and 8760 hours.")]
    [InlineData("Local", 24, 8761, 5, true, "Session lifetime must be between 1 and 8760 hours.")]
    [InlineData("Local", 24, 24, 0, true, "Maximum active sessions must be between 1 and 100.")]
    [InlineData("Local", 24, 24, 101, true, "Maximum active sessions must be between 1 and 100.")]
    [InlineData("Local", 24, 24, 5, false, "At least one account sign-in method must remain enabled.")]
    public async Task SavingTheSignInPolicy_WithAnOutOfRangeValue_IsABadRequest_AndSavesNothing(
        string mode, int invitation, int session, int sessions, bool password, string expected)
    {
        var before = _configuration.LoadCore().Auth.Mode;
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth", Policy(mode, invitation, session, sessions, password));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected, Detail(body));
        Assert.Equal(before, _configuration.LoadCore().Auth.Mode);
        Assert.Equal(0, _administrators.PolicyChecks);
    }

    [Fact]
    public async Task SavingTheSignInPolicy_ChecksTheModeBeforeTheLifetimes()
    {
        await using var app = await StartAsync();

        var (_, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth", Policy("Maybe", 0, 0, 0, false));

        Assert.Equal("Authentication mode is invalid.", Detail(body));
    }

    [Fact]
    public async Task SavingTheSignInPolicy_WithMoreThanThirtyTwoNetworksOrABadRange_IsABadRequest()
    {
        await using var app = await StartAsync();

        var (badRange, badBody) = await SendAsync(app, "PUT", $"{Settings}/security/auth",
            Policy("Local", 24, 24, 5, true, networks: ["not-a-range"]));
        var (tooMany, _) = await SendAsync(app, "PUT", $"{Settings}/security/auth",
            Policy("Local", 24, 24, 5, true, networks: Enumerable.Range(0, 33).Select(i => $"10.{i}.0.0/16").ToArray()));

        Assert.Equal(HttpStatusCode.BadRequest, badRange);
        Assert.Equal("Trusted local networks must contain at most 32 valid CIDR ranges.", Detail(badBody));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany);
    }

    [Fact]
    public async Task SavingTheSignInPolicy_WhenNoAdministratorWouldBeAbleToSignIn_IsAConflict_AndSavesNothing()
    {
        _administrators.Usable = false;
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth", Policy("Optional", 12, 48, 7, true));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("The policy must leave at least one enabled administrator with a usable sign-in method.", Detail(body));
        Assert.Equal(1, _administrators.PolicyChecks);
        Assert.NotEqual(12, _configuration.LoadCore().Auth.InvitationLifetimeHours);
    }

    [Fact]
    public async Task SavingTheSignInPolicy_SavesItTrimmedAndWithoutDuplicates_AndAnswersThatARestartIsNeeded()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth",
            Policy("Optional", 12, 48, 7, true, networks: ["10.0.0.0/8", "10.0.0.0/8", "192.168.0.0/16"]));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body!["restart_required"]!.GetValue<bool>());
        Assert.Equal("Optional", body["mode"]!.GetValue<string>());
        var saved = _configuration.LoadCore().Auth;
        Assert.Equal("Optional", saved.Mode);
        Assert.Equal(12, saved.InvitationLifetimeHours);
        Assert.Equal(48, saved.SessionLifetimeHours);
        Assert.Equal(7, saved.MaximumActiveSessions);
        Assert.Equal(["10.0.0.0/8", "192.168.0.0/16"], saved.TrustedLocalNetworks);
    }

    [Fact]
    public async Task SavingAnExternalProvider_ForAPersonWhoSignedInLongAgo_IsRefusedBeforeAnythingIsChecked()
    {
        _identity.Recent = false;
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/bad id!", Provider());

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("confirm_its_you", body!["code"]!.GetValue<string>());
        Assert.Empty(_configuration.LoadCore().Auth.ExternalProviders);
    }

    [Theory]
    [InlineData("bad id!", "oidc", "Provider id must contain only letters, numbers, hyphens, and underscores.")]
    [InlineData("acme", "saml", "Provider kind must be oidc or oauth.")]
    public async Task SavingAnExternalProvider_WithAnInvalidIdOrKind_IsABadRequest(string id, string kind, string expected)
    {
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/{Uri.EscapeDataString(id)}", Provider(kind: kind));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected, Detail(body));
    }

    [Theory]
    [InlineData("", "client", null, false, "Provider display name and client id are required.")]
    [InlineData("Acme", "client", "  ", false, "Client secret is invalid.")]
    [InlineData("Acme", "client", "secret", true, "Choose either a replacement client secret or clear the existing secret.")]
    public async Task SavingAnExternalProvider_WithAnInvalidNameOrSecret_IsABadRequest(
        string displayName, string clientId, string? secret, bool clear, string expected)
    {
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme",
            Provider(displayName: displayName, clientId: clientId, secret: secret, clear: clear));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected, Detail(body));
    }

    [Fact]
    public async Task SavingAnExternalProvider_WithAnOpenIdAuthorityThatIsNotHttps_IsABadRequest()
    {
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme", Provider(authority: "http://login.example"));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("OIDC authority must be an absolute HTTPS URL.", Detail(body));
    }

    [Fact]
    public async Task SavingAnExternalProvider_WithoutTheOpenIdScope_IsABadRequest()
    {
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme", Provider(scopes: ["profile"]));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("OIDC providers must request the openid scope.", Detail(body));
    }

    [Fact]
    public async Task SavingAnExternalProvider_WhenItWouldRemoveTheLastUsableSignIn_IsAConflict_AndSavesNothing()
    {
        _administrators.Usable = false;
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme", Provider());

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("The provider change would remove the last usable administrator sign-in method.", Detail(body));
        Assert.Empty(_configuration.LoadCore().Auth.ExternalProviders);
    }

    [Fact]
    public async Task SavingAnExternalProvider_SavesItAndAnswersThePolicyWithARestartNeeded()
    {
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme", Provider(secret: "s3cret"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body!["restart_required"]!.GetValue<bool>());
        var provider = Assert.Single(body["external_providers"]!.AsArray());
        Assert.Equal("acme", provider!["id"]!.GetValue<string>());
        Assert.Equal("/signin-tuvima-acme", provider["callback_path"]!.GetValue<string>());
        Assert.Equal("acme", Assert.Single(_configuration.LoadCore().Auth.ExternalProviders).Id);
    }

    [Fact]
    public async Task RemovingAnExternalProvider_ThatIsNotThere_IsNotFound()
    {
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/security/auth/providers/acme");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("Authentication provider not found.", Detail(body));
    }

    [Fact]
    public async Task RemovingAnExternalProvider_ForAPersonWhoSignedInLongAgo_IsRefusedFirst()
    {
        _identity.Recent = false;
        await using var app = await StartAsync(asPerson: true);

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/security/auth/providers/acme");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("confirm_its_you", body!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task RemovingAnExternalProvider_SavesTheShorterListAndAnswersNoContent()
    {
        await using var app = await StartAsync(asPerson: true);
        await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme", Provider());

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/security/auth/providers/acme");

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Null(body);
        Assert.Empty(_configuration.LoadCore().Auth.ExternalProviders);
    }

    [Fact]
    public async Task RemovingAnExternalProvider_WhenItWouldRemoveTheLastUsableSignIn_IsAConflict_AndKeepsIt()
    {
        await using var app = await StartAsync(asPerson: true);
        await SendAsync(app, "PUT", $"{Settings}/security/auth/providers/acme", Provider());
        _administrators.Usable = false;

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/security/auth/providers/acme");

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("The provider change would remove the last usable administrator sign-in method.", Detail(body));
        Assert.Single(_configuration.LoadCore().Auth.ExternalProviders);
    }

    // ── Libraries ────────────────────────────────────────────────────────────

    [Fact]
    public async Task GettingTheLibraries_AnswersTheSavedConfiguration_WithNoVaultLibraries()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/libraries");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(body!["libraries"]!.AsArray());
        Assert.NotNull(body["view_storage"]);
    }

    [Fact]
    public async Task GettingTheLibraryKinds_AnswersTheKindsInOrder()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/library-kinds");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEmpty(body!.AsArray());
    }

    [Fact]
    public async Task SavingTheLibraries_WithTheConfigurationAsItIs_IsOk_AndAnswersTheSameLibraries()
    {
        // A fresh install names the shared data folder as its storage root, and a save is refused when that folder is missing (it is
        // missing on a clean CI machine, and other tests may remove it). Give this test a root of its own that exists.
        var storageRoot = Path.Combine(_configDirectory, "storage-root");
        Directory.CreateDirectory(storageRoot);
        var seeded = _configuration.LoadLibraries();
        seeded.StorageLocations[0].Path = storageRoot;
        _configuration.SaveLibraries(seeded);
        await using var app = await StartAsync();
        var (_, current) = await SendAsync(app, "GET", $"{Settings}/libraries");

        var (status, saved) = await SendAsync(app, "PUT", $"{Settings}/libraries", current);

        // The answer is named in the failure so an intermittent 400 says which check refused (issue: pin test failed on CI shard "Api 3 of 3").
        Assert.True(status == HttpStatusCode.OK, $"Expected OK but got {status}: {saved?.ToJsonString()}");
        Assert.Equal(current!["schema_version"]!.GetValue<string>(), saved!["schema_version"]!.GetValue<string>());
        Assert.Equal(current["libraries"]!.AsArray().Count, saved["libraries"]!.AsArray().Count);
    }

    [Fact]
    public async Task SavingTheLibraries_WithAnOldSchemaVersion_IsABadRequest_AndSavesNothing()
    {
        await using var app = await StartAsync();
        var (_, current) = await SendAsync(app, "GET", $"{Settings}/libraries");
        current!["schema_version"] = "1";

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/libraries", current);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal($"libraries.json must use schema_version {LibrariesConfiguration.CurrentSchemaVersion}.", Detail(body));
    }

    [Fact]
    public async Task SavingTheLibraries_WithAViewFolderOutsideItsStorage_IsABadRequest()
    {
        await using var app = await StartAsync();
        var (_, current) = await SendAsync(app, "GET", $"{Settings}/libraries");
        current!["view_storage"]!["relative_root"] = "../escape";

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/libraries", current);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("View storage relative_root must remain within its storage location.", Detail(body));
    }

    // ── Write-back ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TheArtworkWritebackSetting_IsReadAndSaved_WithoutTouchingTheMainSwitch()
    {
        await using var app = await StartAsync();

        var (_, before) = await SendAsync(app, "GET", $"{Settings}/writeback/artwork");
        var (status, saved) = await SendAsync(app, "PUT", $"{Settings}/writeback/artwork", new { artworkEnabled = true });
        var (_, after) = await SendAsync(app, "GET", $"{Settings}/writeback/artwork");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(before!["artworkEnabled"]!.GetValue<bool>());
        Assert.True(saved!["artworkEnabled"]!.GetValue<bool>());
        Assert.True(after!["artworkEnabled"]!.GetValue<bool>());
        Assert.Equal(before["metadataWritebackEnabled"]!.GetValue<bool>(), saved["metadataWritebackEnabled"]!.GetValue<bool>());
        Assert.True(_configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")!.ArtworkEnabled);
    }

    [Fact]
    public async Task TheWriteSchedule_IsReadAsTheIntervalWithCounts()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/writeback/schedule");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(body!["interval_minutes"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)]
    public async Task SavingTheWriteSchedule_WithAnIntervalOutOfRange_IsABadRequest_AndSavesNothing(int minutes)
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/writeback/schedule", new { interval_minutes = minutes });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(
            $"The time between runs must be between {WriteBackConfiguration.MinRunIntervalMinutes} and {WriteBackConfiguration.MaxRunIntervalMinutes} minutes.",
            Detail(body));
        Assert.Null(_configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback"));

        // Only the route's own entry check asked who the caller is: the interval is checked before the hidden libraries are worked out.
        Assert.Equal(1, _resolutions.Count);
    }

    [Fact]
    public async Task SavingTheWriteSchedule_SavesTheIntervalAndAnswersTheSchedule()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/writeback/schedule", new { interval_minutes = 45 });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(45, _configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")!.RunIntervalMinutes);
        Assert.NotNull(body!["interval_minutes"]);
        Assert.Equal(2, _resolutions.Count);
    }

    [Fact]
    public async Task WriteNow_WithWriteBackOffAndNothingWaitingToBeFiled_IsAConflict()
    {
        _configuration.SaveConfig(string.Empty, "writeback", new WriteBackConfiguration { Enabled = false });
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/writeback/run");

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("Write-back is turned off, so nothing can be written now. Turn it on first.", Detail(body));

        // The hidden libraries are worked out before the run is asked for, so the refusal comes after that second look at the caller.
        Assert.Equal(2, _resolutions.Count);
    }

    [Fact]
    public async Task WriteNow_WithWriteBackOn_IsAcceptedWithTheScheduleLocation_AndASecondAskIsAConflict()
    {
        _configuration.SaveConfig(string.Empty, "writeback", new WriteBackConfiguration { Enabled = true });
        await using var app = await StartAsync();

        var (first, firstBody, location) = await SendWithLocationAsync(app, "POST", $"{Settings}/writeback/run");
        var (second, secondBody) = await SendAsync(app, "POST", $"{Settings}/writeback/run");

        Assert.Equal(HttpStatusCode.Accepted, first);
        Assert.Equal("/settings/writeback/schedule", location);
        Assert.NotNull(firstBody!["interval_minutes"]);
        Assert.Equal(HttpStatusCode.Conflict, second);
        Assert.Equal("A write run is already going.", Detail(secondBody));
    }

    [Fact]
    public async Task TheFailedFileWrites_AreAnEmptyListWhenNothingFailed()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/writeback/failed");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body!.AsArray());
    }

    // ── Path test ────────────────────────────────────────────────────────────

    [Fact]
    public async Task TestingAPath_WithATraversal_IsABadRequest()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/test-path", new { path = "/library/../etc" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.False(string.IsNullOrWhiteSpace(Detail(body)));
    }

    [Fact]
    public async Task TestingAPath_ThatDoesNotExist_AnswersNoReadAndNoWrite()
    {
        await using var app = await StartAsync();
        var path = Path.Combine(_configDirectory, "missing-folder");

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/test-path", new { path });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(path, body!["path"]!.GetValue<string>());
        Assert.False(body["exists"]!.GetValue<bool>());
        Assert.False(body["has_read"]!.GetValue<bool>());
        Assert.False(body["has_write"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TestingAPath_ThatExistsButIsNoLibrarySource_CanBeReadButIsNeverWrittenTo()
    {
        await using var app = await StartAsync();

        var (_, body) = await SendAsync(app, "POST", $"{Settings}/test-path", new { path = _configDirectory });

        Assert.True(body!["exists"]!.GetValue<bool>());
        Assert.True(body["has_read"]!.GetValue<bool>());
        Assert.False(body["has_write"]!.GetValue<bool>());
        Assert.Empty(Directory.EnumerateFiles(_configDirectory, ".tuvima_probe_*"));
    }

    [Fact]
    public async Task TestingAPath_InsideAFolderThatAllowsChanges_ProvesTheWriteAndLeavesNothingBehind()
    {
        _folders.Writable = true;
        await using var app = await StartAsync();

        var (_, body) = await SendAsync(app, "POST", $"{Settings}/test-path", new { path = _configDirectory });

        Assert.True(body!["has_read"]!.GetValue<bool>());
        Assert.True(body["has_write"]!.GetValue<bool>());
        Assert.Empty(Directory.EnumerateFiles(_configDirectory, ".tuvima_probe_*"));
    }

    // ── Providers ────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheProviderHealth_IsAnEmptyListWhenNothingIsTracked()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/providers/health");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body!.AsArray());
    }

    [Fact]
    public async Task TheProviderStatus_ListsEachConfiguredProviderWithItsDisplayNameAndMediaTypes()
    {
        SeedProvider("tmdb", domain: ProviderDomain.Video);
        SeedProvider("custom_thing", displayName: "My Thing", domain: ProviderDomain.Ebook);
        SeedProvider("wikidata", domain: ProviderDomain.Universal);
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/providers");

        Assert.Equal(HttpStatusCode.OK, status);
        var byName = body!.AsArray().ToDictionary(item => item!["name"]!.GetValue<string>(), item => item!);
        Assert.Equal("TMDB", byName["tmdb"]["display_name"]!.GetValue<string>());
        Assert.Equal("My Thing", byName["custom_thing"]["display_name"]!.GetValue<string>());
        Assert.Equal("Wikidata", byName["wikidata"]["display_name"]!.GetValue<string>());
        Assert.Equal(["Movies", "TV"], byName["tmdb"]["media_types"]!.AsArray().Select(type => type!.GetValue<string>()));
        Assert.Equal(["Books"], byName["custom_thing"]["media_types"]!.AsArray().Select(type => type!.GetValue<string>()));
        Assert.False(byName["tmdb"]["is_reachable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task TogglingAProvider_ThatIsNotConfigured_IsNotFound()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/providers/nothing", new { enabled = true });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("Provider 'nothing' not found.", Detail(body));
    }

    [Fact]
    public async Task TogglingAProvider_SavesTheSwitchWithoutItsKeys_AndAnswersItsStatus()
    {
        SeedProvider("sample_provider", apiKey: "secret-key");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/providers/sample_provider", new { enabled = false });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body!["enabled"]!.GetValue<bool>());
        Assert.True(body["has_api_key"]!.GetValue<bool>());
        var saved = _configuration.LoadProvider("sample_provider")!;
        Assert.False(saved.Enabled);
        Assert.Contains("\"enabled\": false", File.ReadAllText(Path.Combine(_configDirectory, "providers", "sample_provider.json")));
        Assert.DoesNotContain("secret-key", File.ReadAllText(Path.Combine(_configDirectory, "providers", "sample_provider.json")));
    }

    [Theory]
    [InlineData("wikidata", "The Universe provider (Wikidata) cannot be removed. In a future version, this may be configurable.")]
    public async Task RemovingAProtectedProvider_IsForbiddenWithItsReason(string name, string expected)
    {
        SeedProvider(name);
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/providers/{name}");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(expected, Detail(body));
        Assert.True(_configuration.LoadProvider(name)!.Enabled);
    }

    [Theory]
    [InlineData("tmdb", "PUT")]
    [InlineData("tvdb", "DELETE")]
    [InlineData("local_filesystem", "DELETE")]
    [InlineData("audnexus", "PUT")]
    [InlineData("fanart_tv", "PUT")]
    public async Task BundledMetadataCannotBeSwitchedOrDeleted(string name, string method)
    {
        SeedProvider(name);
        await using var app = await StartAsync();
        var (status, body) = await SendAsync(app, method, $"{Settings}/providers/{name}", new { enabled = false });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("managed by the Engine", Detail(body));
        Assert.True(_configuration.LoadProvider(name)!.Enabled);
    }

    [Fact]
    public async Task RemovingAProvider_ThatIsNotConfigured_IsNotFound()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/providers/nothing");

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("Provider 'nothing' not found.", Detail(body));
    }

    [Fact]
    public async Task RemovingAProvider_SwitchesItOffInsteadOfDeletingItsFile()
    {
        SeedProvider("sample_provider");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "DELETE", $"{Settings}/providers/sample_provider");

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Null(body);
        Assert.False(_configuration.LoadProvider("sample_provider")!.Enabled);
    }

    [Fact]
    public async Task SavingAProviderConfig_ForAProviderThatIsNotConfigured_IsNotFound()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/providers/nothing/config", new { weight = 0.5 });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("Provider 'nothing' not found.", Detail(body));
    }

    [Fact]
    public async Task SavingAProviderConfig_WithAnUnknownLanguageStrategy_IsABadRequest_AndSavesNothing()
    {
        SeedProvider("sample_provider");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/providers/sample_provider/config", new { weight = 0.2, language_strategy = "everything" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("language_strategy must be one of: source, localized, both.", Detail(body));
        Assert.Equal(1.0, _configuration.LoadProvider("sample_provider")!.Weight);
    }

    [Fact]
    public async Task SavingAProviderConfig_ThatMovesTheStashBoxAddress_IsABadRequest()
    {
        SeedProvider("stashbox", endpoints: new Dictionary<string, string> { ["graphql"] = "https://stash.example/graphql" });
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/providers/stashbox/config",
            new { endpoints = new Dictionary<string, string> { ["graphql"] = "https://elsewhere.example/graphql" } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("managed by the Engine", Detail(body));
        Assert.Equal("https://stash.example/graphql", _configuration.LoadProvider("stashbox")!.Endpoints["graphql"]);
    }

    [Fact]
    public async Task SavingAProviderConfig_ClampsTheNumbers_KeepsTheKeysOut_AndAnswersTheStatus()
    {
        SeedProvider("sample_provider", apiKey: "secret-key");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/providers/sample_provider/config", new
        {
            weight = 4.5,
            throttle_ms = -10,
            max_concurrency = 0,
            timeout_seconds = 500,
            language_strategy = " Localized ",
            custom_icon_name = "  ",
            endpoints = new Dictionary<string, string> { ["api"] = "https://api.example" },
            field_mappings = new[] { new { claim_key = "title", json_path = "$.name", confidence = 0.9 } },
        });

        Assert.Equal(HttpStatusCode.OK, status);
        var saved = _configuration.LoadProvider("sample_provider")!;
        Assert.Equal(1.0, saved.Weight);
        Assert.Equal(0, saved.ThrottleMs);
        Assert.Equal(1, saved.MaxConcurrency);
        Assert.Equal(120, saved.HttpClient!.TimeoutSeconds);
        Assert.Equal("localized", saved.LanguageStrategyRaw);
        Assert.Null(saved.CustomIconName);
        Assert.Equal("https://api.example", saved.Endpoints["api"]);
        Assert.Equal("title", Assert.Single(saved.FieldMappings!).ClaimKey);
        Assert.Equal(120, body!["timeout_seconds"]!.GetValue<int>());
        Assert.DoesNotContain("secret-key", File.ReadAllText(Path.Combine(_configDirectory, "providers", "sample_provider.json")));
    }

    [Fact]
    public async Task SamplingAProvider_ThatIsNotConfigured_IsNotFound()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/providers/nothing/sample", new { title = "Dune" });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("Provider 'nothing' not found.", Detail(body));
    }

    [Fact]
    public async Task SamplingAProvider_ThatIsSwitchedOff_AnswersAMessageAndNoClaims()
    {
        SeedProvider("sample_provider", enabled: false);
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/providers/sample_provider/sample", new { title = "Dune" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Provider disabled. Enable it before fetching sample claims.", body!["message"]!.GetValue<string>());
        Assert.Empty(body["claims"]!.AsArray());
        Assert.Empty(_provider.Requests);
    }

    [Fact]
    public async Task SamplingAProvider_ThatIsConfiguredButNotRegistered_IsNotFoundWithARestartHint()
    {
        SeedProvider("unregistered");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/providers/unregistered/sample", new { title = "Dune" });

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("Provider 'unregistered' is configured but not registered. Restart the Engine after changing provider configuration.", Detail(body));
    }

    [Fact]
    public async Task SamplingAProvider_AsksItWithTheTitleLanguageAndCountry_AndShortensLongValues()
    {
        SeedProvider("sample_provider", endpoints: new Dictionary<string, string> { ["api"] = "https://api.example", ["wikidata_sparql"] = "https://sparql.example" });
        var core = _configuration.LoadCore();
        core.Language = new LanguagePreferences { Metadata = "fr", Display = "fr" };
        core.Country = "CA";
        _configuration.SaveCore(core);
        _provider.Claims = [new ProviderClaim("title", "Dune", 0.9), new ProviderClaim("description", new string('x', 600), 0.5)];
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/providers/sample_provider/sample",
            new { title = "Dune", author = "Frank Herbert", isbn = "123", asin = "B0", media_type = "movies" });

        Assert.Equal(HttpStatusCode.OK, status);
        var request = Assert.Single(_provider.Requests);
        Assert.Equal("Dune", request.Title);
        Assert.Equal("Frank Herbert", request.Author);
        Assert.Equal(MediaType.Movies, request.MediaType);
        Assert.Equal("https://api.example", request.BaseUrl);
        Assert.Equal("https://sparql.example", request.SparqlBaseUrl);
        Assert.Equal("fr", request.Language);
        Assert.Equal("CA", request.Country);
        var claims = body!["claims"]!.AsArray();
        Assert.Equal(2, claims.Count);
        Assert.Equal(501, claims[1]!["value"]!.GetValue<string>().Length);
        Assert.EndsWith("…", claims[1]!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task SamplingAProvider_WithNoTitle_AsksForTheFellowshipOfTheRingAsABook()
    {
        SeedProvider("sample_provider");
        await using var app = await StartAsync();

        await SendAsync(app, "POST", $"{Settings}/providers/sample_provider/sample", new { media_type = "not-a-type" });

        var request = Assert.Single(_provider.Requests);
        Assert.Equal("The Fellowship of the Ring", request.Title);
        Assert.Equal(MediaType.Books, request.MediaType);
    }

    [Fact]
    public async Task SamplingAProvider_ThatCannotBeReached_StillAnswersOkWithTheReason()
    {
        SeedProvider("sample_provider");
        _provider.Fail = new HttpRequestException("boom");
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/providers/sample_provider/sample", new { title = "Dune" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("The provider could not be reached or rejected the request: boom", body!["message"]!.GetValue<string>());
        Assert.Empty(body["claims"]!.AsArray());
    }

    // ── Organisation template ────────────────────────────────────────────────

    [Fact]
    public async Task GettingTheOrganizationTemplate_AnswersTheSavedOneWithItsPreview_OrTheIngestionDefault()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/organization-template");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("default-template", body!["template"]!.GetValue<string>());
        Assert.Equal("preview:default-template", body["preview"]!.GetValue<string>());
    }

    [Fact]
    public async Task PreviewingATemplate_WithNothingInIt_IsABadRequest()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/organization-template/preview", new { template = "  " });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Template cannot be empty.", Detail(body));
    }

    [Fact]
    public async Task PreviewingATemplate_TheOrganizerRejects_AnswersItsReason()
    {
        await using var app = await StartAsync();

        _organizer.Rejected["bad"] = null;
        _organizer.Rejected["worse"] = "no such token";
        var (status, body) = await SendAsync(app, "POST", $"{Settings}/organization-template/preview", new { template = "bad" });
        var (withReason, withReasonBody) = await SendAsync(app, "POST", $"{Settings}/organization-template/preview", new { template = "worse" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Invalid template.", Detail(body));
        Assert.Equal(HttpStatusCode.BadRequest, withReason);
        Assert.Equal("no such token", Detail(withReasonBody));
    }

    [Fact]
    public async Task PreviewingATemplate_WithAnInvalidPerTypeTemplate_NamesTheType_AndSkipsBlankOnes()
    {
        _organizer.Rejected["bad-type"] = "no such token";
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/organization-template/preview",
            new { template = "{Title}", templates = new Dictionary<string, string> { ["music"] = "  ", ["movies"] = "bad-type" } });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Invalid template for 'movies': no such token", Detail(body));
    }

    [Fact]
    public async Task PreviewingATemplate_AnswersThePreviewAndEchoesTheTemplates_WithoutSaving()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/organization-template/preview",
            new { template = "{Title}", templates = new Dictionary<string, string> { ["music"] = "{Artist}" } });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("preview:{Title}", body!["preview"]!.GetValue<string>());
        Assert.Equal("{Artist}", body["templates"]!["music"]!.GetValue<string>());
        Assert.Equal(string.Empty, _configuration.LoadCore().OrganizationTemplate);
    }

    [Fact]
    public async Task SavingTheTemplate_WithNothingInIt_OrOneTheOrganizerRejects_IsABadRequest_AndSavesNothing()
    {
        _organizer.Rejected["bad"] = "nope";
        await using var app = await StartAsync();

        var (empty, emptyBody) = await SendAsync(app, "PUT", $"{Settings}/organization-template", new { template = "" });
        var (bad, badBody) = await SendAsync(app, "PUT", $"{Settings}/organization-template", new { template = "bad" });
        var (perType, perTypeBody) = await SendAsync(app, "PUT", $"{Settings}/organization-template",
            new { template = "{Title}", templates = new Dictionary<string, string> { ["music"] = "bad" } });

        Assert.Equal(HttpStatusCode.BadRequest, empty);
        Assert.Equal("Template cannot be empty.", Detail(emptyBody));
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        Assert.Equal("nope", Detail(badBody));
        Assert.Equal(HttpStatusCode.BadRequest, perType);
        Assert.Equal("Invalid template for 'music': nope", Detail(perTypeBody));
        Assert.Equal(string.Empty, _configuration.LoadCore().OrganizationTemplate);
    }

    [Fact]
    public async Task SavingTheTemplate_SavesTheDefaultAndThePerTypeTemplates()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/organization-template",
            new { template = "{Title}", templates = new Dictionary<string, string> { ["Music"] = "{Artist}" } });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("preview:{Title}", body!["preview"]!.GetValue<string>());
        var core = _configuration.LoadCore();
        Assert.Equal("{Title}", core.OrganizationTemplate);
        Assert.Equal("{Artist}", core.OrganizationTemplates["Music"]);
    }

    [Fact]
    public async Task SavingTheTemplate_WithNoPerTypeTemplates_KeepsTheSavedOnes()
    {
        var core = _configuration.LoadCore();
        core.OrganizationTemplates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["music"] = "{Artist}" };
        _configuration.SaveCore(core);
        await using var app = await StartAsync();

        await SendAsync(app, "PUT", $"{Settings}/organization-template", new { template = "{Title}" });

        Assert.Equal("{Artist}", _configuration.LoadCore().OrganizationTemplates["music"]);
    }

    // ── Hydration, pipelines and media types ────────────────────────────────

    [Fact]
    public async Task TheHydrationSettings_AreReadAndSaved()
    {
        await using var app = await StartAsync();
        var (getStatus, current) = await SendAsync(app, "GET", $"{Settings}/hydration");

        var (putStatus, saved) = await SendAsync(app, "PUT", $"{Settings}/hydration", current);

        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal(HttpStatusCode.OK, putStatus);
        Assert.True(saved!["saved"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ThePipelines_AreReadableButTheEngineManagesTheirOrder()
    {
        await using var app = await StartAsync();

        var (getStatus, current) = await SendAsync(app, "GET", $"{Settings}/pipelines");
        var (defaultsStatus, defaults) = await SendAsync(app, "GET", $"{Settings}/pipelines/defaults");
        var (putStatus, saved) = await SendAsync(app, "PUT", $"{Settings}/pipelines", current);

        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal(HttpStatusCode.OK, defaultsStatus);
        Assert.NotNull(defaults);
        Assert.Equal(HttpStatusCode.BadRequest, putStatus);
        Assert.Equal("The Engine manages provider order.", Detail(saved));
    }

    [Fact]
    public async Task TheDefaultPipelines_AreReadFromTheShippedFile_ByMediaType()
    {
        File.Copy(
            Path.Combine(RepositoryRoot(), "config", "pipeline-priority-defaults.json"),
            Path.Combine(_configDirectory, "pipeline-priority-defaults.json"));
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/pipelines/defaults");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEmpty(body!["pipelines"]!.AsObject());
    }

    [Fact]
    public async Task ThePipelineFlow_RejectsReorderingAndAnswersTheOptions()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/pipelines/flow",
            new { media_types = new Dictionary<string, object[]> { ["Nonsense"] = [] } });
        var (optionsStatus, options) = await SendAsync(app, "GET", $"{Settings}/pipelines/options");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("The Engine manages provider order.", Detail(body));
        Assert.Equal(HttpStatusCode.OK, optionsStatus);
        Assert.NotNull(options);
    }

    [Fact]
    public async Task TheMediaTypes_AreReadAsTheSavedDefinitions()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/media-types");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains(body!["types"]!.AsArray(), type => type!["key"]!.GetValue<string>() == "books");
    }

    [Fact]
    public async Task SavingTheMediaTypes_WithNoTypes_OrDuplicateKeysOrNames_IsABadRequest_AndSavesNothing()
    {
        await using var app = await StartAsync();

        var (none, noneBody) = await SendAsync(app, "PUT", $"{Settings}/media-types", new { version = "1.0", types = Array.Empty<object>() });
        var (dupKey, dupKeyBody) = await SendAsync(app, "PUT", $"{Settings}/media-types", new
        {
            version = "1.0",
            types = new[] { MediaTypeDefinition("a", "One"), MediaTypeDefinition("A", "Two") },
        });
        var (dupName, dupNameBody) = await SendAsync(app, "PUT", $"{Settings}/media-types", new
        {
            version = "1.0",
            types = new[] { MediaTypeDefinition("a", "One"), MediaTypeDefinition("b", "one") },
        });

        Assert.Equal(HttpStatusCode.BadRequest, none);
        Assert.Equal("At least one media type is required.", Detail(noneBody));
        Assert.Equal(HttpStatusCode.BadRequest, dupKey);
        Assert.Equal("Duplicate media type key: 'a'.", Detail(dupKeyBody));
        Assert.Equal(HttpStatusCode.BadRequest, dupName);
        Assert.Equal("Duplicate media type display name: 'One'.", Detail(dupNameBody));
        Assert.DoesNotContain(_configuration.LoadMediaTypes().Types, type => type.Key == "a");
    }

    [Fact]
    public async Task SavingTheMediaTypes_SavesTheList()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/media-types", new
        {
            version = "1.0",
            types = new[] { MediaTypeDefinition("a", "One"), MediaTypeDefinition("b", "Two") },
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body!["saved"]!.GetValue<bool>());
        Assert.Equal(["a", "b"], _configuration.LoadMediaTypes().Types.Select(type => type.Key));
    }

    [Fact]
    public async Task AddingAMediaType_NeedsAKeyAndANameAndAFreshOneOfEach()
    {
        await using var app = await StartAsync();

        var (blank, blankBody) = await SendAsync(app, "POST", $"{Settings}/media-types/add", MediaTypeDefinition(" ", "Games"));
        var (sameKey, sameKeyBody) = await SendAsync(app, "POST", $"{Settings}/media-types/add", MediaTypeDefinition("BOOKS", "Games"));
        var (sameName, sameNameBody) = await SendAsync(app, "POST", $"{Settings}/media-types/add", MediaTypeDefinition("games", "books"));

        Assert.Equal(HttpStatusCode.BadRequest, blank);
        Assert.Equal("Key and display name are required.", Detail(blankBody));
        Assert.Equal(HttpStatusCode.BadRequest, sameKey);
        Assert.Equal("Media type key 'BOOKS' already exists.", Detail(sameKeyBody));
        Assert.Equal(HttpStatusCode.BadRequest, sameName);
        Assert.Equal("Media type 'books' already exists.", Detail(sameNameBody));
    }

    [Fact]
    public async Task AddingAMediaType_SavesItAsACustomOne_AndAnswersTheWholeList()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "POST", $"{Settings}/media-types/add", MediaTypeDefinition("games", "Games", builtIn: true));

        Assert.Equal(HttpStatusCode.OK, status);
        var added = body!["types"]!.AsArray().Single(type => type!["key"]!.GetValue<string>() == "games");
        Assert.False(added!["built_in"]!.GetValue<bool>());
        Assert.False(_configuration.LoadMediaTypes().Types.Single(type => type.Key == "games").BuiltIn);
    }

    [Fact]
    public async Task RemovingAMediaType_ChecksItExistsAndIsNotBuiltIn_ThenRemovesIt()
    {
        await using var app = await StartAsync();
        await SendAsync(app, "POST", $"{Settings}/media-types/add", MediaTypeDefinition("games", "Games"));

        var (missing, missingBody) = await SendAsync(app, "DELETE", $"{Settings}/media-types/nothing");
        var (builtIn, builtInBody) = await SendAsync(app, "DELETE", $"{Settings}/media-types/books");
        var (removed, removedBody) = await SendAsync(app, "DELETE", $"{Settings}/media-types/GAMES");

        Assert.Equal(HttpStatusCode.NotFound, missing);
        Assert.Equal("Media type 'nothing' not found.", Detail(missingBody));
        Assert.Equal(HttpStatusCode.BadRequest, builtIn);
        Assert.Equal("Built-in media types cannot be deleted.", Detail(builtInBody));
        Assert.Equal(HttpStatusCode.NoContent, removed);
        Assert.Null(removedBody);
        Assert.DoesNotContain(_configuration.LoadMediaTypes().Types, type => type.Key == "games");
    }

    // ── Provider icons ───────────────────────────────────────────────────────

    [Fact]
    public async Task UploadingAProviderIcon_WithAnythingButAForm_IsRefusedByTheRouteAsAnUnsupportedType()
    {
        await using var app = await StartAsync();

        var (status, _) = await SendAsync(app, "POST", $"{Settings}/providers/sample_provider/icon", new { });

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
    }

    [Fact]
    public async Task UploadingAProviderIcon_RefusesAMissingFile_ABigOne_AndAWrongType()
    {
        await using var app = await StartAsync();

        var (none, noneBody) = await UploadAsync(app, "sample_provider", null, null);
        var (empty, emptyBody) = await UploadAsync(app, "sample_provider", "icon.png", []);
        var (big, bigBody) = await UploadAsync(app, "sample_provider", "icon.png", new byte[256 * 1024 + 1]);
        var (wrong, wrongBody) = await UploadAsync(app, "sample_provider", "icon.gif", [1, 2, 3]);

        Assert.Equal(HttpStatusCode.BadRequest, none);
        Assert.Equal("No file uploaded.", Detail(noneBody));
        Assert.Equal(HttpStatusCode.BadRequest, empty);
        Assert.Equal("No file uploaded.", Detail(emptyBody));
        Assert.Equal(HttpStatusCode.BadRequest, big);
        Assert.Equal("Icon must be 256 KB or smaller.", Detail(bigBody));
        Assert.Equal(HttpStatusCode.BadRequest, wrong);
        Assert.Equal("Allowed formats: SVG, PNG, JPG.", Detail(wrongBody));
        Assert.False(Directory.Exists(Path.Combine(_configDirectory, "icons")));
    }

    [Fact]
    public async Task UploadingAProviderIcon_ReplacesTheOldOne_AndTheIconIsServedWithItsType()
    {
        await using var app = await StartAsync();
        await UploadAsync(app, "sample_provider", "icon.svg", [60, 115, 118, 103, 62]);

        var (status, body) = await UploadAsync(app, "sample_provider", "icon.PNG", [1, 2, 3, 4]);
        using var served = await app.Client.GetAsync($"{Settings}/providers/sample_provider/icon");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("/settings/providers/sample_provider/icon", body!["path"]!.GetValue<string>());
        Assert.Equal(["sample_provider.png"], Directory.EnumerateFiles(Path.Combine(_configDirectory, "icons")).Select(Path.GetFileName));
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal([1, 2, 3, 4], await served.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task GettingAProviderIcon_ThatWasNeverUploaded_IsNotFound()
    {
        await using var app = await StartAsync();

        var (withoutFolder, withoutFolderBody) = await SendAsync(app, "GET", $"{Settings}/providers/tmdb/icon");
        Directory.CreateDirectory(Path.Combine(_configDirectory, "icons"));
        var (withFolder, _) = await SendAsync(app, "GET", $"{Settings}/providers/tmdb/icon");

        Assert.Equal(HttpStatusCode.NotFound, withoutFolder);
        Assert.Equal("No icon has been uploaded for provider 'tmdb'.", Detail(withoutFolderBody));
        Assert.Equal(HttpStatusCode.NotFound, withFolder);
    }

    // ── Server name and region ──────────────────────────────────────────────

    [Fact]
    public async Task TheServerGeneralSettings_AreReadFromTheCoreSettings()
    {
        var core = _configuration.LoadCore();
        core.ServerName = "Home";
        core.Country = "NZ";
        core.Language = new LanguagePreferences { Display = "de", Metadata = "fr", Additional = ["it"], AcceptAny = false };
        _configuration.SaveCore(core);
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "GET", $"{Settings}/server-general");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Home", body!["server_name"]!.GetValue<string>());
        Assert.Equal("fr", body["language"]!.GetValue<string>());
        Assert.Equal("de", body["display_language"]!.GetValue<string>());
        Assert.Equal("fr", body["metadata_language"]!.GetValue<string>());
        Assert.Equal("it", Assert.Single(body["additional_languages"]!.AsArray())!.GetValue<string>());
        Assert.False(body["accept_any_language"]!.GetValue<bool>());
        Assert.Equal("NZ", body["country"]!.GetValue<string>());
    }

    [Fact]
    public async Task SavingTheServerGeneralSettings_WithABlankName_IsABadRequest_AndSavesNothing()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/server-general", new { server_name = "  " });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("server_name cannot be empty", Detail(body));
    }

    [Fact]
    public async Task SavingTheServerGeneralSettings_TrimsTheName_AndFallsBackToTheMainLanguage()
    {
        await using var app = await StartAsync();

        var (status, body) = await SendAsync(app, "PUT", $"{Settings}/server-general", new
        {
            server_name = "  Home  ",
            language = "es",
            display_language = "",
            metadata_language = "pt",
            country = "BR",
            date_format = "iso8601",
            time_format = "24h",
        });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Null(body);
        var core = _configuration.LoadCore();
        Assert.Equal("Home", core.ServerName);
        Assert.Equal("es", core.Language.Display);
        Assert.Equal("pt", core.Language.Metadata);
        Assert.Equal("BR", core.Country);
        Assert.Equal("iso8601", core.DateFormat);
        Assert.Equal("24h", core.TimeFormat);
    }

    [Fact]
    public async Task TheServerIdentity_IsReadAndSaved_AndABlankNameIsABadRequest()
    {
        await using var app = await StartAsync();
        var (getStatus, current) = await SendAsync(app, "GET", $"{Settings}/server-identity");

        var (blankStatus, _) = await SendAsync(app, "PUT", $"{Settings}/server-identity", new { server_name = " ", host_name = "library" });
        var (putStatus, saved) = await SendAsync(app, "PUT", $"{Settings}/server-identity", new { server_name = "Family Library", host_name = "library" });

        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.NotNull(current);
        Assert.Equal(HttpStatusCode.BadRequest, blankStatus);
        Assert.Equal(HttpStatusCode.OK, putStatus);
        Assert.Equal("Family Library", saved!["server_name"]!.GetValue<string>());
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static object Policy(
        string mode, int invitation, int session, int sessions, bool password, string[]? networks = null) => new
        {
            mode,
            password_sign_in_enabled = password,
            passkey_sign_in_enabled = false,
            external_sign_in_enabled = false,
            trusted_local_networks = networks ?? [],
            invitation_lifetime_hours = invitation,
            session_lifetime_hours = session,
            maximum_active_sessions = sessions,
        };

    private static object Provider(
        string kind = "oidc",
        string displayName = "Acme",
        string clientId = "client",
        string? secret = null,
        bool clear = false,
        string authority = "https://login.example",
        string[]? scopes = null) => new
        {
            kind,
            enabled = true,
            display_name = displayName,
            authority,
            client_id = clientId,
            client_secret = secret,
            clear_client_secret = clear,
            scopes = scopes ?? ["openid", "profile"],
            issuer = "https://login.example",
            authorization_endpoint = "https://login.example/authorize",
            token_endpoint = "https://login.example/token",
            user_information_endpoint = "https://login.example/user",
        };

    private static object MediaTypeDefinition(string key, string name, bool builtIn = false) => new
    {
        key,
        display_name = name,
        icon = "Description",
        extensions = new[] { ".x" },
        built_in = builtIn,
    };

    private void SeedProvider(
        string name,
        bool enabled = true,
        string? displayName = null,
        ProviderDomain domain = ProviderDomain.Universal,
        string? apiKey = null,
        Dictionary<string, string>? endpoints = null)
    {
        _configuration.SaveProvider(new ProviderConfiguration
        {
            Name = name,
            Enabled = enabled,
            DisplayName = displayName ?? string.Empty,
            Domain = domain,
            Endpoints = endpoints ?? [],
            HttpClient = apiKey is null ? null : new HttpClientConfig { ApiKey = apiKey },
        });
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MediaEngine.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate repository root.");
    }

    private static string? Detail(JsonNode? body) => body?["detail"]?.GetValue<string>();

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(TestApplication app, string method, string url, object? body = null)
    {
        var (status, node, _) = await SendWithLocationAsync(app, method, url, body);
        return (status, node);
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body, string? Location)> SendWithLocationAsync(
        TestApplication app, string method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is JsonNode node)
        {
            request.Content = new StringContent(node.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        }
        else if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await app.Client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(response.StatusCode == HttpStatusCode.InternalServerError, text);
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text), response.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> UploadAsync(TestApplication app, string provider, string? fileName, byte[]? bytes)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("x"), "note");
        if (fileName is not null && bytes is not null)
        {
            form.Add(new ByteArrayContent(bytes), "file", fileName);
        }

        using var response = await app.Client.PostAsync($"{Settings}/providers/{provider}/icon", form);
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(response.StatusCode == HttpStatusCode.InternalServerError, text);
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    private readonly SpyFolderResolver _folders = new();

    /// <summary>
    /// Starts the settings route table. Every route policy lets the caller in (the action snapshot pins the policies); a person is a human
    /// session with a session id, which is what the "signed in recently" check reads.
    /// </summary>
    private async Task<TestApplication> StartAsync(bool asPerson = false)
    {
        var authority = new RequestAuthority(
            PrincipalKind.Human,
            true,
            AccountId: _account,
            ActiveProfileId: _me,
            SessionId: Guid.NewGuid(),
            AccountEnabled: true,
            ActiveProfileInUserHousehold: true,
            ActiveProfileIsServerAdministrator: true);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["MediaEngine:ConfigDirectory"] = _configDirectory });
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("test", options => { })
            .Services.AddSingleton(new TestPrincipalChoice(asPerson, _me, authority.SessionId ?? Guid.NewGuid()));
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, EveryPolicyAllowsProvider>();
        builder.Services.AddLogging();
        builder.Services.AddProblemDetails();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHttpClient();
        builder.Services.AddMemoryCache();
        builder.Services.Configure<IngestionOptions>(options => options.OrganizationTemplate = "default-template");
        builder.Services.AddSingleton<IDatabaseConnection>(_database);
        builder.Services.AddTuvimaStorage();
        builder.Services.AddTuvimaDisplay();
        builder.Services.AddSingleton<IConfigurationLoader>(_configuration);
        builder.Services.AddSingleton<IVaultLibraryRepository>(new FixedVaultLibraries());
        builder.Services.AddSingleton<IHouseholdLibraryAccessRepository, TestLibraryVisibility.NoHouseholdLibraries>();
        builder.Services.AddSingleton<LibraryVisibilityRule>();
        builder.Services.AddSingleton<IRequestAuthorityResolver>(new FixedAuthorityResolver(authority, _resolutions));
        builder.Services.AddScoped<IAuthorizationHandler, AdministratorOrApplicationHandler>();
        builder.Services.AddSingleton<IAccountAccessDecisionService, AllowEveryone>();
        builder.Services.AddSingleton<MediaEngine.Domain.Contracts.IAuthorizationEvaluator, AllowEveryEvaluation>();
        builder.Services.AddSingleton<IUsableAdministratorService>(_administrators);
        builder.Services.AddSingleton(_identityService);
        builder.Services.AddSingleton<AuthenticationPolicyMutationGate>();
        builder.Services.AddScoped<MediaEngine.Api.Services.Security.SecureAccountGate>();
        builder.Services.AddScoped<MediaEngine.Api.Services.Security.RecentSignInGuard>();
        builder.Services.AddSingleton<IFileOrganizer>(_organizer);
        builder.Services.RemoveAll<ILibraryFolderResolver>();
        builder.Services.AddSingleton<ILibraryFolderResolver>(_folders);
        builder.Services.RemoveAll<IEnumerable<IExternalMetadataProvider>>();
        builder.Services.AddSingleton<IEnumerable<IExternalMetadataProvider>>(new List<IExternalMetadataProvider> { _provider });
        Shell<ProviderCredentialService>(builder.Services);
        Shell<MediaEngine.Ingestion.Organise.FolderConversionPreviewer>(builder.Services);
        Shell<MediaEngine.Ingestion.Organise.FolderMergePreviewer>(builder.Services);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddTuvimaPlugins();
        builder.Services.AddTuvimaHostedServices();
        builder.Services.AddApiReadServices();
        builder.Services.AddSingleton<ISourceMutationPolicyGate>(new ThrowingMutationGate());
        builder.Services.AddSingleton(NoOpProxy.Create<IImportFolderService>());
        builder.Services.AddSingleton(NoOpProxy.Create<IIngestionEngine>());
        builder.Services.AddSingleton(NoOpProxy.Create<IEventPublisher>());
        builder.Services.AddSingleton<AuthenticationProviderConfigurationService>();
        builder.Services.RemoveAll<MediaFileWriteIntentRepository>();
        builder.Services.AddSingleton(provider => new MediaFileWriteIntentRepository(_database, TimeProvider.System));
        builder.Services.RemoveAll<FileWriteScheduler>();
        builder.Services.AddSingleton(provider =>
        {
            var intents = provider.GetRequiredService<MediaFileWriteIntentRepository>();
            return new FileWriteScheduler(
                intents, [],
                new LibraryMoveRunner(
                    intents, new NoAutoOrganize(), new MediaAssetRepository(_database), new AssetHasher(), _configuration,
                    NullLogger<LibraryMoveRunner>.Instance),
                _configuration, TimeProvider.System, new WorkSignal(), NullLogger<FileWriteScheduler>.Instance);
        });
        foreach (var worker in builder.Services
                     .Where(descriptor => descriptor.ServiceType == typeof(IHostedService)
                         && descriptor.ImplementationType?.Name != "GenericWebHostService")
                     .ToList())
        {
            builder.Services.Remove(worker);
        }

        var app = builder.Build();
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
        app.MapSettingsEndpoints();
        await app.StartAsync();
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        return new TestApplication(app, new Uri(addresses!.Addresses.Single()));
    }

    // A service the covered routes never reach: present so the route can be built, empty so reaching it would throw.
    private static void Shell<T>(IServiceCollection services) where T : class
    {
        services.RemoveAll<T>();
        services.AddSingleton(_ => (T)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T)));
    }

    public void Dispose()
    {
        TestTemp.ReleaseSqlitePool(_databasePath);
        try { _database.Dispose(); } catch (ObjectDisposedException) { /* Already closed by the pool sweep. */ }
        try { File.Delete(_databasePath); } catch (IOException) { /* The OS temp sweep removes a handle SQLite releases late. */ }
        try { Directory.Delete(_configDirectory, recursive: true); } catch (IOException) { /* The OS temp sweep removes it later. */ }
    }

    private sealed class FixedAuthorityResolver(RequestAuthority authority, Counter resolutions) : IRequestAuthorityResolver
    {
        public ValueTask<RequestAuthority> ResolveAsync(HttpContext context, CancellationToken ct = default)
        {
            resolutions.Count++;
            return ValueTask.FromResult(authority);
        }
    }

    private sealed class Counter
    {
        public int Count { get; set; }
    }

    /// <summary>Every policy name the routes ask for lets the caller in; which policy a route asks for is pinned by the Engine action snapshot.</summary>
    private sealed class EveryPolicyAllowsProvider : IAuthorizationPolicyProvider
    {
        private static readonly AuthorizationPolicy Allow = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build();

        public Task<AuthorizationPolicy> GetDefaultPolicyAsync() => Task.FromResult(Allow);

        public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() => Task.FromResult<AuthorizationPolicy?>(null);

        public Task<AuthorizationPolicy?> GetPolicyAsync(string policyName) => Task.FromResult<AuthorizationPolicy?>(Allow);
    }

    private sealed class AllowEveryone : IAccountAccessDecisionService
    {
        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(
            RequestAuthority authority, AccountFeatureId feature, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(
            RequestAuthority authority, Guid requestedLibraryId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());

        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(
            RequestAuthority authority, bool requireSurfaceUnlock, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    private sealed class AllowEveryEvaluation : MediaEngine.Domain.Contracts.IAuthorizationEvaluator
    {
        public ValueTask<AuthorizationDecision> EvaluateAsync(
            RequestAuthority authority,
            AuthorizationRequirement requirement,
            ResourceAuthorizationContext? resource,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    private sealed record TestPrincipalChoice(bool Human, Guid ProfileId, Guid SessionId);

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        TestPrincipalChoice choice)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "settings-pin-test") };
            if (choice.Human)
            {
                claims.Add(new Claim(TuvimaClaimTypes.PrincipalKind, nameof(PrincipalKind.Human)));
                claims.Add(new Claim(TuvimaClaimTypes.SessionId, choice.SessionId.ToString()));
            }

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(
                new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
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

    private sealed class SpyUsableAdministrators : IUsableAdministratorService
    {
        public bool Usable { get; set; } = true;

        public int PolicyChecks { get; private set; }

        public Task<bool> HasUsableAdministratorSignInAsync(AuthSettings policy, CancellationToken ct)
        {
            PolicyChecks++;
            return Task.FromResult(Usable);
        }

        public Task<bool> HasUsableAdministratorSignInAfterAsync(AdministratorSignInLoss loss, CancellationToken ct) =>
            Task.FromResult(Usable);

        public Task<UsableAdministratorStatus> EvaluateForRemoteAsync(CancellationToken ct) =>
            throw new NotSupportedException();
    }

    /// <summary>
    /// The sign-in service the "signed in recently" check asks. The settings routes only ever ask that one question, so every other member
    /// throws; a proxy keeps this spy to the one answer instead of 36 throwing members.
    /// </summary>
    private class SpyIdentity : System.Reflection.DispatchProxy
    {
        public bool Recent { get; set; } = true;

        public static (IFirstPartyIdentityService Service, SpyIdentity Spy) Create()
        {
            var service = Create<IFirstPartyIdentityService, SpyIdentity>();
            return (service, (SpyIdentity)(object)service);
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IFirstPartyIdentityService.IsRecentlyAuthenticatedAsync)
                ? Task.FromResult(Recent)
                : throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class SpyOrganizer : IFileOrganizer
    {
        /// <summary>Templates the organiser refuses, with the reason it gives (null for a refusal with no reason).</summary>
        public Dictionary<string, string?> Rejected { get; } = [];

        public string CalculatePath(IngestionCandidate candidate, string template) => template;

        public string? ValidateTemplate(string template, out string? error)
        {
            if (Rejected.TryGetValue(template, out var reason))
            {
                error = reason;
                return null;
            }

            error = null;
            return $"preview:{template}";
        }

        public Task<string?> ExecuteMoveAsync(string sourcePath, string destinationPath, CancellationToken ct = default) =>
            Task.FromResult<string?>(destinationPath);
    }

    /// <summary>A stand-in for the import-folder and ingestion services the library save asks to start watching: it does nothing and answers nothing.</summary>
    private class NoOpProxy : System.Reflection.DispatchProxy
    {
        public static T Create<T>() where T : class => Create<T, NoOpProxy>();

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            var returned = targetMethod!.ReturnType;
            if (returned == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (returned == typeof(ValueTask))
            {
                return default(ValueTask);
            }

            if (returned.IsGenericType && returned.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var value = returned.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(value)
                    .Invoke(null, [value.IsValueType ? Activator.CreateInstance(value) : null]);
            }

            return returned.IsValueType && returned != typeof(void) ? Activator.CreateInstance(returned) : null;
        }
    }

    /// <summary>The library routes under test never mutate a source file; reaching the gate would be a surprise.</summary>
    private sealed class ThrowingMutationGate : ISourceMutationPolicyGate
    {
        public SourceMutationDecision Evaluate(SourceMutationRequest request) => throw new NotSupportedException();
    }

    private sealed class NoAutoOrganize : IAutoOrganizeService
    {
        public Task TryAutoOrganizeAsync(Guid assetId, CancellationToken ct = default) => Task.CompletedTask;

        public Task<AssetRefilePlan> PlanRefileAsync(Guid assetId, AssetRefilePlacement? placement, CancellationToken ct = default) =>
            Task.FromResult(AssetRefilePlan.Of(AssetRefileDisposition.AlreadyFits, string.Empty));

        public Task<AssetRefileOutcome> RefileAsync(Guid assetId, CancellationToken ct = default) =>
            Task.FromResult(new AssetRefileOutcome(AssetRefileOutcomeKind.AlreadyFits, AssetRefileDisposition.AlreadyFits, string.Empty, null));
    }

    private sealed class SpyProvider : IExternalMetadataProvider
    {
        public List<ProviderLookupRequest> Requests { get; } = [];

        public IReadOnlyList<ProviderClaim> Claims { get; set; } = [];

        public HttpRequestException? Fail { get; set; }

        public string Name => "sample_provider";

        public ProviderDomain Domain => ProviderDomain.Universal;

        public IReadOnlyList<string> CapabilityTags => [];

        public Guid ProviderId { get; } = Guid.NewGuid();

        public bool CanHandle(MediaType mediaType) => true;

        public bool CanHandle(EntityType entityType) => true;

        public Task<IReadOnlyList<ProviderClaim>> FetchAsync(ProviderLookupRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Fail is null ? Task.FromResult(Claims) : Task.FromException<IReadOnlyList<ProviderClaim>>(Fail);
        }
    }

    /// <summary>A folder resolver that knows no library folder, or (when asked) treats every path as a managed, changeable source.</summary>
    private sealed class SpyFolderResolver : ILibraryFolderResolver
    {
        public bool Writable { get; set; }

        public LibraryFolderEntry? ResolveById(string libraryId) => null;

        public LibraryFolderEntry? ResolveForPath(string absolutePath) => null;

        public ResolvedLibrarySource? ResolveSourceForPath(string absolutePath) =>
            Writable
                ? new ResolvedLibrarySource(
                    new LibraryFolderEntry(),
                    new LibrarySourceEntry
                    {
                        Path = absolutePath,
                        ManagementMode = LibrarySourceManagementModes.ManagedByTuvima,
                        AccessMode = LibrarySourceAccessModes.Writable,
                    })
                : null;

        public string? ResolveSourcePath(string absolutePath) => null;
    }
}
