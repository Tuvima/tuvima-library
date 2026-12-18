using System.Text.Json;
using Dapper;
using MediaEngine.AI.Connections;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Plugins.AiFeatures;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Taste;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

public sealed partial class AiFeaturePluginTests
{
    [Fact]
    public async Task UpgradePreservesActiveLocalTasksAndDoesNotGrantNewOnes()
    {
        var store = new AiRoutingRepository(_routingDb);
        await store.InitializeAsync(false);
        Assert.Equal(1, await store.InitializeTasksAsync(true, false, false));
        Assert.Equal(0, await store.InitializeTasksAsync(false, true, true));
        Assert.Equal("builtin", store.TaskRoute("SeriesAlignment").Destination);
        Assert.Equal("none", store.TaskRoute("TasteSummary").Destination);
        Assert.Equal("off", store.TaskRoute("SmartLabeling").Destination);
        var server = await ConnectFakeAfterStartup(store);
        Assert.False(store.TaskRoute("TasteSummary").Authorized);
        Assert.Equal(server, store.TaskRoute("TasteSummary").Destination);
        Assert.Equal("builtin", store.TaskRoute("SeriesAlignment").Destination);
        Assert.False(store.TaskRoute("DescriptionIntelligence").Authorized);
    }

    private static async Task<string> ConnectFakeAfterStartup(AiRoutingRepository store)
    {
        Assert.True(await store.SaveAsync(new("connect", 1, Name: "Test model", Origin: "http://localhost:1234", Model: "test"), null, default));
        var server = Assert.Single((await store.SummaryAsync(false, default)).Services).Id.ToString();
        Assert.True(await store.SaveAsync(new("default", 2, server, Approved: true), null, default));
        return server;
    }

    [Theory]
    [InlineData("DescriptionIntelligence")]
    [InlineData("Contributors")]
    [InlineData("SeriesAlignment")]
    [InlineData("TasteSummary")]
    [InlineData("SmartLabeling")]
    [InlineData("TypeLogic")]
    public async Task TaskGrantsDoNotSurviveARouteChangeOrAllowDuplicateSends(string task)
    {
        var store = new AiRoutingRepository(_routingDb);
        await store.InitializeAsync(false);
        await store.InitializeTasksAsync(false, false, false);
        var id = await ConnectFakeAfterStartup(store);
        var setting = new AiRoutingChange("task", 3, "inherit", TaskId: task, Approved: true);
        if (task is "SmartLabeling" or "TypeLogic")
        {
            Assert.False(await store.SaveAsync(setting, null, default));
            setting = setting with { Library = "books" };
        }
        Assert.True(await store.SaveAsync(setting, null, default));
        var model = store.Verified(id)!;
        var binding = store.TaskRoute(task);
        Assert.True(await store.BeginTaskAsync(binding, model, "first", null, default));
        var restarted = new AiRoutingRepository(_routingDb);
        Assert.False(await restarted.BeginTaskAsync(binding, model, "first", null, default));
        Assert.True(await restarted.SaveAsync(new("task", 4, "off", TaskId: task), null, default));
        Assert.False(await store.CompleteAsync(binding, model.Id, "first", "discard me", null, default));
        Assert.False(await store.BeginTaskAsync(binding, model, "second", null, default));
        Assert.Null(store.Cached("first"));
        Assert.False(store.TaskRoute(task).Authorized);
    }

