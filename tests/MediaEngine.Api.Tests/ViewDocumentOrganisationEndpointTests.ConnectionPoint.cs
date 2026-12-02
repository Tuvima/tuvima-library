using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Api.Services.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Identity;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

// Health pass WP19 file 4: the View connection point (ViewEndpoints) reads the request, calls one service and shapes the answer. These
// tests pin the answers of the routes whose logic moved (library capacity, scopes, preferences, on this day, Gallery shares, the
// administrator's source routes) and were written and passing on the unmoved code first: same status, same message, same order of checks.
public sealed partial class ViewDocumentOrganisationEndpointTests
{
    private const string UnauthenticatedDetail = "A trusted View profile is required.";
    private const string NotPermitted = "View access is not permitted.";
    private const string MissingDetail = "The View resource was not found.";

    private static async Task<string?> DetailOf(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null;
        }
        catch (JsonException)
        {
            // Not a problem body (an unexpected error page): the test then fails on the text it shows.
            return text;
        }
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string route, object? body = null)
    {
        using var request = new HttpRequestMessage(method, route);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await _client.SendAsync(request);
    }

    // ---- Scopes and preferences ----

    [Fact]
    public async Task Scopes_RefuseAnUnauthenticatedCaller_AndAnAccountThatMayNotUseView()
    {
        using var anonymous = await Send(HttpMethod.Get, "/view/scopes");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(UnauthenticatedDetail, await DetailOf(anonymous));

        var alice = await CreatePerson("StandardUser");
        _actor.Current = alice.Authority;
        DenyViewAccess = true;
        using var denied = await Send(HttpMethod.Get, "/view/scopes");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(NotPermitted, await DetailOf(denied));
    }

    [Fact]
    public async Task Scopes_TellEachPersonWhichKindsTheyMayOpen_AndOnlyAServerAdministratorMayBrowseOtherPeople()
    {
        var (app, client, configuration, root, _) = await StartWithRealFoldersAsync(new CapacityAccessSpy(_ => true, _ => true));
        try
        {
            var household = Guid.NewGuid();
            var full = await CreatePerson("StandardUser", household);
            var limited = await CreatePersonWithout(household, ViewContentKinds.Photos, ViewContentKinds.Documents);
            var admin = await CreatePerson("Administrator", household, serverAdmin: true);

            _actor.Current = full.Authority;
            var all = await Read<ViewScopeResolutionDto>(await client.GetAsync("/view/scopes"));
            Assert.True(all.CanViewDocuments);
            Assert.True(all.CanViewPhotos);
            Assert.True(all.CanViewPersonalVideos);
            Assert.False(all.CanBrowseOtherPeople);
            Assert.NotEmpty(all.AvailableScopes);

            _actor.Current = limited.Authority;
            var narrowed = await Read<ViewScopeResolutionDto>(await client.GetAsync("/view/scopes"));
            Assert.False(narrowed.CanViewDocuments);
            Assert.False(narrowed.CanViewPhotos);
            Assert.True(narrowed.CanViewPersonalVideos);

            _actor.Current = admin.Authority;
            var administrator = await Read<ViewScopeResolutionDto>(await client.GetAsync("/view/scopes"));
            Assert.True(administrator.CanBrowseOtherPeople);
        }
        finally
        {
            await StopAsync(app, client, configuration, root);
        }
    }

    [Fact]
    public async Task Preferences_AreRefusedWithoutAProfile_AndASavedScopeIsReadBack()
    {
        using var anonymousRead = await Send(HttpMethod.Get, "/view/preferences");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousRead.StatusCode);
        Assert.Equal(UnauthenticatedDetail, await DetailOf(anonymousRead));
        using var anonymousWrite = await Send(HttpMethod.Put, "/view/preferences",
            new ViewPreferencesRequest("shared", null, default));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousWrite.StatusCode);

        var alice = await CreatePerson("StandardUser");
        _actor.Current = alice.Authority;
        using var bad = await Send(HttpMethod.Put, "/view/preferences", new ViewPreferencesRequest("nonsense", null, default));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("Scope must be mine, shared, profile or othershared with scopeProfileId.", await DetailOf(bad));

        using var saved = await Send(HttpMethod.Put, "/view/preferences", new ViewPreferencesRequest("mine", null, default, ViewerInfoOpen: false));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var read = await Read<ViewPreferencesDto>(await Send(HttpMethod.Get, "/view/preferences"));
        Assert.Equal(alice.ProfileId, read.ProfileId);
        Assert.Equal(ViewScopeKind.Mine, read.Scope);
        Assert.False(read.ViewerInfoOpen);

        DenyViewAccess = true;
        using var denied = await Send(HttpMethod.Get, "/view/preferences");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedWrite = await Send(HttpMethod.Put, "/view/preferences", new ViewPreferencesRequest("mine", null, default));
        Assert.Equal(HttpStatusCode.Forbidden, deniedWrite.StatusCode);
    }

    // ---- On this day ----

    [Fact]
    public async Task OnThisDay_ChecksTheCallerBeforeTheDate_AndRefusesADateThatIsNotValid()
    {
        using var anonymous = await Send(HttpMethod.Get, "/view/assets/on-this-day?month=13&day=1&year=2020");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var alice = await CreatePerson("StandardUser");
        _actor.Current = alice.Authority;
        foreach (var route in new[]
        {
            "/view/assets/on-this-day?month=13&day=1&year=2020",
            "/view/assets/on-this-day?month=1&day=0&year=2020",
            "/view/assets/on-this-day?month=1&day=1&year=1899",
        })
        {
            using var invalid = await Send(HttpMethod.Get, route);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("The date is not valid.", await DetailOf(invalid));
        }

        var empty = await Read<ViewOnThisDayDto>(await Send(HttpMethod.Get, "/view/assets/on-this-day?month=3&day=4&year=2020"));
        Assert.Empty(empty.Years);
    }

    // ---- Gallery share targets and shares ----

    [Fact]
    public async Task GalleryShares_AreRefusedForADocumentsView_AndForTargetsThatCannotReceiveThem()
    {
        var household = Guid.NewGuid();
        var alice = await CreatePerson("StandardUser", household);
        var bob = await CreatePerson("StandardUser", household);
        var noSharing = await CreatePerson("StandardUser", household);
        await _policies.SavePolicyAsync(ViewProfilePolicy.Default(alice.ProfileId) with { ShareGalleries = true });
        await _policies.SavePolicyAsync(ViewProfilePolicy.Default(noSharing.ProfileId) with { ShareGalleries = false });
        var manual = await CreateManualGallery(alice, "Trip");
        var savedView = (await new ViewGalleryRepository(_database).CreateAsync(new CreateViewGalleryCommand(
            alice.ProfileId, (await _spaces.GetByOwnerAsync(alice.ProfileId))!.Id, "Saved", ViewGalleryKind.Smart,
            SmartRuleJson: DocumentViewRule()))).Id;

        using var anonymous = await Send(HttpMethod.Get, "/view/share-targets");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        _actor.Current = noSharing.Authority;
        using var notSharing = await Send(HttpMethod.Get, "/view/share-targets");
        Assert.Equal(HttpStatusCode.NotFound, notSharing.StatusCode);
        Assert.Equal(MissingDetail, await DetailOf(notSharing));

        _actor.Current = alice.Authority;
        var targets = await Read<List<ViewGalleryShareTargetDto>>(await Send(HttpMethod.Get, "/view/share-targets"));
        Assert.Contains(targets, target => target.ProfileId == bob.ProfileId);
        Assert.DoesNotContain(targets, target => target.ProfileId == alice.ProfileId);

        using var documentsView = await Send(HttpMethod.Put, $"/view/galleries/{savedView:D}/shares",
            new ViewGallerySharesRequest([new ViewGalleryShareRequest(bob.ProfileId, ViewGallerySharePermission.View)]));
        Assert.Equal(HttpStatusCode.Forbidden, documentsView.StatusCode);
        Assert.Equal("A saved Documents view is private and cannot be shared.", await DetailOf(documentsView));

        foreach (var invalid in new[]
        {
            new ViewGalleryShareRequest(alice.ProfileId, ViewGallerySharePermission.View),
            new ViewGalleryShareRequest(Guid.NewGuid(), ViewGallerySharePermission.View),
            new ViewGalleryShareRequest(Guid.Empty, ViewGallerySharePermission.View),
        })
        {
            using var refused = await Send(HttpMethod.Put, $"/view/galleries/{manual.Id:D}/shares",
                new ViewGallerySharesRequest([invalid]));
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Equal("One or more selected profiles cannot receive Gallery shares.", await DetailOf(refused));
        }

        using var accepted = await Send(HttpMethod.Put, $"/view/galleries/{manual.Id:D}/shares",
            new ViewGallerySharesRequest([new ViewGalleryShareRequest(bob.ProfileId, ViewGallerySharePermission.View)]));
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        var shares = await Read<List<ViewGalleryShareDto>>(await Send(HttpMethod.Get, $"/view/galleries/{manual.Id:D}/shares"));
        Assert.Equal(bob.ProfileId, Assert.Single(shares).ProfileId);

        // Someone else's Gallery is the same answer as one that does not exist, before anything about it is read.
        _actor.Current = bob.Authority;
        using var notTheirs = await Send(HttpMethod.Put, $"/view/galleries/{manual.Id:D}/shares", new ViewGallerySharesRequest([]));
        Assert.Equal(HttpStatusCode.NotFound, notTheirs.StatusCode);
        using var notTheirsRead = await Send(HttpMethod.Get, $"/view/galleries/{manual.Id:D}/shares");
        Assert.Equal(HttpStatusCode.NotFound, notTheirsRead.StatusCode);
    }

    // ---- Library capacity ----

    private sealed class CapacityAccessSpy(Func<AccountFeatureId, bool> feature, Func<Guid, bool> library) : IAccountAccessDecisionService
    {
        public List<string> Asked { get; } = [];

        public ValueTask<AuthorizationDecision> EvaluateFeatureAsync(RequestAuthority authority, AccountFeatureId id, CancellationToken cancellationToken = default)
        {
            Asked.Add($"feature:{id}");
            return ValueTask.FromResult(feature(id) ? AuthorizationDecision.Allow() : AuthorizationDecision.Deny(AuthorizationDenialReason.ResourceDenied));
        }

        public ValueTask<AuthorizationDecision> EvaluateLibraryAsync(RequestAuthority authority, Guid libraryId, CancellationToken cancellationToken = default)
        {
            Asked.Add($"library:{libraryId:D}");
            return ValueTask.FromResult(library(libraryId) ? AuthorizationDecision.Allow() : AuthorizationDecision.Deny(AuthorizationDenialReason.ResourceDenied));
        }

        public ValueTask<AuthorizationDecision> EvaluateAdministratorAsync(RequestAuthority authority, bool requireSurfaceUnlock, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuthorizationDecision.Allow());
    }

    /// <summary>A second host over the same data store with a real configuration folder, the real Vault list and a spy for the account checks.</summary>
    private async Task<(WebApplication App, HttpClient Client, ConfigurationDirectoryLoader Configuration, string Root, ViewStorageService Storage)> StartWithRealFoldersAsync(
        CapacityAccessSpy access, Action<LibrariesConfiguration>? shape = null, Action<IServiceCollection>? more = null)
    {
        var root = Path.Combine(Path.GetTempPath(), $"tuvima-view-pins-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var configuration = new ConfigurationDirectoryLoader(Path.Combine(root, "config"));
        var libraries = new LibrariesConfiguration
        {
            StorageLocations = [new ServerStorageLocationConfig { Id = "view", Label = "View", Path = Path.Combine(root, "storage"), AllowWrite = true }],
            ViewStorage = new ViewStorageConfig { StorageLocationId = "view", RelativeRoot = "View" },
        };
        shape?.Invoke(libraries);
        configuration.SaveLibraries(libraries);
        var storage = new ViewStorageService(configuration, _spaces, new ViewSharedLibraryRepository(_database));
        var vaultRepository = new VaultLibraryRepository(_database);
        var (app, client) = await StartAsync(
            StandIns.Where(stub => stub != typeof(IConfigurationLoader) && stub != typeof(IAccountAccessDecisionService)
                && stub != typeof(MediaEngine.Identity.Contracts.IProfileService) && stub != typeof(ViewSharedSourceService)).ToArray(),
            services =>
            {
                services.AddSingleton<IConfigurationLoader>(configuration);
                services.AddSingleton<IAccountAccessDecisionService>(access);
                services.AddSingleton(storage);
                services.AddSingleton<IVaultLibraryRepository>(vaultRepository);
                services.AddSingleton<INsfwAccessRepository>(new NsfwAccessRepository(_database));
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton<VaultAccessResolver>();
                services.AddSingleton<MediaEngine.Identity.Contracts.IProfileService>(new ProfileService(new ProfileRepository(_database)));
                services.AddSingleton(new ViewSharedSourceService(new ViewSharedLibraryRepository(_database), _spaces, storage));
                services.AddAuthorization(options =>
                    options.AddPolicy(MediaEngine.Api.Security.AuthPolicies.Administrator, policy => policy.RequireAuthenticatedUser()));
                more?.Invoke(services);
            });
        return (app, client, configuration, root, storage);
    }

    private static async Task StopAsync(WebApplication app, HttpClient client, ConfigurationDirectoryLoader configuration, string root)
    {
        client.Dispose();
        await app.DisposeAsync();
        configuration.Dispose();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LibraryCapacity_ChecksTheCallerFirst_ThenTheFeature_ThenEachLibrary_AndHidesTheVaultWhileItIsLocked()
    {
        var books = Guid.NewGuid();
        var novels = Guid.NewGuid();
        var secret = Guid.NewGuid();
        var hidden = Guid.NewGuid();
        var allowed = new HashSet<Guid> { books, novels, secret };
        var access = new CapacityAccessSpy(_ => true, id => allowed.Contains(id));
        var folder = Path.Combine(Path.GetTempPath(), $"tuvima-view-cap-{Guid.NewGuid():N}");
        var (app, client, configuration, root, _) = await StartWithRealFoldersAsync(access, libraries =>
        {
            LibraryFolderConfig Library(Guid id, string name, string area) => new()
            {
                Id = id.ToString("D"),
                Name = name,
                Area = area,
                Category = "Books",
                Sources = [new LibrarySourceConfig { Id = Guid.NewGuid().ToString("D"), Path = Directory.CreateDirectory(Path.Combine(folder, name)).FullName }],
            };
            libraries.Libraries = [Library(books, "Books", "read"), Library(novels, "Novels", "read"), Library(secret, "Secret", "read"),
                Library(hidden, "Hidden", "read"), Library(Guid.NewGuid(), "Films", "watch")];
        });
        try
        {
            await new VaultLibraryRepository(_database).AddAsync(new VaultLibrary(
                secret.ToString("D"), VaultLookupSources.None, null, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            var alice = await CreatePerson("StandardUser");

            using var anonymous = await client.GetAsync("/view/library-capacity?area=read");
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal(UnauthenticatedDetail, await DetailOf(anonymous));
            Assert.Empty(access.Asked);

            _actor.Current = alice.Authority;
            var read = await Read<LibraryCapacityDto>(await client.GetAsync("/view/library-capacity?area=Read"));
            Assert.Equal("read", read.Area);
            // One disk, so the allowed libraries share one line; the library the account may not open and the locked Vault one are left out.
            var location = Assert.Single(read.Locations);
            Assert.Equal("Books + Novels", location.Label);
            Assert.DoesNotContain($"library:{secret:D}", access.Asked);
            Assert.Contains($"library:{hidden:D}", access.Asked);

            var empty = await Read<LibraryCapacityDto>(await client.GetAsync("/view/library-capacity?area=nowhere"));
            Assert.Equal("nowhere", empty.Area);
            Assert.Empty(empty.Locations);

            var viewArea = await Read<LibraryCapacityDto>(await client.GetAsync("/view/library-capacity"));
            Assert.Equal("view", viewArea.Area);
            Assert.Equal("View", Assert.Single(viewArea.Locations).Label);
        }
        finally
        {
            await StopAsync(app, client, configuration, root);
        }
    }

    [Fact]
    public async Task LibraryCapacity_RefusesTheViewAreaWithAnEmptyForbid_WhenTheAccountMayNotUseView()
    {
        var access = new CapacityAccessSpy(feature => feature != AccountFeatureId.View, _ => true);
        var (app, client, configuration, root, _) = await StartWithRealFoldersAsync(access);
        try
        {
            _actor.Current = (await CreatePerson("StandardUser")).Authority;
            using var refused = await client.GetAsync("/view/library-capacity");
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Equal(["feature:view"], access.Asked);
        }
        finally
        {
            await StopAsync(app, client, configuration, root);
        }
    }

    // ---- The administrator's source routes ----

    private async Task<Guid> AddManagedSource(ViewStorageService storage, Person person, string sourceKey, string name = "Folder")
    {
        var space = (await _spaces.GetByOwnerAsync(person.ProfileId))!;
        return (await storage.EnsureManagedSourceAsync(space, name, ViewSourceType.Folder, sourceKey, default, ViewContentKinds.Photos, null)).Id;
    }

    [Fact]
    public async Task ProfileSourceRoutes_AnswerEachRefusalWithTheSameStatusAndMessage()
    {
        var access = new CapacityAccessSpy(_ => true, _ => true);
        var (app, client, configuration, root, storage) = await StartWithRealFoldersAsync(access);
        try
        {
            var admin = await CreatePerson("Administrator", serverAdmin: true);
            var alice = await CreatePerson("StandardUser");
            var noView = await CreatePerson("StandardUser");
            await _policies.SavePolicyAsync(ViewProfilePolicy.Default(noView.ProfileId) with { ViewEnabled = false });
            _actor.Current = admin.Authority;
            var ordinary = await AddManagedSource(storage, alice, "test:ordinary");
            var builtIn = await AddManagedSource(storage, alice, "builtin:browser-uploads", "Uploads");

            async Task<(HttpStatusCode Status, string? Detail)> Call(HttpMethod method, string route, object? body = null)
            {
                using var request = new HttpRequestMessage(method, route);
                if (body is not null)
                {
                    request.Content = JsonContent.Create(body);
                }

                using var response = await client.SendAsync(request);
                return (response.StatusCode, response.Content.Headers.ContentLength is 0 ? null : await DetailOf(response));
            }

            var unknown = Guid.NewGuid();
            Assert.Equal((HttpStatusCode.NotFound, $"Profile '{unknown}' not found."), await Call(HttpMethod.Get, $"/view/admin/profiles/{unknown:D}/sources"));
            Assert.Equal((HttpStatusCode.NotFound, $"Profile '{unknown}' not found."), await Call(HttpMethod.Post, $"/view/admin/profiles/{unknown:D}/sources",
                new CreateViewSourceRequest("", "linked")));

            // The checks of a new source run in this order: name, View on for the profile, storage mode, kind.
            var route = $"/view/admin/profiles/{alice.ProfileId:D}/sources";
            Assert.Equal((HttpStatusCode.BadRequest, "A source name is required."), await Call(HttpMethod.Post, route, new CreateViewSourceRequest(" ", "nonsense", ContentKind: "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "Enable View for this profile before adding a source."),
                await Call(HttpMethod.Post, $"/view/admin/profiles/{noView.ProfileId:D}/sources", new CreateViewSourceRequest("Trip", "nonsense", ContentKind: "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "Choose managed or linked storage."), await Call(HttpMethod.Post, route, new CreateViewSourceRequest("Trip", "nonsense", ContentKind: "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "Choose what the folder holds: photos, personal_videos or documents."),
                await Call(HttpMethod.Post, route, new CreateViewSourceRequest("Trip", "linked", ContentKind: "nonsense")));

            var review = await Read<ViewPersonalSpaceAdminReviewDto>(await client.GetAsync(route));
            Assert.Equal(alice.ProfileId, review.ProfileId);
            Assert.NotNull(review.PersonalSpace);
            Assert.Contains(review.Sources, source => source.Id == ordinary);

            var noSpace = Guid.NewGuid();
            using (var connection = _database.CreateConnection())
            {
                connection.Execute("""
                    INSERT INTO profiles (id, display_name, avatar_color, role, created_at)
                    VALUES (@id, 'No space', '#7C4DFF', 'StandardUser', @now);
                    """, new { id = noSpace, now = DateTimeOffset.UtcNow });
            }

            var bare = await Read<ViewPersonalSpaceAdminReviewDto>(await client.GetAsync($"/view/admin/profiles/{noSpace:D}/sources"));
            Assert.Null(bare.PersonalSpace);
            Assert.Empty(bare.Sources);

            // Changing a source: the source is found first, then the name, then the kind.
            var update = $"/view/admin/profiles/{alice.ProfileId:D}/sources/{ordinary:D}";
            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Put, $"/view/admin/profiles/{alice.ProfileId:D}/sources/{Guid.NewGuid():D}", new UpdateViewSourceRequest("", true)));
            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Put, $"/view/admin/profiles/{noSpace:D}/sources/{ordinary:D}", new UpdateViewSourceRequest("Name", true)));
            Assert.Equal((HttpStatusCode.BadRequest, "A source name is required."), await Call(HttpMethod.Put, update, new UpdateViewSourceRequest(" ", true, ContentKind: "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "Choose what the folder holds: photos, personal_videos or documents."),
                await Call(HttpMethod.Put, update, new UpdateViewSourceRequest("Name", true, ContentKind: "nonsense")));

            // Detaching: unknown profile or source is not found, the built-in browser upload source is refused.
            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Delete, $"/view/admin/profiles/{noSpace:D}/sources/{ordinary:D}"));
            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Delete, $"/view/admin/profiles/{alice.ProfileId:D}/sources/{Guid.NewGuid():D}"));
            Assert.Equal((HttpStatusCode.Conflict, "The built-in browser upload source cannot be detached."),
                await Call(HttpMethod.Delete, $"/view/admin/profiles/{alice.ProfileId:D}/sources/{builtIn:D}"));

            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Post, $"/view/admin/profiles/{noSpace:D}/reconcile"));
        }
        finally
        {
            await StopAsync(app, client, configuration, root);
        }
    }

    [Fact]
    public async Task SharedSourceRoutes_AnswerEachRefusalWithTheSameStatusAndMessage()
    {
        var access = new CapacityAccessSpy(_ => true, _ => true);
        var (app, client, configuration, root, _) = await StartWithRealFoldersAsync(access);
        try
        {
            _actor.Current = (await CreatePerson("Administrator", serverAdmin: true)).Authority;

            async Task<(HttpStatusCode Status, string? Detail)> Call(HttpMethod method, string route, object? body = null)
            {
                using var request = new HttpRequestMessage(method, route);
                if (body is not null)
                {
                    request.Content = JsonContent.Create(body);
                }

                using var response = await client.SendAsync(request);
                return (response.StatusCode, response.Content.Headers.ContentLength is 0 ? null : await DetailOf(response));
            }

            Assert.Equal((HttpStatusCode.BadRequest, "A source name is required."), await Call(HttpMethod.Post, "/view/admin/shared/sources", new CreateViewSourceRequest("", "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "Choose managed or linked storage."), await Call(HttpMethod.Post, "/view/admin/shared/sources", new CreateViewSourceRequest("Trip", "nonsense", ContentKind: "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "Choose what the folder holds: photos, personal_videos or documents."),
                await Call(HttpMethod.Post, "/view/admin/shared/sources", new CreateViewSourceRequest("Trip", "managed", ContentKind: "nonsense")));
            Assert.Equal((HttpStatusCode.BadRequest, "A source name is required."), await Call(HttpMethod.Put, $"/view/admin/shared/sources/{Guid.NewGuid():D}", new UpdateViewSourceRequest(" ", true)));
            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Put, $"/view/admin/shared/sources/{Guid.NewGuid():D}", new UpdateViewSourceRequest("Name", true)));
            Assert.Equal((HttpStatusCode.NotFound, MissingDetail), await Call(HttpMethod.Delete, $"/view/admin/shared/sources/{Guid.NewGuid():D}"));

            using var listed = await client.GetAsync("/view/admin/shared/sources");
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            Assert.NotNull(await listed.Content.ReadFromJsonAsync<List<ViewSourceAdminDto>>());
        }
        finally
        {
            await StopAsync(app, client, configuration, root);
        }
    }
}
