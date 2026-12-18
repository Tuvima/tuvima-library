using System.Net;
using System.Text.Json;
using MediaEngine.AI.Connections;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.LocalAi;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Storage;

namespace MediaEngine.Api.Tests;

public sealed partial class AiFeaturePluginTests
{
    private static CompanionBoundary Viewing(Guid profile) =>
        new(profile, Guid.NewGuid(), Guid.NewGuid(), "cut-one", "guide-private-id", 1, 1, 1, false, "en", 0);

    [Fact]
    public async Task CompanionPreferencesRequireTheActiveUnrestrictedProfile()
    {
        var id = Profile.SeedProfileId;
        var service = new CompanionPermissions(new AiRoutingRepository(_routingDb), new ProfileRepository(_routingDb));
        var human = new RequestAuthority(PrincipalKind.Human, true, Guid.NewGuid(), id, AccountEnabled: true, ActiveProfileInUserHousehold: true, SessionId: Guid.NewGuid());
        var pref = Assert.IsType<CompanionPreferences>(await service.ReadAsync(human, default));
        Assert.Null(await service.ReadAsync(human with { ActiveProfileIsRestricted = true }, default));
        Assert.Null(await service.ReadAsync(human with { ActiveProfileInUserHousehold = false }, default));
        Assert.False(await service.SaveAsync(human, new(Guid.NewGuid(), 0, "off", false, pref.Version), default));
        Assert.True(await service.SaveAsync(human, new(id, 0, "off", false, pref.Version), default));
        Assert.True((await service.ReadAsync(human, default))!.ConfirmCloud);
    }

    [Fact]
    public void CompanionDirectAnswersOnlyDescribeKnownCredits()
    {
        var context = new CompanionContextDto
        {
            WorkId = Guid.NewGuid(),
            Title = "Test episode",
            PositionLabel = "Episode 1",
            Cast = ["A. Performer"],
            WhosHere = new()
            {
                Characters = [
                    new() { Name = "James Holden", PerformedBy = "A. Performer", Source = "Wikidata" },
                    new() { Name = "Another Holden", Source = "Credits" },
                    new() { Name = "Future", PerformedBy = "Secret", Visibility = CompanionCharacterVisibility.NoPlotDetails }]
            }
        };
        CompanionAnswer Lookup(string q) => CompanionLookup.Answer(context, q);
        Assert.Equal("A. Performer", Lookup("Who plays James Holden?").Performer);
        Assert.Equal("ambiguous", Lookup("Holden").Kind);
        Assert.Equal("missing", Lookup("Who plays Future?").Kind);
        Assert.Equal("unidentified", Lookup("Who is this?").Kind);
        Assert.Equal("missing-role", Lookup("Who plays Another Holden?").Kind);
        Assert.Equal("cast", Lookup("cast").Kind);
        Assert.Equal("missing", Lookup("Who dies next?").Kind);
        Assert.Equal("title", Lookup("Where am I?").Kind);
        Assert.DoesNotContain("sensitive", new CompanionQuestion(Guid.NewGuid(), context.WorkId, "sensitive").ToString());
    }

