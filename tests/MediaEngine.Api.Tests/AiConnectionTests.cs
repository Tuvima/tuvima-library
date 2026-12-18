using System.Text.Json;
using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.LocalAi;
using MediaEngine.Application.Plugins.AiFeatures;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

public sealed partial class AiFeaturePluginTests
{
    private sealed class NoSecrets : ISecretStore
    {
        public string Encrypt(string plaintext) => throw new InvalidOperationException();
        public string Decrypt(string ciphertext) => throw new InvalidOperationException();
    }

    [Theory]
    [InlineData("https://169.254.169.254")]
    [InlineData("http://192.168.1.7")]
    [InlineData("https://10.0.0.1/agent")]
    [InlineData("https://10.0.0.1/?key=private")]
    [InlineData("https://name@10.0.0.1")]
    [InlineData("https://8.8.8.8")]
    [InlineData("https://[fe80::1]")]
    public void RejectUnsafeOrigin(string origin) =>
        Assert.Throws<ArgumentException>(() => LmStudioClient.Validate(origin, "fake"));

    [Theory]
    [InlineData("length", "dark", "demo", false)]
    [InlineData("stop", "invented", "demo", false)]
    [InlineData("stop", "dark", "different", false)]
    [InlineData("stop", "dark", "demo", true)]
    public void RejectUntrustedResponse(string reason, string tag, string model, bool tools)
    {
        var message = new Dictionary<string, object> { ["content"] = JsonSerializer.Serialize(new { tags = new[] { tag } }) };
        if (tools)
        {
            message["tool_calls"] = new[] { "execute" };
        }

        var result = JsonSerializer.SerializeToElement(new { model, choices = new[] { new { finish_reason = reason, message } } });
        Assert.Throws<JsonException>(() => LmStudioClient.Parse(result, "demo", ["dark"]));
    }

    [Fact]
    public void ResolveNeverFallsBack()
    {
        var r = new AiRoute(4, 1, "builtin", Guid.NewGuid().ToString(), false, "", null);
        Assert.Equal(AiRouteStatus.Disabled, r.Resolve(false, true, true, true));
        Assert.Equal(AiRouteStatus.Disconnected, r.Resolve(true, false, true, true));
        Assert.Equal(AiRouteStatus.NeedsApproval, r.Resolve(true, true, true, false));
        Assert.Equal(AiRouteStatus.Incompatible, r.Resolve(true, true, false, true));
        Assert.Equal(AiRouteStatus.Ready, r.Resolve(true, true, true, true));
        Assert.Equal(AiRouteStatus.BuiltIn, (r with { Mood = "inherit" }).Resolve(true, false, false, false));
        Assert.Equal(AiRouteStatus.Unassigned, (r with { Mood = "inherit", Default = "none" }).Resolve(true, false, false, false));
    }

    [Theory]
    [InlineData(true, "builtin")]
    [InlineData(false, "inherit")]
    public async Task InitializeOnceAndNeverAssumeExternalConsent(bool existing, string expected)
    {
        var store = new AiRoutingRepository(_routingDb);
        Assert.Equal(1, await store.InitializeAsync(existing));
        Assert.Equal(0, await store.InitializeAsync(!existing));
        var current = store.Current();
        Assert.Equal("none", current.Default);
        Assert.Equal(expected, current.Mood);
        Assert.Equal(existing, current.AnalysisLocal);
        if (!existing)
        {
            _catalog.SetEnabled(AiFeaturePluginIds.DescriptionInsights, true);
            Assert.False(_switches.AnyOn);
        }
    }

    [Fact]
    public async Task RestoredConfigurationAndExpiredProofCannotAuthorizeWork()
    {
        var store = new AiRoutingRepository(_routingDb);
        var id = await ConnectFake(store);
        using var c = _routingDb.CreateConnection();
        c.Execute("UPDATE ai_service_access SET expires=0");
        Assert.Null(store.Verified(id.ToString()));
        Assert.False(Assert.Single((await store.SummaryAsync(true, default)).Services).Verified);
        c.Execute("DELETE FROM ai_service_access");
        Assert.Null(store.Verified(store.Current().Destination));
        Assert.False(await store.SaveAsync(new("features", 3, id.ToString(), Approved: true), null, default));
    }

