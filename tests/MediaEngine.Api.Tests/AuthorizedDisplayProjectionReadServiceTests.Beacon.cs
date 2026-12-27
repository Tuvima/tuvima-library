using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Dapper;
using MediaEngine.Api.Endpoints;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.Playback;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Display;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Api.Tests;

public sealed partial class AuthorizedDisplayProjectionReadServiceTests
{
    [Fact]
    public async Task BeaconPhoneFollowsAnIndependentPlayerOverHttp()
    {
        var account = Guid.NewGuid();
        await CreateHumanAsync(account, new HashSet<AccountFeatureId> { AccountFeatureId.Watch }, new HashSet<Guid>());
        var film = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "The Expanse", "Movies");
        var next = await InsertOwnedWorkWithIdAsync(Guid.NewGuid(), "After the Collapse", "Movies");
        var collection = Guid.NewGuid();
        using var sql = _database.CreateConnection();
        sql.Execute("""
            INSERT INTO collections(id, display_name, collection_type, scope, resolution, membership_mode, is_enabled)
            VALUES(@collection, 'Survival', 'Custom', 'library', 'materialized', 'Manual', 1);
            INSERT INTO collection_items(id, collection_id, work_id, sort_order)
            VALUES(@a, @collection, @source, 0), (@b, @collection, @target, 1);
            """, new { collection, a = Guid.NewGuid(), b = Guid.NewGuid(), source = film.WorkId, target = next.WorkId });
        var profile = Profile.SeedProfileId;
        var playerId = Guid.NewGuid();
        var phoneId = Guid.NewGuid();
        var settings = new UserPlaybackSettingsService(_database, new ProfileRepository(_database));
        await settings.SetSpoilerLevelAsync(profile, SpoilerLevels.Strict);
        var worlds = new PrivateWorldService(_database);
        Task<PrivateWorld?> Edit(CrewEdit? edit) => worlds.ExecuteAsync(film.AssetId, edit,
            () => Task.FromResult<Guid?>(profile), _ => Task.FromResult(true), default);
        var empty = await Edit(null);
        var saved = await Edit(new CrewEdit(empty!.Version, Guid.NewGuid(), Name: "Holden", Vessel: "Canterbury",
            Type: "spacecraft", Role: "executive_officer", Reference: "Opening", Confirmed: true, Introduction: true));
        var crew = Assert.Single(saved!.Links, x => x.Forward);
        var later = await Edit(new CrewEdit(saved.Version, Guid.NewGuid(), Name: "Naomi", Craft: crew.To,
            Vessel: "Canterbury", Type: "spacecraft", Role: "chief_engineer", Reference: "Later", Confirmed: true, Reveal: 50));
        Assert.NotNull(later!.Receipt);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var services = builder.Services;
        var http = new HttpContextAccessor();
        var kit = CreatePlayerKit(http, profile);
        var resolver = new RequestAuthorityResolver(_accounts, _applications);
        var access = new ProfileAccessRepository(_database);
        var decisions = new AccountAccessDecisionService(access,
            new GrantAdminUnlockService(access, new StubProfilePins(), TimeProvider.System), SelectedAwareRule());
        var evaluator = new AuthorizationEvaluator(decisions, _applications, new PermissionRegistry(),
            new AuthorizationAuditWriter(_accounts), http);
        services.AddSingleton<IHttpContextAccessor>(http);
        services.AddSingleton<IRequestAuthorityResolver>(resolver);
        services.AddSingleton<IAuthorizationEvaluator>(evaluator);
        services.AddSingleton(new CatalogueResourceAuthorizationService(_database, resolver, decisions, evaluator));
        services.AddSingleton(new AuthorizedDisplayProjectionReadService(new StubRawProjection([], []), http, resolver,
            access, SelectedAwareRule(), evaluator, _database));
        services.AddSingleton<IDatabaseConnection>(_database);
        services.AddSingleton<IUserPlaybackSettingsService>(settings);
        services.AddSingleton<IPersonCreditReadService>(new PersonCreditReadService(
            new CanonicalValueArrayRepository(_database), new PersonRepository(_database), _database, http));
        services.AddSingleton<IProfileRepository>(new ProfileRepository(_database));
        services.AddSingleton(new CollectionCatalogReadService(new CollectionRepository(_database),
            new SeriesManifestRepository(_database), new PersonRepository(_database), new ArtworkPaletteService(),
            new CollectionMediaLookupReadService(_database), _database, NullLogger<CollectionCatalogReadService>.Instance));
        services.AddSingleton(kit.Player);
        services.AddSingleton(new PlayerCatalogueScope(http));
        services.AddSingleton<ICompanionSessionService>(kit.Companion);
        services.AddAuthorization(options =>
            options.AddPolicy(AuthPolicies.Authenticated, policy => policy.RequireAuthenticatedUser()));
        CompanionContextEndpointTests.DeclareUnusedEngineServices(services);
        await using var app = builder.Build();
        // Simulate the paired sign-ins only. Production scopes, resource checks, SQL and filters run on each request.
        app.Use(async (context, next) =>
        {
            var phone = context.Request.Headers["X-Test-Device"] == "phone";
            var identity = new ClaimsIdentity("test");
            void Claim(string type, string value) => identity.AddClaim(new Claim(type, value));
            Claim(TuvimaClaimTypes.PrincipalKind, (phone ? PrincipalKind.DelegatedUserClient : PrincipalKind.Human).ToString());
            Claim(TuvimaClaimTypes.DeviceId, (phone ? phoneId : playerId).ToString());
            Claim(TuvimaClaimTypes.ActiveProfileId, profile.ToString());
            Claim(TuvimaClaimTypes.AccountId, account.ToString());
            if (phone)
            {
                Claim(TuvimaClaimTypes.ApplicationId, BuiltInApplicationIds.NativeClient.ToString());
                foreach (var scope in new[] { ClientApiScopes.LibraryRead, ClientApiScopes.QueueRead,
                    ClientApiScopes.ProgressRead, ClientApiScopes.PlaybackRead })
                {
                    if (context.Request.Headers["X-Omit"] != scope)
                    {
                        Claim(TuvimaClaimTypes.Scope, scope);
                    }
                }
            }
            context.User = new ClaimsPrincipal(identity);
            await next();
        });
        app.UseAuthorization();
        app.MapPlayerEndpoints();
        app.MapCompanionEndpoints();
        app.MapPrivateWorldEndpoints();
        await app.StartAsync();
        try
        {
            var address = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            using var player = new HttpClient { BaseAddress = address };
            using var phone = new HttpClient { BaseAddress = address };
            phone.DefaultRequestHeaders.Add("X-Test-Device", "phone");
            Guid? session = null;
            async Task Beat(double position, bool playing = true, bool ended = false)
            {
                var beat = DeviceBeat(profile, "untrusted", film.AssetId, position, session, ended) with { IsPlaying = playing };
                using var response = await player.PostAsJsonAsync("/api/v1/player/heartbeat", beat);
                response.EnsureSuccessStatusCode();
                session = (await response.Content.ReadFromJsonAsync<PlayerStateDto>())!.SessionId;
                kit.Clock.Set(DateTimeOffset.UtcNow);
            }
            async Task<CompanionLiveDeviceDto> Live() => Assert.Single(
                (await phone.GetFromJsonAsync<CompanionDeviceListDto>("/api/v1/companion/devices"))!.Devices);
            var path = $"/api/v1/companion/lens/{film.AssetId}";
            var selection = new BeaconRequest(profile, playerId.ToString());
            async Task<LensView> Read(Guid? reveal = null)
            {
                using var response = await phone.PostAsJsonAsync(path, selection with { Reveal = reveal });
                response.EnsureSuccessStatusCode();
                Assert.True(response.Headers.CacheControl?.NoStore);
                return (await response.Content.ReadFromJsonAsync<LensView>())!;
            }
            await Beat(200);
            var first = await Live();
            Assert.Equal(selection.Device, first.DeviceId);
            Assert.Equal(film.AssetId, first.AssetId);
            var route = $"/api/v1/me/guides/{collection}";
            var choice = new GuideChoice(film.WorkId, next.WorkId, "Another take on survival");
            async Task<GuideSettings> Save(GuideUpdate update)
            {
                using var response = await player.PostAsJsonAsync(route, update);
                response.EnsureSuccessStatusCode();
                return (await response.Content.ReadFromJsonAsync<GuideSettings>())!;
            }
            Assert.Empty((await Read()).Guides!);
            Assert.True((await Save(new(true, choice))).Enabled);
            Assert.Equal(choice.Note, Assert.Single((await Read()).Guides!).Note);
            Assert.False((await Save(new(false))).Enabled);
            Assert.Empty((await Read()).Guides!);
            Assert.True((await Save(new(true))).Enabled);
            sql.Execute("DELETE FROM collection_items WHERE work_id=@WorkId", new { next.WorkId });
            Assert.Empty((await Read()).Guides!);
            var retained = await player.GetFromJsonAsync<GuideSettings>(route);
            Assert.False(Assert.Single(retained!.Choices).Current);
            Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync(route, new GuideUpdate(true, choice))).StatusCode);
            var quick = await Read();
            Assert.Equal("Canterbury", Assert.Single(quick.Links, x => x.Forward).Target);
            Assert.Equal("Naomi", (await Read(Assert.Single(quick.Hidden))).Detail?.Name);
            Assert.Null((await Read()).Detail);
            Assert.Equal(first.PositionSeconds, (await Live()).PositionSeconds);
            await Beat(650, playing: false);
            Assert.Equal("paused", (await Live()).PlaybackState);
            Assert.Contains((await Read()).Links, x => x.Name == "Naomi");
            await Beat(100);
            Assert.DoesNotContain((await Read()).Links, x => x.Name == "Naomi");
            foreach (var invalid in new[] { selection with { Profile = Guid.NewGuid() }, selection with { Device = phoneId.ToString() } })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await phone.PostAsJsonAsync(path, invalid)).StatusCode);
            }
            phone.DefaultRequestHeaders.Add("X-Omit", ClientApiScopes.ProgressRead);
            Assert.Equal(HttpStatusCode.Forbidden, (await phone.PostAsJsonAsync(path, selection)).StatusCode);
            phone.DefaultRequestHeaders.Remove("X-Omit");
            Assert.Equal(100, (await Live()).PositionSeconds);
            kit.Clock.Advance(TimeSpan.FromMinutes(2));
            Assert.Equal(HttpStatusCode.NotFound, (await phone.PostAsJsonAsync(path, selection)).StatusCode);
            await Beat(110);
            Assert.Equal(110, (await Live()).PositionSeconds);
            Assert.DoesNotContain((await Read()).Links, x => x.Name == "Naomi");
            sql.Execute("UPDATE media_assets SET is_orphaned=1 WHERE id=@AssetId", new { film.AssetId });
            Assert.Equal(HttpStatusCode.NotFound, (await phone.PostAsJsonAsync(path, selection)).StatusCode);
            sql.Execute("UPDATE media_assets SET is_orphaned=0 WHERE id=@AssetId", new { film.AssetId });
            await Beat(115, playing: false, ended: true);
            Assert.Equal(HttpStatusCode.NotFound, (await phone.PostAsJsonAsync(path, selection)).StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
