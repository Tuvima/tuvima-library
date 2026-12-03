using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Models;
using MediaEngine.Storage;
using Tuvima.Wikidata;

namespace MediaEngine.Api.Tests;

/// <summary>
/// Pins what the metadata Engine actions answer and write today (health pass WP19, decision D2: a move changes nothing). Each test runs
/// a real route handler over a real temp data store, so it holds wherever the handler's logic lives. Written before the logic moved
/// out of <c>MetadataEndpoints.cs</c> and unchanged after.
/// </summary>
public sealed class MetadataEndpointCharacterizationTests : IDisposable
{
    private const string Prefix = MetadataEndpointHost.MetadataPrefix;
    private readonly MetadataEndpointHost _host = new();

    public void Dispose() => _host.Dispose();

    // ---- PATCH /metadata/lock-claim -------------------------------------------------------------------------------------------

    [Fact]
    public async Task LockClaim_RefusesAnEmptyClaimKey_WithThePlainReason()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("PATCH", $"{Prefix}/lock-claim", json: new { entity_id = workId, claim_key = " ", chosen_value = "5" });

        Assert.Equal(400, response.Status);
        Assert.Equal("claim_key must not be empty.", response.Detail);
        Assert.Empty(_host.Published.Messages);
    }

    [Fact]
    public async Task LockClaim_RefusesAnEmptyChosenValue_WithThePlainReason()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("PATCH", $"{Prefix}/lock-claim", json: new { entity_id = workId, claim_key = "rating", chosen_value = "" });

        Assert.Equal(400, response.Status);
        Assert.Equal("chosen_value must not be empty.", response.Detail);
    }

    [Fact]
    public async Task LockClaim_RefusesAFieldTheUserMayNotLock_NamingTheOnesTheyMay()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("PATCH", $"{Prefix}/lock-claim", json: new { entity_id = workId, claim_key = "title", chosen_value = "Other" });

        Assert.Equal(400, response.Status);
        Assert.Equal(
            "Field 'title' cannot be user-locked. " +
            $"Only these fields accept user locks: {MetadataFieldConstants.Rating}, {MetadataFieldConstants.MediaTypeField}, {MetadataFieldConstants.CustomTags}. " +
            "Structured metadata (title, author, year, etc.) is resolved by the provider hierarchy.",
            response.Detail);
        using var connection = _host.Database.CreateConnection();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM metadata_claims WHERE is_user_locked = 1;"));
    }

    [Fact]
    public async Task LockClaim_AnswersNotFound_WhenTheResourceCheckRefusesTheEntity()
    {
        var (workId, _) = _host.AddBook();
        _host.Evaluator.Allow = false;

        var response = await _host.SendAsync("PATCH", $"{Prefix}/lock-claim", json: new { entity_id = workId, claim_key = "rating", chosen_value = "5" });

        Assert.Equal(404, response.Status);
        Assert.Equal("Metadata entity was not found.", response.Detail);
        Assert.Empty(_host.Published.Messages);
    }

    [Fact]
    public async Task LockClaim_SavesAUserLockedClaimAndTheCanonicalValue_ThenAnnouncesIt()
    {
        var (workId, _) = _host.AddBook();

        var response = await _host.SendAsync("PATCH", $"{Prefix}/lock-claim", json: new { entity_id = workId, claim_key = "rating", chosen_value = "4" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal(workId, body.RootElement.GetProperty("entity_id").GetGuid());
        Assert.Equal("rating", body.RootElement.GetProperty("claim_key").GetString());
        Assert.Equal("4", body.RootElement.GetProperty("chosen_value").GetString());
        using var connection = _host.Database.CreateConnection();
        var claim = connection.QuerySingle<(string Key, string Value, int Locked)>(
            "SELECT claim_key, claim_value, is_user_locked FROM metadata_claims WHERE entity_id = @workId AND provider_id = @provider;",
            new { workId, provider = WellKnownProviders.UserManual });
        Assert.Equal(("rating", "4", 1), claim);
        var canonical = connection.QuerySingle<(string Value, int Conflicted)>(
            "SELECT value, is_conflicted FROM canonical_values WHERE entity_id = @workId AND key = 'rating';", new { workId });
        Assert.Equal(("4", 0), canonical);
        var published = Assert.Single(_host.Published.Messages);
        Assert.Equal("MetadataHarvested", published.Name);
    }

    // ---- POST /metadata/hydrate/{entityId} ------------------------------------------------------------------------------------

    [Fact]
    public async Task Hydrate_RunsTheUniversePassWithTheKnownValuesAsHints_AndReportsWhatWasAdded()
    {
        var (workId, _) = _host.AddBook();
        _host.World.Canonical(workId, "title", "Dune");
        _host.Hydration.Result = () => new HydrationResult { Stage1ClaimsAdded = 3, Stage2ClaimsAdded = 4, WikidataQid = "Q190192", NeedsReview = true, ReviewItemId = null };

        var response = await _host.SendAsync("POST", $"{Prefix}/hydrate/{{entityId:guid}}", new { entityId = workId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var root = body.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.Equal("Q190192", root.GetProperty("wikidata_qid").GetString());
        Assert.Equal(7, root.GetProperty("claims_added").GetInt32());
        Assert.Equal(3, root.GetProperty("stage1_claims").GetInt32());
        Assert.Equal(4, root.GetProperty("stage2_claims").GetInt32());
        Assert.True(root.GetProperty("needs_review").GetBoolean());
        Assert.Equal("Hydrated 7 claims across 2 stages (QID: Q190192) — needs review.", root.GetProperty("message").GetString());
        var request = Assert.IsType<HarvestRequest>(_host.Hydration.Request);
        Assert.Equal(workId, request.EntityId);
        Assert.Equal(EntityType.MediaAsset, request.EntityType);
        Assert.Equal(MediaType.Unknown, request.MediaType);
        Assert.Equal(HydrationPass.Universe, request.Pass);
        Assert.Equal("Dune", request.Hints["TITLE"]);
    }

    [Fact]
    public async Task Hydrate_AnswersOkWithTheFailureMessage_WhenThePipelineThrows()
    {
        var (workId, _) = _host.AddBook();
        _host.Hydration.Result = () => throw new InvalidOperationException("boom");

        var response = await _host.SendAsync("POST", $"{Prefix}/hydrate/{{entityId:guid}}", new { entityId = workId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.False(body.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("Hydration pipeline failed: boom", body.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Hydrate_ClosesTheMessageWithAFullStop_WhenNothingNeedsReview()
    {
        var (workId, _) = _host.AddBook();
        _host.Hydration.Result = () => new HydrationResult { Stage1ClaimsAdded = 1 };

        var response = await _host.SendAsync("POST", $"{Prefix}/hydrate/{{entityId:guid}}", new { entityId = workId });

        using var body = response.Json();
        Assert.Equal("Hydrated 1 claims across 2 stages.", body.RootElement.GetProperty("message").GetString());
    }

    // ---- POST /metadata/search ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("", "dune", 400, "provider_name is required.")]
    [InlineData("apple_books", " ", 400, "query is required.")]
    [InlineData("missing", "dune", 404, "Provider 'missing' not found.")]
    public async Task Search_RefusesAnIncompleteOrUnknownRequest_WithThePlainReason(string provider, string query, int status, string detail)
    {
        _host.Providers.Add(new MetadataEndpointHost.StubProvider("apple_books"));

        var response = await _host.SendAsync("POST", $"{Prefix}/search", json: new { provider_name = provider, query });

        Assert.Equal(status, response.Status);
        Assert.Equal(detail, response.Detail);
    }

    [Fact]
    public async Task Search_SendsTelevisionOnlyToTheTvdb()
    {
        _host.Providers.Add(new MetadataEndpointHost.StubProvider("apple_books"));

        var response = await _host.SendAsync("POST", $"{Prefix}/search", json: new { provider_name = "apple_books", query = "Dune", media_type = "TV" });

        Assert.Equal(400, response.Status);
        Assert.Equal("Television metadata search uses TheTVDB.", response.Detail);
    }

    [Fact]
    public async Task Search_AsksTheNamedProviderWithTheQueryAsTitle_ClampsTheLimit_AndMapsTheResults()
    {
        var provider = new MetadataEndpointHost.StubProvider("apple_books")
        {
            Results = (_, _) => [new SearchResultItem("Dune", "Frank Herbert", "Sand", "1965", "https://img/dune.jpg", "id-1", 0.9, "apple_books")],
        };
        _host.Providers.Add(provider);

        var response = await _host.SendAsync("POST", $"{Prefix}/search", json: new { provider_name = "APPLE_BOOKS", query = "Dune", media_type = "books", limit = 500 });

        Assert.Equal(200, response.Status);
        var (lookup, limit) = Assert.Single(provider.Searches);
        Assert.Equal(50, limit);
        Assert.Equal("Dune", lookup.Title);
        Assert.Equal(MediaType.Books, lookup.MediaType);
        Assert.Equal(EntityType.MediaAsset, lookup.EntityType);
        Assert.Equal(Guid.Empty, lookup.EntityId);
        Assert.Equal(string.Empty, lookup.BaseUrl);
        using var body = response.Json();
        Assert.Equal("APPLE_BOOKS", body.RootElement.GetProperty("provider_name").GetString());
        Assert.Equal("Dune", body.RootElement.GetProperty("query").GetString());
        var item = Assert.Single(body.RootElement.GetProperty("results").EnumerateArray());
        Assert.Equal("Frank Herbert", item.GetProperty("author").GetString());
        Assert.Equal("id-1", item.GetProperty("provider_item_id").GetString());
        Assert.Equal(0.9, item.GetProperty("confidence").GetDouble());
        Assert.Equal("https://img/dune.jpg", item.GetProperty("thumbnail_url").GetString());
    }

    [Fact]
    public async Task Search_TreatsAnUnknownMediaTypeAsUnknown_AndRaisesALimitBelowOne()
    {
        var provider = new MetadataEndpointHost.StubProvider("apple_books");
        _host.Providers.Add(provider);

        await _host.SendAsync("POST", $"{Prefix}/search", json: new { provider_name = "apple_books", query = "Dune", media_type = "nonsense", limit = 0 });

        var (lookup, limit) = Assert.Single(provider.Searches);
        Assert.Equal(MediaType.Unknown, lookup.MediaType);
        Assert.Equal(1, limit);
    }

    // ---- POST /metadata/search-all --------------------------------------------------------------------------------------------

    [Fact]
    public async Task SearchAll_RefusesAnEmptyQuery()
    {
        var response = await _host.SendAsync("POST", $"{Prefix}/search-all", json: new { query = "" });

        Assert.Equal(400, response.Status);
        Assert.Equal("query is required.", response.Detail);
    }

    [Fact]
    public async Task SearchAll_AsksEveryEligibleProvider_AndReportsFailuresAndTimeoutsBesideTheResults()
    {
        var good = new MetadataEndpointHost.StubProvider("good")
        {
            Results = (_, _) => [new SearchResultItem("Dune", "Frank Herbert", "Sand", "1965", "https://img/d.jpg", "g1", 0.8, "good", "work", new Dictionary<string, string> { ["isbn"] = "123", ["blank"] = " " })],
        };
        var failing = new MetadataEndpointHost.StubProvider("failing") { Results = (_, _) => throw new InvalidOperationException("provider down") };
        var slow = new MetadataEndpointHost.StubProvider("slow") { Results = (_, _) => throw new OperationCanceledException() };
        var excluded = new MetadataEndpointHost.StubProvider("excluded") { Handles = _ => false };
        _host.Providers.AddRange([good, failing, slow, excluded]);

        var response = await _host.SendAsync("POST", $"{Prefix}/search-all", json: new { query = "Dune", media_type = "Books", max_results_per_provider = 99 });

        Assert.Equal(200, response.Status);
        Assert.Equal(25, Assert.Single(good.Searches).Limit);
        Assert.Empty(excluded.Searches);
        using var body = response.Json();
        var root = body.RootElement;
        Assert.Equal(3, root.GetProperty("total_providers").GetInt32());
        Assert.Equal(1, root.GetProperty("responded_providers").GetInt32());
        var results = root.GetProperty("results").EnumerateArray().ToDictionary(item => item.GetProperty("provider_name").GetString()!);
        Assert.Equal("provider down", results["failing"].GetProperty("error").GetString());
        Assert.Equal("Timeout (10s)", results["slow"].GetProperty("error").GetString());
        var item = Assert.Single(results["good"].GetProperty("items").EnumerateArray());
        Assert.Equal("work", item.GetProperty("result_type").GetString());
        var raw = item.GetProperty("raw_fields");
        Assert.Equal("Dune", raw.GetProperty(MetadataFieldConstants.Title).GetString());
        Assert.Equal("Frank Herbert", raw.GetProperty(MetadataFieldConstants.Author).GetString());
        Assert.Equal("Sand", raw.GetProperty(MetadataFieldConstants.Description).GetString());
        Assert.Equal("1965", raw.GetProperty(MetadataFieldConstants.Year).GetString());
        Assert.Equal("https://img/d.jpg", raw.GetProperty(MetadataFieldConstants.Cover).GetString());
        Assert.Equal("g1", raw.GetProperty("provider_item_id").GetString());
        Assert.Equal("123", raw.GetProperty("isbn").GetString());
        Assert.False(raw.TryGetProperty("blank", out _));
    }

    [Fact]
    public async Task SearchAll_KeepsTelevisionToTheTvdb_AndNarrowsToTheNamedProvider()
    {
        var tvdb = new MetadataEndpointHost.StubProvider("tvdb");
        var other = new MetadataEndpointHost.StubProvider("tmdb");
        _host.Providers.AddRange([tvdb, other]);

        await _host.SendAsync("POST", $"{Prefix}/search-all", json: new { query = "Show", media_type = "TV" });
        await _host.SendAsync("POST", $"{Prefix}/search-all", json: new { query = "Film", media_type = "Movies", provider_id = "TMDB" });
        await _host.SendAsync("POST", $"{Prefix}/search-all", json: new { query = "Film", media_type = "Movies", provider_id = other.ProviderId.ToString() });

        Assert.Equal(["Show"], tvdb.Searches.Select(search => search.Request.Title));
        Assert.Equal(["Film", "Film"], other.Searches.Select(search => search.Request.Title));
    }

    // ---- GET/PUT /metadata/{entityId}/search-cache ----------------------------------------------------------------------------

    [Fact]
    public async Task SearchCache_StoresTheResultsAndGivesThemBack_AndRefusesAnEmptyBody()
    {
        var (workId, _) = _host.AddBook();
        var route = new { entityId = workId };
        var pattern = $"{Prefix}/{{entityId:guid}}/search-cache";

        var missing = await _host.SendAsync("GET", pattern, route);
        var empty = await _host.SendAsync("PUT", pattern, route, json: new { resultsJson = "" });
        var saved = await _host.SendAsync("PUT", pattern, route, json: new { resultsJson = "[1,2]" });
        var read = await _host.SendAsync("GET", pattern, route);

        Assert.Equal(404, missing.Status);
        Assert.Equal($"No cached search results found for entity {workId}.", missing.Detail);
        Assert.Equal(400, empty.Status);
        Assert.Equal("results_json is required", empty.Detail);
        Assert.Equal(204, saved.Status);
        Assert.Equal(200, read.Status);
        using var body = read.Json();
        Assert.Equal("[1,2]", body.RootElement.GetProperty("results_json").GetString());
    }

    // ---- GET /metadata/canonical/{entityId} -----------------------------------------------------------------------------------

    [Fact]
    public async Task CanonicalValues_AnswerNotFound_WhenNothingIsStoredForTheEntity()
    {
        var (_, assetId) = _host.AddBook();

        var response = await _host.SendAsync("GET", $"{Prefix}/canonical/{{entityId:guid}}", new { entityId = assetId });

        Assert.Equal(404, response.Status);
        Assert.Equal($"No canonical values found for entity {assetId}.", response.Detail);
    }

    [Fact]
    public async Task CanonicalValues_ShowEachFieldsWinner_ItsLock_AndWhetherClaimsDisagree()
    {
        var (_, assetId) = _host.AddBook();
        var apple = new MetadataEndpointHost.StubProvider("apple_books");
        _host.Providers.Add(apple);
        var other = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await new CanonicalValueRepository(_host.Database).UpsertBatchAsync(
        [
            new CanonicalValue { EntityId = assetId, Key = "title", Value = "Dune", LastScoredAt = now },
            new CanonicalValue { EntityId = assetId, Key = "rating", Value = "5", LastScoredAt = now },
        ]);
        using (var connection = _host.Database.CreateConnection())
        {
            connection.Execute("INSERT OR IGNORE INTO metadata_providers (id, name, version) VALUES (@id, 'other', '1');", new { id = other });
            connection.Execute("INSERT OR IGNORE INTO metadata_providers (id, name, version) VALUES (@id, 'apple_books', '1');", new { id = apple.ProviderId });
        }

        await new MetadataClaimRepository(_host.Database).InsertBatchAsync(
        [
            Claim(assetId, apple.ProviderId, "title", "Dune", 0.9, false),
            Claim(assetId, other, "title", "Dune Messiah", 0.7, false),
            Claim(assetId, other, "rating", "5", 1.0, true),
        ]);

        var response = await _host.SendAsync("GET", $"{Prefix}/canonical/{{entityId:guid}}", new { entityId = assetId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var fields = body.RootElement.EnumerateArray().ToDictionary(item => item.GetProperty("key").GetString()!);
        var title = fields["title"];
        Assert.Equal("Dune", title.GetProperty("value").GetString());
        Assert.Equal("apple_books", title.GetProperty("provider_name").GetString());
        Assert.Equal(0.9, title.GetProperty("confidence").GetDouble());
        Assert.True(title.GetProperty("is_conflicted").GetBoolean());
        Assert.False(title.GetProperty("is_user_locked").GetBoolean());
        var rating = fields["rating"];
        Assert.True(rating.GetProperty("is_user_locked").GetBoolean());
        Assert.False(rating.GetProperty("is_conflicted").GetBoolean());
        Assert.Equal(other.ToString(), rating.GetProperty("provider_name").GetString(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1.0, rating.GetProperty("confidence").GetDouble());
    }

    [Fact]
    public async Task CanonicalValues_FallBackToTheFirstFileOfAWork_WhenAskedByTheWorkId()
    {
        var (workId, assetId) = _host.AddBook();
        await new CanonicalValueRepository(_host.Database).UpsertBatchAsync(
            [new CanonicalValue { EntityId = assetId, Key = "title", Value = "Dune", LastScoredAt = DateTimeOffset.UtcNow }]);

        var response = await _host.SendAsync("GET", $"{Prefix}/canonical/{{entityId:guid}}", new { entityId = workId });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        var field = Assert.Single(body.RootElement.EnumerateArray());
        Assert.Equal("title", field.GetProperty("key").GetString());
        Assert.True(field.GetProperty("provider_name").ValueKind == JsonValueKind.Null);
        Assert.Equal(0.0, field.GetProperty("confidence").GetDouble());
    }

    // ---- GET /metadata/{qid}/aliases ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("12345")]
    [InlineData("X1")]
    public async Task Aliases_RefuseAnIdThatIsNotAWikidataQid(string qid)
    {
        var response = await _host.SendAsync("GET", $"{Prefix}/{{qid}}/aliases", new { qid });

        Assert.Equal(400, response.Status);
        Assert.Equal("qid must be a valid Wikidata QID starting with 'Q'.", response.Detail);
    }

    [Fact]
    public async Task Aliases_AnswerAnEmptyListWithNoLabel_WhenWikidataCannotBeReached()
    {
        var response = await _host.SendAsync("GET", $"{Prefix}/{{qid}}/aliases", new { qid = "Q1" });

        Assert.Equal(200, response.Status);
        using var body = response.Json();
        Assert.Equal("Q1", body.RootElement.GetProperty("qid").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("label").ValueKind);
        Assert.Empty(body.RootElement.GetProperty("aliases").EnumerateArray());
    }

    [Fact]
    public async Task Aliases_ReturnTheLabelAndAliasesOfTheEntity()
    {
        _host.Reconciler = Wikidata(new Dictionary<string, FakeEntity> { ["Q1"] = new("Dune", ["Dune novel", "Duna"], null) });

        var response = await _host.SendAsync("GET", $"{Prefix}/{{qid}}/aliases", new { qid = "Q1" });

        using var body = response.Json();
        Assert.Equal("Dune", body.RootElement.GetProperty("label").GetString());
        Assert.Equal(["Dune novel", "Duna"], body.RootElement.GetProperty("aliases").EnumerateArray().Select(alias => alias.GetString()));
    }

    [Fact]
    public async Task Aliases_OfAnEdition_AreTheAliasesOfItsWork()
    {
        _host.Reconciler = Wikidata(new Dictionary<string, FakeEntity>
        {
            ["Q1"] = new("Dune (audiobook)", [], "Q2"),
            ["Q2"] = new("Dune", ["Dune novel"], null),
        });

        var response = await _host.SendAsync("GET", $"{Prefix}/{{qid}}/aliases", new { qid = "Q1" });

        using var body = response.Json();
        Assert.Equal("Q1", body.RootElement.GetProperty("qid").GetString());
        Assert.Equal("Dune", body.RootElement.GetProperty("label").GetString());
        Assert.Equal(["Dune novel"], body.RootElement.GetProperty("aliases").EnumerateArray().Select(alias => alias.GetString()));
    }

    [Fact]
    public async Task Aliases_AnswerAnEmptyList_WhenTheEntityIsUnknownOrWikidataFails()
    {
        _host.Reconciler = Wikidata(new Dictionary<string, FakeEntity>());
        var unknown = await _host.SendAsync("GET", $"{Prefix}/{{qid}}/aliases", new { qid = "Q404" });
        _host.Reconciler = new WikidataReconciler(
            new HttpClient(new FailingHandler()), new WikidataReconcilerOptions { UserAgent = "Tuvima-Tests/1.0", MaxLag = 0, MaxRetries = 0 });

        var failing = await _host.SendAsync("GET", $"{Prefix}/{{qid}}/aliases", new { qid = "Q1" });

        foreach (var response in new[] { unknown, failing })
        {
            Assert.Equal(200, response.Status);
            using var body = response.Json();
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("label").ValueKind);
            Assert.Empty(body.RootElement.GetProperty("aliases").EnumerateArray());
        }
    }

    private static MetadataClaim Claim(Guid entityId, Guid providerId, string key, string value, double confidence, bool locked) => new()
    {
        Id = Guid.NewGuid(),
        EntityId = entityId,
        ProviderId = providerId,
        ClaimKey = key,
        ClaimValue = value,
        Confidence = confidence,
        ClaimedAt = DateTimeOffset.UtcNow,
        IsUserLocked = locked,
    };

    private sealed record FakeEntity(string Label, string[] Aliases, string? EditionOf);

    private static WikidataReconciler Wikidata(Dictionary<string, FakeEntity> entities) => new(
        new HttpClient(new FakeWikidata(entities), disposeHandler: true),
        new WikidataReconcilerOptions { UserAgent = "Tuvima-Tests/1.0", MaxLag = 0, EntityBatchWindow = TimeSpan.Zero });

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }

    private sealed class FakeWikidata(Dictionary<string, FakeEntity> entities) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var found = new Dictionary<string, object>();
            foreach (var id in (query["ids"] ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!entities.TryGetValue(id, out var entity))
                {
                    continue;
                }

                var claims = new Dictionary<string, object>();
                if (entity.EditionOf is { } work)
                {
                    claims["P629"] = new object[]
                    {
                        new
                        {
                            type = "statement",
                            rank = "normal",
                            mainsnak = new
                            {
                                snaktype = "value",
                                property = "P629",
                                datatype = "wikibase-item",
                                datavalue = new { type = "wikibase-entityid", value = new Dictionary<string, object> { ["entity-type"] = "item", ["id"] = work } },
                            },
                        },
                    };
                }

                found[id] = new
                {
                    type = "item",
                    id,
                    labels = new Dictionary<string, object> { ["en"] = new { language = "en", value = entity.Label } },
                    descriptions = new Dictionary<string, object>(),
                    aliases = new Dictionary<string, object>
                    {
                        ["en"] = entity.Aliases.Select(alias => new { language = "en", value = alias }).ToArray(),
                    },
                    claims,
                };
            }

            var json = JsonSerializer.Serialize(new { entities = found, success = 1 });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