    [Fact]
    public async Task M5_OnlyApprovedTasksSendAndResultsStayScoped()
    {
        var requests = new List<string>();
        await using var server = WebApplication.CreateBuilder().Build();
        server.MapGet("/api/v1/models", () => new { models = new[] { new { type = "llm", loaded_instances = new[] { new { id = "demo" } } } } });
        server.MapPost("/v1/chat/completions", async (HttpRequest request) =>
        {
            using var body = await JsonDocument.ParseAsync(request.Body);
            var json = body.RootElement;
            var field = json.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema").GetProperty("required")[0].GetString();
            var text = json.GetProperty("messages")[1].GetProperty("content").GetString()!;
            requests.Add(text);
            object answer = field switch
            {
                "themes" => new { themes = new[] { "exploration" }, mood = new[] { "tense" }, content_warnings = Array.Empty<string>(), tldr = "A ship is lost.", setting = "Space", time_period = "Future", audience = "Adult", pace = "Fast" },
                "contributors" => new { contributors = new[] { "Test Writer | author", "Made Up | director" } },
                "position" => new { position = "2.5" },
                "title" => new { title = "Space Story" },
                "mediaType" => new { mediaType = "Audiobooks" },
                "summary" => new { summary = "You enjoy science fiction." },
                _ => throw new InvalidOperationException()
            };
            return Results.Json(new { model = "demo", choices = new[] { new { finish_reason = "stop", message = new { content = JsonSerializer.Serialize(answer) } } } });
        });
        server.Urls.Add("http://127.0.0.1:0");
        await server.StartAsync();
        var origin = server.Urls.Single();
        const string model = "demo";
        const bool direct = false;
        var library = Guid.NewGuid().ToString();
        _loader.SaveLibraries(new LibrariesConfiguration { StorageLocations = [new() { Id = "media", Label = "Media", Path = Path.Combine(_root, "library"), AllowWrite = true }], Libraries = [new() { Id = library, Name = "Books", Category = "Books" }] });
        var store = new AiRoutingRepository(_routingDb);
        var work = Seed(_routingDb, library, "A spaceship disappears near a remote moon in this novel by Test Writer.");
        Seed(_routingDb, library, "private edit", true);
        Seed(_routingDb, "unknown", "private library");
        using var c = _routingDb.CreateConnection();
        foreach (var (field, value) in new[] { ("title", "Abaddon's Gate"), ("series", "The Expanse") })
        {
            var row = new { field, value, work, id = Guid.NewGuid(), provider = WellKnownProviders.Wikidata };
            c.Execute("""
            INSERT OR IGNORE INTO metadata_providers(id,name,version) VALUES(@provider,'Wikidata','1');
            INSERT INTO metadata_claims(id,entity_id,provider_id,claim_key,claim_value) VALUES(@id,@work,@provider,@field,@value);
            INSERT INTO canonical_values(entity_id,key,value,last_scored_at,winning_provider_id) VALUES(@work,@field,@value,'2025-01-01',@provider);
            """, row);
        }
        Assert.True(await store.SaveAsync(new("connect", 0, Name: "QA", Origin: origin, Model: model, Direct: direct), null, default));
        var id = (await store.SummaryAsync(false, default)).Services.Single().Id.ToString();
        Assert.True(await store.SaveAsync(new("default", 1, id), null, default));
        Assert.True(await store.SaveAsync(new("features", 2, "off"), null, default));
        foreach (var task in (await store.SummaryAsync(false, default)).Tasks!)
        {
            var change = new AiRoutingChange("task", store.Current().Revision, task.TaskId == "SeriesAlignment" ? id : "inherit",
                TaskId: task.TaskId, Library: task.TaskId is "SmartLabeling" or "TypeLogic" ? library : null, IncludeExisting: true);
            Assert.False(await store.SaveAsync(change, null, default));
            Assert.True(await store.SaveAsync(change with { Approved = true }, null, default));
        }
        ConnectedTasks Runner() => new(store, _switches, _loader, new CanonicalValueRepository(_routingDb), new LmStudioClient(), new NoSecrets());
        var runner = Runner();
        Assert.Equal(0, await runner.EnrichAsync("DescriptionIntelligence", default));
        foreach (var plugin in AiFeaturePluginIds.All)
        {
            _catalog.SetEnabled(plugin, true);
        }

        Assert.False(_switches.AnyOn);
        foreach (var task in new[] { "DescriptionIntelligence", "Contributors", "SeriesAlignment" })
        {
            Assert.Equal(1, await runner.EnrichAsync(task, default));
        }

        Assert.Equal(0, await Runner().EnrichAsync("DescriptionIntelligence", default));
        Assert.Null(await runner.TitleAsync("unapproved", "private.edit.1080p", default));
        Assert.Null(await runner.TitleAsync(library, "private.name", default));
        var title = await runner.TitleAsync(library, "Space.Story.S02E03.1080p", default);
        Assert.Equal("Space Story", title?.Title);
        Assert.Equal(3, title?.Episode);
        Assert.Equal("Audiobooks", (await runner.TypeAsync(library, "m4b", 18000, 128, true, default))?.Type.ToString());
        var me = new TastePersonDto { ProfileId = Guid.NewGuid().ToString(), Genres = [new("private edit", 2, "added"), new("science fiction", 1, "learned")] };
        Assert.True(await runner.TasteAsync(me, null, default));
        var other = new TastePersonDto { ProfileId = Guid.NewGuid().ToString(), Genres = me.Genres };
        Assert.False(await runner.TasteAsync(other, me.SummaryApproval, default));
        Assert.True(await runner.TasteAsync(me, me.SummaryApproval, default));
        Assert.True(await Runner().TasteAsync(me, null, default));
        Assert.False(string.IsNullOrWhiteSpace(me.Summary));
        Assert.Equal(6, requests.Count);
        Assert.All(requests, request =>
        {
            Assert.DoesNotContain("private", request);
            Assert.DoesNotContain(library, request);
            Assert.DoesNotContain(me.ProfileId, request);
            Assert.DoesNotContain("1080", request);
        });
        Assert.Equal("2.5", c.QuerySingle<string>("SELECT value FROM canonical_values WHERE key='series_position' AND needs_review=1"));
        Assert.Equal("Test Writer | author", c.QuerySingle<string>("SELECT value FROM canonical_value_arrays WHERE key='suggested_contributors'"));
        Assert.Equal(6, (await store.SummaryAsync(true, default)).Tasks!.Sum(t => t.Completed));
        Assert.True(await store.SaveAsync(new("default", store.Current().Revision, "none"), null, default));
        Assert.False(store.TaskRoute("TasteSummary").Authorized);
        Assert.True(store.TaskRoute("SeriesAlignment").Authorized);
        Assert.True(await store.SaveAsync(new("default", store.Current().Revision, id), null, default));
        Assert.False(store.TaskRoute("TasteSummary").Authorized);
    }
}
