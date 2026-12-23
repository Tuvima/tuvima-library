using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.AI.EngineRoom;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Domain.Enums;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace MediaEngine.Api.Tests;

public sealed partial class AiFeaturePluginTests
{
    private static DraftBinding HostedBinding(CloudCredential key) =>
        new(Destination.Hosted, key.Account, HostedTariff.Get(key.Provider).Model, "hosted-v1", key.Generation,
            16384, key.Provider, key.Owner);

    // A valid v1 ship is only a classification candidate. Only a separately
    // reviewed type and relationship can turn it into a visible crew assignment.
    private static void VerifyFoundation(WorldFixture fixture, DraftChanges changes)
    {
        var account = StoryAccount.From(changes.Scope);
        var proposal = Assert.Single(changes.Rows, x => x.Field == DraftField.Entry);
        var role = Assert.Single(changes.Rows, x => x.Field == DraftField.Role);
        var ship = new GuideEntry(fixture.Ship, account, WorldVocabulary.FromV1(proposal.Kind)!, proposal.Value);
        var officer = new GuideEntry(fixture.Holden, account, new("characters"), "James Holden");
        var reader = new ReaderView(account, changes.Scope.Edition, 0, WorldFixture.Now,
            System.Collections.Frozen.FrozenSet.ToFrozenSet(new[] { officer.Id, ship.Id }));
        var claim = new Assertion(account, new(role.Subject!.Value, Relation.Crew, ship.Id, role.Value),
            [new(role.Evidence.Single(), 1, "Novel register", WorldFixture.Now.AddHours(1))],
            Reviewed: true, SafeIntroduction: true);
        var before = new WorldConnections(new(account, [ship, officer]), reader, [claim]);
        Assert.Empty(before.Links(officer.Id));
        var reviewed = ship with { Class = new("objects", "spacecraft") };
        var after = new WorldConnections(new(account, [reviewed, officer]), reader, [claim]);
        Assert.Equal(Assert.Single(after.Links(officer.Id)).Fact, Assert.Single(after.Links(ship.Id)).Fact);
    }