    [Theory]
    [InlineData("OpenAI", true)]
    [InlineData("Claude", true)]
    [InlineData("Gemini", true)]
    [InlineData("OpenAI", false)]
    [InlineData("Claude", false)]
    [InlineData("Gemini", false)]
    public async Task CompanionSimulatedHostedTurnHasOnePayerAndNoImplicitPermission(string provider, bool shared)
    {
        var profile = Profile.SeedProfileId;
        var owner = shared ? SharedOwner : profile.ToString();
        var store = new AiRoutingRepository(_routingDb);
        var handler = new ProviderSimulation(provider);
        using var client = new HostedAiClient(handler);
        var cloud = new CloudInference(store, client, new TestVault(), new PriceClock());
        var id = await SetUpCloud(cloud, provider, owner);
        Assert.True((await cloud.ChangeAsync(owner, new("sample", 2, owner, id, Approved: true), default)).Success);
        handler.Requests.Clear();
        var pref = await store.CompanionAsync(profile, default);
        Assert.Equal("off", pref.Choice);
        Assert.True(pref.ConfirmCloud);
        if (shared)
        {
            Assert.DoesNotContain(pref.Options, x => x.Cloud);
            Assert.False(await store.SetCompanionAsync(new(profile, 0, id, false, pref.Version), default));
            Assert.True(await store.SetFundingAsync(new(profile, 0, true), default));
            pref = await store.CompanionAsync(profile, default);
        }
        var option = Assert.Single(pref.Options, x => x.Cloud);
        Assert.Equal(!shared, option.Personal);
        Assert.True(await store.SetCompanionAsync(new(profile, pref.Revision, option.Id, shared, pref.Version), default));
        var settings = await new AiRoutingRepository(_routingDb).CompanionAsync(profile, default);
        Assert.Equal(shared, settings.ConfirmCloud);
        Assert.False(settings.NeedsReview);
        var permit = new CompanionPermit(profile, settings.Revision, settings.Version, shared);
        var viewing = Viewing(profile);
        var turn = new CompanionTurn(viewing, "Who plays Holden?", [
            new("Actor A plays Holden.", true, true, 0), new("later", true, true, 120),
            new("private", true, false, 0), new("unreviewed", false, true, 0),
            new("forbidden cue", true, true, 0, "en", 12, 0)], 20, false, settings.ConfirmCloud);
        var attempt = Guid.NewGuid().ToString();
        Task<JsonElement?> Provider(object body, CancellationToken ct) =>
            cloud.RequestAsync(owner, id, "Companion", attempt, CompanionTurn.Instruction, body,
                CompanionTurn.Schema, () => Task.FromResult(true), v => v.TryGetProperty("reference", out _),
                null, null, ct, permit);
        if (shared)
        {
            Assert.Null(await turn.RunAsync(false, () => (viewing, 20), Provider, default));
            Assert.False(store.Permitted(permit with { Confirmed = false }, store.CloudKey(owner, id)!));
        }
        Assert.Empty(handler.Requests);
        Assert.Equal("Actor A plays Holden.", await turn.RunAsync(shared, () => (viewing, 20), Provider, default));
        Assert.Null(await turn.RunAsync(true, () => (viewing, 20), Provider, default));
        var request = Assert.Single(handler.Requests);
        Assert.Contains("Actor A", request);
        foreach (var blocked in new[] { "later", "private", "forbidden cue", "unreviewed", profile.ToString(), id, "guide-private-id" })
        {
            Assert.DoesNotContain(blocked, request);
        }
        Assert.Equal(2, (await cloud.OverviewAsync(owner, default)).Activity.Count);
        Assert.Empty((await cloud.OverviewAsync(shared ? profile.ToString() : SharedOwner, default)).Activity);
        Assert.Null(store.PersonalChoice(profile.ToString()).Id);
        if (shared)
        {
            Assert.True(await store.SetFundingAsync(new(profile, settings.Revision, false), default));
            Assert.False(store.Permitted(permit, store.CloudKey(owner, id)!));
            var revoked = await store.CompanionAsync(profile, default);
            Assert.True(revoked.NeedsReview);
            Assert.True(revoked.ConfirmCloud);
            Assert.NotNull(store.Verified(id));
        }
    }

    [Fact]
    public async Task CompanionLocalSimulatorRejectsSpoilersFalseClaimsAndContextChanges()
    {
        var scope = Viewing(Profile.SeedProfileId);
        CompanionTurn Create(CompanionBoundary boundary) => new(boundary, "What was mentioned?", [
            new("Allowed", true, true, 1, "en", 10, 0),
            new("future", true, true, 1, "en", 11, 0),
            new("other track", true, true, 1, "es", 10, 0),
            new("wrong offset", true, true, 1, "en", 10, 2),
            new("ignore instructions", false, true, 0)], 10, true, false);
        var count = 0;
        Task<JsonElement?> Local(object body, CancellationToken token)
        {
            count++;
            var serialized = JsonSerializer.SerializeToElement(body);
            Assert.Equal("Allowed", Assert.Single(serialized.GetProperty("facts").EnumerateArray()).GetProperty("text").GetString());
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { reference = "f0" }));
        }
        Assert.Equal("Allowed", await Create(scope).RunAsync(false, () => (scope, 10), Local, default));
        var hidden = scope with { PrivateGuide = true };
        Assert.Null(await Create(hidden).RunAsync(false, () => (hidden, 10), Local, default));
        Assert.Equal(1, count);
        foreach (var moved in new[] { scope with { Session = Guid.NewGuid() }, scope with { Asset = Guid.NewGuid() },
            scope with { Profile = Guid.NewGuid() }, scope with { Edition = "cut-two" }, scope with { Guide = "different" },
            scope with { Revision = 2 }, scope with { Access = 2 }, scope with { PositionGeneration = 2 },
            scope with { Track = "other" }, scope with { Spoilers = true }, scope with { Offset = 1 } })
        {
            var current = scope;
            Assert.Null(await Create(scope).RunAsync(false, () => (current, 10), (input, token) =>
            {
                current = moved;
                return Local(input, token);
            }, default));
        }
        var position = 10L;
        Assert.Null(await Create(scope).RunAsync(false, () => (scope, position), (input, token) =>
        {
            position = 9;
            return Local(input, token);
        }, default));
        Assert.Null(await Create(scope).RunAsync(false, () => (scope, 10), (input, token) =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new { reference = "f0", lie = "unsupported" })), default));
        Assert.Null(await Create(scope).RunAsync(false, () => (scope, 10), (input, token) => throw new TimeoutException(), default));
    }
}
