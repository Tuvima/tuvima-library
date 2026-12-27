using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Json;
using Dapper;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.LocalAi;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Api.Tests;

public sealed partial class CompanionContextEndpointTests
{
    private readonly WorldWire _wire = new();
    private readonly Guid _worldLibrary = Guid.NewGuid();
    private readonly Guid _worldEdition = Guid.NewGuid();
    private readonly Guid _worldAsset = Guid.NewGuid();
    private WorldRuntimeHost _host = null!;
    private WorldActor _access = null!;

    private void RegisterWorldTestServices(IServiceCollection services)
    {
        _access = new WorldActor(Profile.SeedProfileId, _worldLibrary);
        services.AddSingleton(new AiRoutingRepository(_database));
        services.AddSingleton<CompanionPermissions>();
        services.AddSingleton(sp => new CatalogueResourceAuthorizationService(_database,
            sp.GetRequiredService<IRequestAuthorityResolver>(), _access, _access));
        services.AddSingleton<ICompanionSessionService>(new Following(_worldAsset, _filmId));
        services.AddSingleton<WorldRuntimeHost>(_ => _host);
    }

    private sealed class Following(Guid asset, Guid work) : ICompanionSessionService
    {
        public Task<CompanionSessionDto> GetSessionAsync(Guid? profileId, string? companionDeviceId, CancellationToken ct) =>
            Task.FromResult(new CompanionSessionDto
            {
                ProfileId = profileId!.Value,
                CompanionDeviceId = companionDeviceId!,
                Mode = CompanionModes.Follow,
                FollowedDeviceId = "player",
                IsFollowedDeviceLive = true,
                ObservedAt = DateTimeOffset.UtcNow,
                Followed = new()
                {
                    DeviceId = "player",
                    WorkId = work,
                    AssetId = asset,
                    PositionSeconds = 45,
                    UpdatedAt = DateTimeOffset.UtcNow
                }
            });

        public Task<CompanionDeviceListDto> GetDevicesAsync(Guid? profileId, CancellationToken ct) => throw new NotSupportedException();
        public Task<CompanionSessionDto> FollowAsync(CompanionFollowRequestDto request, CancellationToken ct) => throw new NotSupportedException();
        public Task<CompanionSessionDto> SetManualAsync(CompanionManualPositionRequestDto request, CancellationToken ct) => throw new NotSupportedException();
        public Task ClearAsync(Guid? profileId, string? companionDeviceId, CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("answer")]
    [InlineData("before")]
    [InlineData("listed")]
    [InlineData("returned")]
    public async Task SignedInLookupRechecksThePublishedAsset(string revoke)
    {
        const string path = "/api/v1/companion/lookup";
        var (host, permit) = _wire.Create(_database, new(Profile.SeedProfileId, _worldLibrary, _filmId, _filmId),
            TimeProvider.System, WorldPurpose.Question, new(_filmId, _worldEdition, _worldAsset, "fixture"));
        _host = host;
        var repo = _app.Services.GetRequiredService<AiRoutingRepository>();
        var owner = Profile.SeedProfileId;
        var edition = _worldEdition;
        using (var sql = _database.CreateConnection())
        {
            sql.Execute("""
                INSERT INTO works(id,media_type,wikidata_match_locked) VALUES(@work,'Movies',1);
                INSERT INTO editions(id,work_id) VALUES(@edition,@work);
                INSERT INTO media_assets(id,edition_id,library_id,content_hash,file_path_root)
                    VALUES(@asset,@edition,@library,'fixture','synthetic');
                """, new { work = _filmId, edition, asset = _worldAsset, library = _worldLibrary.ToString() });
        }
        var prefs = await repo.CompanionAsync(owner, default);
        Assert.True(await repo.SetCompanionAsync(new(owner, prefs.Revision, "inherit", true, prefs.Version), default));
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var source = Guid.NewGuid();
        var until = DateTimeOffset.UtcNow.AddMinutes(2);
        StoryAccount scope = new(owner, _worldLibrary, _filmId, _filmId);
        WorldPlayback playback = new(Guid.NewGuid(), _actor.Device.ToString(), "player", "fixture", 1, WorldSpoilers.Strict, false);
        WorldGuideRights rights = new(scope, edition, _worldAsset, from, playback, 2, 1, permit.Service, until);
        WorldReading reading = new(new(owner, Guid.NewGuid(), _worldAsset, edition.ToString(), _filmId.ToString(),
            2, 1, 1, false, "track", 0), scope, _worldAsset, edition, 45000,
            new(scope, [new(from, scope, PrivateWorldService.Types["individual"], "Ira"),
                new(to, scope, PrivateWorldService.Types["spacecraft"], "Dawn")], revision: 2),
            new[] { from, to }.ToFrozenSet(),
            [new(scope, new(from, Relation.Crew, to, "captain"), [new(source, 1, "Chapter", until)], true, edition, 40000)],
            new[] { (source, 1L) }.ToFrozenSet(), true, playback);
        using var revoked = new CancellationTokenSource();
        Assert.True(host.PublishGuide(permit, rights, () => rights, () => reading, _ => null, revoked.Token));

        var request = new CompanionQuestion(owner, _filmId, "Who is the captain?");
        _access.Allowed = revoke != "before";
        using var response = await _client.PostAsJsonAsync(path, request);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var preview = (await response.Content.ReadFromJsonAsync<CompanionAnswer>())!.WorldPreview;
        Assert.Equal(0, _wire.Posts);
        if (revoke == "before")
        {
            Assert.Null(preview);
            return;
        }
        Assert.NotNull(preview);
        using var forged = await _client.PostAsJsonAsync(path, request with { WorldApproval = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, forged.StatusCode);
        Assert.Equal(0, _wire.Posts);
        var confirmed = request with { WorldApproval = preview.Approval };
        if (revoke == "listed")
        {
            _wire.Listed = () => _access.Allowed = false;
        }
        if (revoke == "returned")
        {
            _wire.Posted = () => _access.Allowed = false;
        }
        using var reply = await _client.PostAsJsonAsync(path, confirmed);
        Assert.Equal(revoke == "answer" ? HttpStatusCode.OK : HttpStatusCode.NotFound, reply.StatusCode);
        if (revoke == "answer")
        {
            var result = await reply.Content.ReadFromJsonAsync<CompanionAnswer>();
            Assert.Equal("Chapter", result!.Source);
            Assert.Equal(Assert.Single(preview.Facts), result.Subject);
        }
        _access.Allowed = true;
        using var replay = await _client.PostAsJsonAsync(path, confirmed);
        Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);
        Assert.Equal(revoke == "listed" ? 0 : 1, _wire.Posts);
    }
}