    [Theory]
    [InlineData("OpenAI", false)]
    [InlineData("OpenAI", true)]
    [InlineData("Claude", false)]
    [InlineData("Claude", true)]
    [InlineData("Gemini", false)]
    [InlineData("Gemini", true)]
    [InlineData("Claude", false, "rate")]
    [InlineData("OpenAI", true, "unauthorized")]
    [InlineData("Gemini", true, "lost")]
    [InlineData("OpenAI", false, "refuse")]
    [InlineData("Claude", true, "revoked")]
    [InlineData("OpenAI", false, "cancel")]
    public async Task WorldDraftHostedUsesExactPayerAndNeverRetries(string provider, bool shared, string mode = "")
    {
        var f = new WorldFixture(shared);
        var store = new AiRoutingRepository(_routingDb);
        var owner = shared ? SharedOwner : f.World.Scope.Profile.ToString();
        var handler = new ProviderSimulation(provider);
        var clock = new PriceClock();
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), clock);
        var id = await SetUpCloud(cloud, provider, owner);
        Assert.True((await cloud.ChangeAsync(owner, new("sample", 2, owner, id, Approved: true), default)).Success);
        handler.Requests.Clear();
        handler.Mode = mode;
        var key = store.CloudKey(owner, id)!;
        var before = await cloud.OverviewAsync(owner, default);
        var request = f.Request(HostedBinding(key), before.Revision, clock.GetUtcNow());
        var runner = new DraftRun(store, clock);
        var preview = Assert.IsType<DraftPreview>(runner.Preview(request));
        Assert.Equal(owner, preview.Quote.Payer);
        Assert.Equal(shared ? DraftFunding.LibraryTask : DraftFunding.PrivateTask, preview.Quote.TaskName);
        Assert.True(preview.Quote.Micros > HostedTariff.Get(provider).Price(32, 5));
        Assert.DoesNotContain(WorldFixture.Marker, JsonSerializer.Serialize(preview.Quote));
        Assert.Null(runner.Preview(request with { World = request.World with { Scope = request.World.Scope with { Shared = !shared } } }));
        Assert.Null(runner.Preview(request with { Approved = null }));
        using var cancellation = new CancellationTokenSource();
        async Task<HostedReply> Send(DraftDelivery delivery, CancellationToken token)
        {
            var response = await client.GenerateAsync(delivery.Prepared!, "simulation", token);
            if (mode == "revoked")
            {
                request = request with { Approved = null };
            }
            if (mode == "cancel")
            {
                await cancellation.CancelAsync();
            }
            return response;
        }

        clock.Expired = true;
        Assert.Null(await runner.ExecuteAsync(preview, () => request, Send, default));
        clock.Expired = false;
        Assert.Null(await runner.ExecuteAsync(preview, () => request with { PayerRevision = before.Revision + 1 }, Send, default));
        Assert.Empty(handler.Requests);
        var original = request;
        var changes = await runner.ExecuteAsync(preview, () => request, Send, cancellation.Token);
        Assert.Equal(mode == "", changes != null);
        if (changes != null)
        {
            VerifyFoundation(f, changes);
            Assert.False(changes.Rows.Last().Supported);
            Assert.Equal(3, changes.Rows.Count(x => x.Supported));
        }
        Assert.Null(await runner.ExecuteAsync(preview, () => original, Send, default));
        // A second worker after a restart still cannot reserve the same attempt.
        var restarted = new DraftRun(new AiRoutingRepository(_routingDb), clock);
        if (restarted.Preview(original) is { } retry)
        {
            Assert.Null(await restarted.ExecuteAsync(retry, () => original, Send, default));
        }
        var body = Assert.Single(handler.Requests);
        Assert.Contains("2048", body);
        Assert.Contains("Canterbury", body);
        foreach (var secret in new[] { WorldFixture.Marker, id, f.Holden.ToString(), f.World.Scope.Profile.ToString(), f.World.Scope.Library.ToString() })
        {
            Assert.DoesNotContain(secret, body);
        }
        var after = await cloud.OverviewAsync(owner, default);
        var activity = Assert.Single(after.Activity, a => a.TaskName == preview.Quote.TaskName);
        Assert.DoesNotContain(WorldFixture.Marker, JsonSerializer.Serialize(after));
        Assert.DoesNotContain("Canterbury", JsonSerializer.Serialize(after));
        Assert.Equal(BackupDataKind.Transient, BackupTableClassification.Find("ai_cloud_charges")!.Kind);
        Assert.Null(store.PersonalResult(owner, activity.Attempt));
        Assert.Equal(2, after.Activity.Count);
        Assert.Empty((await cloud.OverviewAsync(shared ? f.World.Scope.Profile.ToString() : SharedOwner, default)).Activity);
        if (mode is "rate" or "lost" or "unauthorized")
        {
            Assert.Equal("Held", activity.Status);
            Assert.Equal(preview.Quote.Micros / 1000000m, after.Held);
        }
        else
        {
            Assert.Equal(mode == "" ? "Completed" : "Discarded", activity.Status);
            Assert.Equal(HostedTariff.Get(provider).Price(32, 5) / 1000000m, activity.Amount);
        }
    }

    [Fact]
    public async Task WorldDraftLastAllowanceIsAtomicAcrossProfiles()
    {
        var store = new AiRoutingRepository(_routingDb);
        using var client = new HostedAiClient(new ProviderSimulation("OpenAI"));
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var id = await SetUpCloud(cloud, "OpenAI");
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("sample", 2, SharedOwner, id, Approved: true), default)).Success);
        var key = store.CloudKey(SharedOwner, id)!;
        var revision = (await cloud.OverviewAsync(SharedOwner, default)).Revision;
        Assert.True((await cloud.ChangeAsync(SharedOwner, new("limits", revision, SharedOwner, Limits: new(1, 1)), default)).Success);
        var hold = new CloudHold("first", DraftFunding.LibraryTask, "model", "test", 100, 600000, null);
        var grant = new DraftFunding(Guid.NewGuid(), Guid.NewGuid(), true, true, id, key.Generation, revision + 1,
            hold.Id, DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.False(await store.HoldAsync(key, hold, null, default));
        Assert.False(await store.HoldDraftAsync(key, hold, grant with { Administrator = false }, default));
        Assert.False(await store.HoldDraftAsync(key, hold, grant with { Generation = 0 }, default));
        Assert.False(await store.HoldDraftAsync(key, hold, grant with { PayerRevision = revision }, default));
        Task<bool> Reserve(string attempt) => store.HoldDraftAsync(key, hold with { Id = attempt },
            grant with { Profile = Guid.NewGuid(), Attempt = attempt }, default);
        Assert.Single(await Task.WhenAll(Task.Run(() => Reserve("one")), Task.Run(() => Reserve("two"))), ok => ok);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorldDraftLocalOnlyUsesSelectedAdapter(bool builtIn)
    {
        var fixture = new WorldFixture();
        var runner = new DraftRun(new AiRoutingRepository(_routingDb), TimeProvider.System);
        var request = fixture.Request(new(builtIn ? Destination.BuiltIn : Destination.LocalServer, "fixture", "demo",
            builtIn ? "engine" : "unsloth-style", 1, 16384));
        var preview = runner.Preview(request)!;
        Assert.Equal(0, preview.Quote.Micros);
        var posts = 0;
        var payload = "";
        using var room = new EngineRoomHarness();
        room.Text.Handler = (input, _) =>
        {
            payload = input;
            posts++;
            return Task.FromResult(ScriptedTextInference.Success(WorldFixture.Json));
        };
        await using var app = WebApplication.CreateBuilder().Build();
        if (!builtIn)
        {
            app.MapGet("/v1/models", () => new { data = new[] { new { id = "demo", owned_by = "llamacpp" } } });
            app.MapPost("/v1/chat/completions", async (HttpRequest http) =>
            {
                posts++;
                using var reader = new StreamReader(http.Body);
                payload = await reader.ReadToEndAsync();
                return Results.Json(new { model = "demo", choices = new[] { new { finish_reason = "stop", message = new { content = WorldFixture.Json } } } });
            });
            app.Urls.Add("http://127.0.0.1:0");
            await app.StartAsync();
        }
        async Task<HostedReply> Generate(DraftDelivery delivery, CancellationToken ct)
        {
            Assert.Null(delivery.Prepared);
            if (builtIn)
            {
                var result = await room.Room.ExtractJsonAsync<JsonDocument>(AiCaller.Person("world_draft_test"),
                    AiAbility.ExtractStructured, DraftContract.Instruction + delivery.Input.GetRawText(),
                    JsonSerializer.Serialize(DraftContract.Schema), ct: ct);
                using var document = result.Value;
                return new(document!.RootElement.Clone(), 0, 0);
            }
            var value = await new LmStudioClient().GenerateAsync(app.Urls.Single(), null, "demo", true, DraftContract.Instruction,
                delivery.Input, DraftContract.Schema, () => Task.FromResult(true), ct, DraftContract.MaxOutput);
            return new(value, 0, 0);
        }
        var changes = await runner.ExecuteAsync(preview, () => request, Generate, default);
        Assert.NotNull(changes);
        VerifyFoundation(fixture, changes);
        Assert.Contains("Canterbury", payload);
        Assert.DoesNotContain(WorldFixture.Marker, payload);
        Assert.Null(runner.Preview(request));
        Assert.Equal(1, posts);
        Assert.Equal(builtIn ? 1 : 0, room.Text.Calls.Count);
        if (!builtIn)
        {
            await app.StopAsync();
        }
    }
}