    [Fact]
    public async Task DiscoveryIsReadOnlyAndRechecksPermissionBeforePost()
    {
        await using var app = WebApplication.CreateBuilder().Build();
        var posts = 0;
        app.MapGet("/api/v1/models", () => new { models = new[] { new { type = "llm", loaded_instances = new[] { new { id = "demo" } } } } });
        app.MapPost("/v1/chat/completions", () => { posts++; return Results.BadRequest(); });
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        var client = new LmStudioClient();
        var tags = await client.TagsAsync(app.Urls.Single(), null, "demo", "synthetic", "books",
            ["dark"], default, admit: () => Task.FromResult(false));
        Assert.Empty(tags);
        Assert.Equal(0, posts);
    }

    [Fact]
    public async Task ModelDiscoveryNeverFollowsRedirectsOrAcceptsAnAgentResponse()
    {
        await using var app = WebApplication.CreateBuilder().Build();
        var redirected = false;
        app.MapGet("/api/v1/models", () => Results.Redirect("/agent"));
        app.MapGet("/agent", () => { redirected = true; return Results.Ok(); });
        app.MapGet("/v1/models", () => new { data = new[] { new { id = "assistant", owned_by = "agent" } } });
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        var client = new LmStudioClient();
        await Assert.ThrowsAsync<HttpRequestException>(() => client.ModelsAsync(app.Urls.Single(), null, default));
        Assert.False(redirected);
        await Assert.ThrowsAsync<JsonException>(() => client.ModelsAsync(app.Urls.Single(), null, default, true));
    }

    private static Guid Seed(DatabaseConnection db, string library, string text, bool locked = false)
    {
        var work = Guid.NewGuid();
        using var c = db.CreateConnection();
        c.Execute("""
            INSERT OR IGNORE INTO metadata_providers(id,name,version) VALUES(@provider,'Wikipedia','1');
            INSERT INTO works(id,media_type) VALUES(@work,'Books');
            INSERT INTO editions(id,work_id) VALUES(@edition,@work);
            INSERT INTO media_assets(id,edition_id,content_hash,file_path_root,library_id,presented_at)
              VALUES(@asset,@edition,@hash,'private-path',@library,'2025-01-01T00:00:00Z');
            INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value,is_user_locked)
              VALUES(@claim,@work,@provider,'description',@text,@locked);
            INSERT INTO canonical_values(entity_id,key,value,last_scored_at,winning_provider_id)
              VALUES(@work,'description',@text,'2025-01-01T00:00:00Z',@provider);
            """, new
        {
            work,
            library,
            text,
            locked,
            provider = WellKnownProviders.Wikipedia,
            edition = Guid.NewGuid(),
            asset = Guid.NewGuid(),
            claim = Guid.NewGuid(),
            hash = work.ToString("N")
        });
        return work;
    }

    private DatabaseConnection CreateRoutingDatabase()
    {
        DapperConfiguration.Configure();
        var db = new DatabaseConnection(Path.Combine(_root, "routing.db"));
        db.InitializeSchema();
        db.RunStartupChecks();
        return db;
    }

