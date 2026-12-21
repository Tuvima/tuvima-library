using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Plugins.AiFeatures;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Taste;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AiFeaturePluginTests
{
    private static object TestAnswer(string? field)
    {
        return field switch
        {
            "schemaVersion" => WorldFixture.Result(),
            "reference" => new { reference = "f0" },
            "tag" => new { tag = "tense" },
            "tags" => new { tags = new[] { "dark", "epic" } },
            "themes" => new { themes = new[] { "exploration" }, mood = new[] { "tense" }, content_warnings = Array.Empty<string>(), tldr = "A ship is lost.", setting = "Space", time_period = "Future", audience = "Adult", pace = "Fast" },
            "contributors" => new { contributors = new[] { "Test Writer | author", "Made Up | director" } },
            "position" => new { position = "2.5" },
            "title" => new { title = "Space Story" },
            "mediaType" => new { mediaType = "Audiobooks" },
            "summary" => new { summary = "You enjoy science fiction." },
            _ => throw new InvalidOperationException()
        };
    }

    private sealed class TestVault : ISecretStore
    {
        public string Encrypt(string plaintext) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));
        public string Decrypt(string ciphertext) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ciphertext));
    }
    private sealed class PriceClock : TimeProvider
    {
        public bool Expired { get; set; }
        public override DateTimeOffset GetUtcNow() => HostedTariff.Expires.AddDays(Expired ? 1 : -30);
    }
    private sealed class ProviderSimulation(string provider) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string Mode { get; set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var tariff = HostedTariff.Get(provider);
            var model = tariff.Model;
            Assert.Equal("simulation", provider switch
            {
                "OpenAI" => request.Headers.Authorization!.Parameter,
                "Claude" => request.Headers.GetValues("x-api-key").Single(),
                _ => request.Headers.GetValues("x-goog-api-key").Single()
            });
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal(tariff.BaseUri + "models/" + model, request.RequestUri!.AbsoluteUri);
                return new() { Content = JsonContent.Create(new { id = model, name = "models/" + model, supportedGenerationMethods = new[] { "generateContent" } }) };
            }
            Assert.Equal(tariff.BaseUri + (provider switch { "OpenAI" => "responses", "Claude" => "messages", _ => "models/" + model + ":generateContent" }), request.RequestUri!.AbsoluteUri);
            var body = await request.Content!.ReadAsStringAsync(ct);
            Requests.Add(body);
            Assert.DoesNotContain("simulation", body);
            Assert.DoesNotContain("\"tools\"", body);
            var root = JsonSerializer.Deserialize<JsonElement>(body);
            if (provider == "OpenAI")
            {
                Assert.False(root.GetProperty("store").GetBoolean());
            }

            if (provider != "Gemini")
            {
                Assert.Equal(model, root.GetProperty("model").GetString());
            }

            var schema = provider switch
            {
                "OpenAI" => root.GetProperty("text").GetProperty("format").GetProperty("schema"),
                "Claude" => root.GetProperty("output_config").GetProperty("format").GetProperty("schema"),
                _ => root.GetProperty("generationConfig").GetProperty("responseJsonSchema")
            };
            if (Mode == "unauthorized")
            {
                return new(System.Net.HttpStatusCode.Unauthorized);
            }
            if (Mode == "lost")
            {
                throw new HttpRequestException("simulation");
            }

            if (Mode == "redirect")
            {
                return new(System.Net.HttpStatusCode.TemporaryRedirect);
            }

            if (Mode == "rate")
            {
                return new(System.Net.HttpStatusCode.TooManyRequests) { Content = new StringContent("simulation") };
            }
            if (Mode == "wrong-model")
            {
                model = "unexpected";
            }
            var text = Mode == "refuse" ? "refused" : JsonSerializer.Serialize(TestAnswer(schema.GetProperty("required")[0].GetString()));
            var usage = new { input_tokens = Mode == "overrun" ? 100000 : 32, output_tokens = 5 };
            object result = provider switch
            {
                "OpenAI" => new { model, status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text } } } }, usage },
                "Claude" => new { model, stop_reason = "end_turn", content = new[] { new { type = "text", text } }, usage },
                _ => new { modelVersion = model, candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text } } } } }, usageMetadata = new { promptTokenCount = 32, totalTokenCount = 37 } }
            };
            return new() { Content = JsonContent.Create(result) };
        }
    }
    private const string SharedOwner = AiRoutingRepository.Shared;
    private static async Task<string> SetUpCloud(CloudInference cloud, string provider, string owner = SharedOwner)
    {
        Assert.True((await cloud.ChangeAsync(owner, new("save", 0, owner, Provider: provider, Key: "simulation", Approved: true), default)).Success);
        var state = await cloud.OverviewAsync(owner, default);
        var id = Assert.Single(state.Accounts).Id;
        Assert.DoesNotContain("simulation", JsonSerializer.Serialize(state));
        Assert.False((await cloud.ChangeAsync(owner, new("sample", 1, owner, id, Approved: true), default)).Success);
        Assert.True((await cloud.ChangeAsync(owner, new("limits", 1, owner, Limits: new(5, 10)), default)).Success);
        return id;
    }

    [Theory]
    [InlineData("OpenAI")]
    [InlineData("Claude")]
    [InlineData("Gemini")]
    public async Task CloudAiReusesApprovedTasksOnly(string provider)
    {
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation(provider);
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var id = await SetUpCloud(cloud, provider);
        Assert.Empty(handler.Requests);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("sample", 2, SharedOwner, id, Approved: true), default)).Success);
        Assert.Single(handler.Requests);
        handler.Requests.Clear();
        Assert.True(await store.SaveAsync(new("features", store.Current().Revision, "inherit"), null, default));
        Assert.True(await store.SaveAsync(new("default", store.Current().Revision, id), null, default));
        Assert.True((await store.SummaryAsync(true, default)).MoodNeedsApproval);
        Assert.Empty(handler.Requests);
        await ExerciseTasks(store, handler.Requests, "", "", false, id, cloud);
        var overview = await cloud.OverviewAsync(SharedOwner, default);
        Assert.Equal(7, overview.Activity.Count);
        Assert.Equal(0, overview.Held);
        Assert.True(overview.Today > 0);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("save", 3, SharedOwner, id, provider, "simulation", true), default)).Success);
        Assert.Null(store.Verified(id));
        Assert.False(store.TaskRoute("SeriesAlignment").Authorized);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("disconnect", 4, SharedOwner, id, Approved: true), default)).Success);
        Assert.Null(store.CloudKey(SharedOwner, id));
    }

    [Theory]
    [InlineData("OpenAI")]
    [InlineData("Claude")]
    [InlineData("Gemini")]
    public async Task CloudAiPersonalAndMoodUseSeparatePayers(string provider)
    {
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation(provider);
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var owner = Guid.NewGuid().ToString();
        var shared = await SetUpCloud(cloud, provider);
        var personal = await SetUpCloud(cloud, provider, owner);
        Assert.True((await cloud.ChangeAsync(owner, new("sample", 2, owner, personal, Approved: true), default)).Success);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("sample", 2, SharedOwner, shared, Approved: true), default)).Success);
        Assert.True((await cloud.ChangeAsync(owner, new("personal", 3, owner, personal, Approved: true), default)).Success);
        Assert.Null(store.CloudKey(owner, shared));
        Assert.Null(store.Verified(personal));
        foreach (var plugin in AiFeaturePluginIds.All)
        {
            _catalog.SetEnabled(plugin, true);
        }
        var library = Guid.NewGuid().ToString();
        _loader.SaveLibraries(new LibrariesConfiguration { StorageLocations = [new() { Id = "media", Label = "Media", Path = Path.Combine(_root, "library"), AllowWrite = true }], Libraries = [new() { Id = library, Name = "Books", Category = "Books" }] });
        Seed(_routingDb, library, "A space adventure");
        Seed(_routingDb, library, "private-edit", true);
        Seed(_routingDb, "unapproved", "private-library");
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", 3, SharedOwner, Limits: new(5, 10, BatchSize: 1)), default)).Success);
        Assert.True(await store.SaveAsync(new("features", store.Current().Revision, "inherit"), null, default));
        Assert.True(await store.SaveAsync(new("default", store.Current().Revision, shared, Approved: true, IncludeExisting: true, AcceptCharges: true), null, default));
        var moodBefore = new ConnectedMoodRunner(store, _switches, _loader, new PluginVibeVocabularySource(_services),
            new CanonicalValueRepository(_routingDb), new LmStudioClient(), new NoSecrets(), cloud);
        Assert.Equal(0, (await moodBefore.RunAsync(default))!.Value.ItemsProcessed);
        Assert.Equal(2, handler.Requests.Count);
        var grant = new AiRoutingChange("features", store.Current().Revision, "inherit", Approved: true, IncludeExisting: true);
        Assert.False(await store.SaveAsync(grant, null, default));
        Assert.True(await store.SaveAsync(grant with { AcceptCharges = true }, null, default));
        var mood = new ConnectedMoodRunner(store, _switches, _loader, new PluginVibeVocabularySource(_services),
            new CanonicalValueRepository(_routingDb), new LmStudioClient(), new NoSecrets(), cloud);
        var run = await mood.RunAsync(default);
        Assert.True(run!.Value.ItemsProcessed == 1, $"{run} requests {handler.Requests.Count} activity {JsonSerializer.Serialize((await cloud.OverviewAsync(SharedOwner, default)).Activity)}");
        Seed(_routingDb, library, "Another historical title");
        Assert.Empty(store.Candidates(store.Current()));
        var incoming = Seed(_routingDb, library, "A new arrival");
        using (var c = _routingDb.CreateConnection())
        {
            c.Execute("UPDATE media_assets SET presented_at='2099-01-01' WHERE edition_id IN (SELECT id FROM editions WHERE work_id=@incoming)", new { incoming });
        }
        Assert.Equal(incoming, Assert.Single(store.Candidates(store.Current())).Work);
        Assert.Equal(1, (await mood.RunAsync(default))!.Value.ItemsProcessed);
        await mood.RunAsync(default);
        Assert.Equal(4, handler.Requests.Count);
        Assert.DoesNotContain("private", handler.Requests.Last());
        var runner = new ConnectedTasks(store, _switches, _loader, new CanonicalValueRepository(_routingDb), new LmStudioClient(), new NoSecrets(), cloud);
        var me = new TastePersonDto { ProfileId = owner, Genres = [new("private edit", 2, "added"), new("science fiction", 1, "learned")] };
        Assert.True(await runner.TasteAsync(me, null, default));
        Assert.Contains("Your estimated hold", me.SummaryPreview!);
        Assert.False(await runner.TasteAsync(me, "wrong", default));
        Assert.Equal(4, handler.Requests.Count);
        Assert.True(await runner.TasteAsync(me, me.SummaryApproval, default));
        Assert.True(await runner.TasteAsync(me, null, default));
        Assert.Equal("You enjoy science fiction.", me.Summary);
        Assert.DoesNotContain(owner, handler.Requests.Last());
        Assert.DoesNotContain("private", handler.Requests.Last());
        Assert.Equal(2, (await cloud.OverviewAsync(owner, default)).Activity.Count);
        Assert.Equal(3, (await cloud.OverviewAsync(SharedOwner, default)).Activity.Count);
        Assert.True((await cloud.ChangeAsync(owner, new("disconnect", 4, owner, personal, Approved: true), default)).Success);
        Assert.False(await runner.TasteAsync(me, null, default));
        Assert.Equal(5, handler.Requests.Count);
    }

    [Fact]
    public async Task CloudAiOwnerAndAmbiguousChargesRemainIsolated()
    {
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation("Claude");
        using var client = new HostedAiClient(handler);
        var clock = new PriceClock();
        var cloud = new CloudInference(store, client, new TestVault(), clock);
        var owner = Guid.NewGuid().ToString();
        var id = await SetUpCloud(cloud, "Claude", owner);
        var sample = new CloudCommand("sample", 2, owner, id, Approved: true);
        Assert.Empty((await cloud.OverviewAsync(SharedOwner, default)).Accounts);
        Assert.Empty((await cloud.OverviewAsync(Guid.NewGuid().ToString(), default)).Accounts);
        Assert.False((await cloud.ChangeAsync(SharedOwner, sample, default)).Success);
        Assert.False((await cloud.ChangeAsync(owner, sample with { Approved = false }, default)).Success);
        clock.Expired = true;
        Assert.False((await cloud.ChangeAsync(owner, sample, default)).Success);
        Assert.Empty(handler.Requests);
        clock.Expired = false;
        handler.Mode = "refuse";
        Assert.False((await cloud.ChangeAsync(owner, sample, default)).Success);
        Assert.Equal("Discarded", Assert.Single((await cloud.OverviewAsync(owner, default)).Activity).Status);
        handler.Mode = "lost";
        Assert.False((await cloud.ChangeAsync(owner, sample, default)).Success);
        Assert.Single(handler.Requests);
        var error = await cloud.ChangeAsync(owner, sample with { Revision = 3 }, default);
        Assert.False(error.Success);
        Assert.DoesNotContain("simulation", error.Message);
        var state = await new AiRoutingRepository(_routingDb).CloudAsync(owner, [], default);
        Assert.True(state.Held > 0);
        var held = state.Activity.First();
        var resolve = new CloudCommand("resolve", 4, owner, held.Attempt, Approved: true, Amount: 0);
        Assert.False((await cloud.ChangeAsync(owner, resolve, default)).Success);
        using var c = _routingDb.CreateConnection();
        c.Execute("UPDATE ai_cloud_charges SET started=started-200");
        Assert.True((await cloud.ChangeAsync(owner, resolve, default)).Success);
        Assert.Equal(0, (await cloud.OverviewAsync(owner, default)).Held);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData("OpenAI", "redirect", "Held")]
    [InlineData("Claude", "rate", "Held")]
    [InlineData("Gemini", "wrong-model", "Discarded")]
    public async Task CloudAiNeverReplaysAConfirmedSample(string provider, string mode, string expected)
    {
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation(provider) { Mode = mode };
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var id = await SetUpCloud(cloud, provider);
        var command = new CloudCommand("sample", 2, SharedOwner, id, Approved: true);
        var error = await cloud.ChangeAsync(SharedOwner, command, default);
        Assert.False(error.Success);
        Assert.DoesNotContain("simulation", error.Message);
        var restart = new CloudInference(new AiRoutingRepository(_routingDb), client, new TestVault(), new PriceClock());
        Assert.False((await restart.ChangeAsync(SharedOwner, command, default)).Success);
        Assert.Single(handler.Requests);
        Assert.Null(store.Verified(id));
        Assert.Equal(expected, Assert.Single((await restart.OverviewAsync(SharedOwner, default)).Activity).Status);
    }

    [Theory]
    [InlineData("OpenAI")]
    [InlineData("Claude")]
    [InlineData("Gemini")]
    public async Task SmallRequestsUseTheDisplayedAllowanceAndPauseSurvivesRestart(string provider)
    {
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation(provider);
        using var client = new HostedAiClient(handler);
        CloudInference Restart() => new(new AiRoutingRepository(_routingDb), client, new TestVault(), new PriceClock());
        var cloud = Restart();
        var id = await SetUpCloud(cloud, provider);
        var tariff = HostedTariff.Get(provider);
        var schema = new { type = "object" };
        var shortText = HostedAiClient.Prepare(tariff, "Reply", new { text = "short" }, schema, 128);
        var longText = HostedAiClient.Prepare(tariff, "Reply", new { text = new string('語', 100) }, schema, 128);
        Assert.True(shortText.Micros < longText.Micros);
        Assert.True(longText.Micros < tariff.Ceiling(128));
        Assert.Equal(tariff.Context, tariff.InputAllowance(0));
        Assert.Throws<InvalidOperationException>(() => HostedAiClient.Prepare(tariff, "Reply", new string('x', 35000), schema, 128));
        var model = (await cloud.OverviewAsync(SharedOwner, default)).Models.Single(m => m.Provider == provider);
        Assert.InRange(model.SampleHold, 0.000001m, 0.015m);
        var limits = new CloudLimits(0, model.SampleHold, FollowMonthly: true);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", 2, SharedOwner, Limits: limits), default)).Success);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("pause", 3, SharedOwner), default)).Success);
        cloud = Restart();
        var sample = new CloudCommand("sample", 4, SharedOwner, id, Approved: true);
        Assert.False((await cloud.ChangeAsync(SharedOwner, sample, default)).Success);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("resume", 4, SharedOwner), default)).Success);
        Assert.Equal(limits, (await cloud.OverviewAsync(SharedOwner, default)).Limits);
        Assert.Empty(handler.Requests);
        handler.Mode = "lost";
        Assert.False((await cloud.ChangeAsync(SharedOwner, sample with { Revision = 5 }, default)).Success);
        var held = await Restart().OverviewAsync(SharedOwner, default);
        Assert.Equal(model.SampleHold, held.Held);
        Assert.Equal(model.SampleTokens, held.DayTokens);
        Assert.Equal(held.Held, held.Month);
        Assert.False((await cloud.ChangeAsync(SharedOwner, sample with { Revision = 6 }, default)).Success);
        Assert.Single(handler.Requests);
        Assert.NotNull(store.CloudKey(SharedOwner, id));
    }

    [Fact]
    public async Task PriorDailyLimitAndUnexpectedUsageFailClosed()
    {
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation("OpenAI") { Mode = "overrun" };
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var id = await SetUpCloud(cloud, "OpenAI");
        using var c = _routingDb.CreateConnection();
        c.Execute("""UPDATE ai_cloud_payers SET limits='{"Monthly":1,"Daily":0}'""");
        var sample = new CloudCommand("sample", 2, SharedOwner, id, Approved: true);
        Assert.False((await cloud.ChangeAsync(SharedOwner, sample, default)).Success);
        Assert.Empty(handler.Requests);
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", 2, SharedOwner, Limits: new(1, 1)), default)).Success);
        Assert.False((await cloud.ChangeAsync(SharedOwner, sample with { Revision = 3 }, default)).Success);
        var state = await cloud.OverviewAsync(SharedOwner, default);
        Assert.True(state.Limits.Paused);
        Assert.True(state.Limits.FullContext);
        Assert.Equal(HostedTariff.Get("OpenAI").Ceiling(128) / 1000000m, state.Models.Single(x => x.Provider == "OpenAI").SampleHold);
        Assert.Equal(0.040008m, state.Month);
        Assert.Null(store.Verified(id));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CloudAiReservesTheLastAvailableBudgetOnce()
    {
        var store = new AiRoutingRepository(_routingDb);
        using var client = new HostedAiClient(new ProviderSimulation("OpenAI"));
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var id = await SetUpCloud(cloud, "OpenAI");
        var key = store.CloudKey(SharedOwner, id)!;
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", 2, SharedOwner, Limits: new(1, 1)), default)).Success);
        Task<bool> Hold(string attempt) => store.HoldAsync(key, new(attempt, "Sample", "model", "test", 100, 600000, null), null, default);
        Assert.Single(await Task.WhenAll(Task.Run(() => Hold("a")), Task.Run(() => Hold("b"))), x => x);
        var row = Assert.Single((await cloud.OverviewAsync(SharedOwner, default)).Activity);
        Assert.False(await store.SettleAsync(row.Attempt, 100, 700000, "Completed"));
        Assert.True(await store.SettleAsync(row.Attempt, 50, 10000, "Completed"));
        Assert.False(await Hold(row.Attempt));
        Assert.True(await Hold("c"));
        Assert.False(await store.HoldAsync(key, new("d", "Sample", "model", "test", 5000000, 1, null), 3, default));
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", 3, SharedOwner, Limits: new(5, 10, HourlyRequests: 2)), default)).Success);
        Assert.False(await store.HoldAsync(key, new("e", "Sample", "model", "test", 10, 1, null), 4, default));
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", 4, SharedOwner, Limits: new(5, 10, PerRequest: 0.1m)), default)).Success);
        Assert.False(await store.HoldAsync(key, new("f", "Sample", "model", "test", 10, 110000, null), 5, default));
    }
}