    [Fact]
    public async Task BackfillReachesOlderItemsAndRejectsStaleWrites()
    {
        var db = _routingDb;
        var store = new AiRoutingRepository(db);
        for (int i = 0; i < 201; i++)
        {
            Seed(db, "public", "synthetic");
        }

        var first = store.Candidates(store.Current());
        Assert.Equal(200, first.Count);
        await store.AdvanceAsync(store.Current(), first[^1].Work, default);
        var item = Assert.Single(store.Candidates(store.Current()));
        Assert.DoesNotContain(first, x => x.Work == item.Work);
        var id = await ConnectFake(store);
        var r = store.Current();
        var guard = new MoodGuard(r.Generation, id, item.Work, item.Claim, item.Library, item.Description);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            store.ReserveAsync(guard, "pending", "demo", default)));
        Assert.Single(attempts, success => success);
        Assert.False(await new AiRoutingRepository(db).ReserveAsync(guard, "pending", "demo", default));
        Assert.False(await store.SaveAsync(new("default", 1, "none"), null, default));
        Assert.True(await store.SaveAsync(new("default", r.Revision, "none"), null, default));
        Assert.False(await store.ReserveAsync(guard, "stale", "demo", default));
        var result = await new CanonicalValueRepository(db).ReplaceAiFeatureAsync(new(item.Work, "vibe",
            new Dictionary<string, IReadOnlyList<string>> { ["vibe"] = ["dark"] }, new Dictionary<string, string?>(),
            WellKnownProviders.AiProvider, .7, .65, .75, "demo", "1", "pending", guard));
        Assert.Equal(AiFeatureStatus.Protected, result.Status);
        Assert.Empty(await new CanonicalValueArrayRepository(db).GetValuesAsync(item.Work, "vibe"));
    }

    private static async Task<Guid> ConnectFake(AiRoutingRepository store)
    {
        Assert.True(await store.SaveAsync(new("connect", 0, Name: "Local", Origin: "http://localhost:1234", Model: "demo"), null, default));
        var id = Assert.Single((await store.SummaryAsync(false, default)).Services).Id;
        Assert.True(await store.SaveAsync(new("default", 1, id.ToString()), null, default));
        Assert.True(await store.SaveAsync(new("features", 2, "inherit", Approved: true, IncludeExisting: true), null, default));
        return id;
    }

    [Fact]
    public async Task MoodTagsThroughLoopback_PreservesPrivacyAndSurvivesRestart()
    {
        await using var server = WebApplication.CreateBuilder().Build();
        var requests = new List<string>();
        server.MapGet("/api/v1/models", () => new { models = new[] { new { type = "llm", loaded_instances = new[] { new { id = "demo" } } } } });
        server.MapPost("/v1/chat/completions", async (HttpRequest request) =>
        {
            using var body = new StreamReader(request.Body);
            var json = await body.ReadToEndAsync();
            requests.Add(json);
            var tags = json.Contains("explorers", StringComparison.Ordinal) ? new[] { "tense" } : new[] { "dark", "epic" };
            return new { model = "demo", choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(new { tags }) } } } };
        });
        server.Urls.Add("http://127.0.0.1:0");
        await server.StartAsync();
        var origin = server.Urls.Single();
        var db = _routingDb;
        var store = new AiRoutingRepository(db);
        var client = new LmStudioClient();
        var secrets = new NoSecrets();
        var service = new AiRoutingService(store, secrets, client, _switches, _loader);
        var library = Guid.NewGuid().ToString();
        _loader.SaveLibraries(new LibrariesConfiguration { StorageLocations = [new() { Id = "media", Label = "Media", Path = Path.Combine(_root, "library"), AllowWrite = true }], Libraries = [new() { Id = library, Name = "Books", Category = "Books" }] });
        var work = Seed(db, library, "A space adventure");
        Seed(db, library, "private-edit", true);
        Seed(db, "unapproved", "private-library");
        var setup = new AiRoutingChange("check", 0, Name: "Lab", Origin: origin);
        Assert.Equal("demo", Assert.Single((await service.ApplyAsync(setup, default)).Models!));
        Assert.Empty(requests);
        var connected = await service.ApplyAsync(setup with { Operation = "connect", Approved = true, Model = "demo" }, default);
        Assert.True(connected.Success, connected.Message);
        var state = await service.ReadAsync(default);
        Assert.Equal("none", state.LibraryDefault);
        var id = Assert.Single(state.Services).Id.ToString();
        Assert.True((await service.ApplyAsync(new("default", 1, id), default)).Success);
        Assert.False((await service.ApplyAsync(new("features", 2, "inherit"), default)).Success);
        Assert.True((await service.ApplyAsync(new("features", 2, "inherit", Approved: true, IncludeExisting: true), default)).Success);
        ConnectedMoodRunner Runner() => new(new AiRoutingRepository(db), _switches, _loader, new PluginVibeVocabularySource(_services),
            new CanonicalValueRepository(db), client, secrets, new CloudInference(store, new HostedAiClient(), secrets, TimeProvider.System));
        await Runner().RunAsync(default);
        Assert.Single(requests);
        _catalog.SetEnabled(AiFeaturePluginIds.DescriptionInsights, true);
        Assert.False(new PluginAiFeatureSwitches(_services, store).AnyOn);
        var run = await Runner().RunAsync(default);
        Assert.Equal(1, run!.Value.ItemsProcessed);
        await Runner().RunAsync(default);
        Assert.Equal(2, requests.Count);
        Assert.Contains("A space adventure", requests[1]);
        Assert.DoesNotContain("private", requests[1]);
        Assert.DoesNotContain(work.ToString(), requests[1]);
        Assert.Equal(1, Assert.Single((await service.ReadAsync(default)).Services).Completed);
        Assert.Equal(["dark", "epic"], (await new CanonicalValueArrayRepository(db).GetValuesAsync(work, "vibe")).Select(x => x.Value));
        Assert.True(await store.SaveAsync(new("features", 3, id, Approved: true), null, default));
        Assert.True(await store.SaveAsync(new("default", 4, "builtin"), null, default));
        Assert.Equal(id, store.Current().Destination);
        Assert.True(await store.SaveAsync(new("remove", 5, ServiceId: Guid.Parse(id)), null, default));
        Assert.Null(store.Verified(id));
        Assert.Equal(id, store.Current().Destination);
        await Runner().RunAsync(default);
        Assert.Equal(2, requests.Count);
    }
}
