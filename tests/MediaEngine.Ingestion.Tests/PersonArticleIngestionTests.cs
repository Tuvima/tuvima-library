using System.Net;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Tests.Helpers;
using MediaEngine.Intelligence;
using MediaEngine.Intelligence.Services;
using MediaEngine.Processors.Models;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Tuvima.Wikidata;

namespace MediaEngine.Ingestion.Tests;

public sealed class PersonArticleIngestionTests
{
    [Fact]
    public async Task UnverifiedPerson_ReportsTheReasonWithoutLoggingTheSuppliedIdentifier()
    {
        var handler = new ArticleHandler("Example group", "Group article", "Q1", human: false);
        using var client = new HttpClient(handler);
        using var reconciler = new WikidataReconciler(client, new WikidataReconcilerOptions
        {
            UserAgent = "Tuvima.Tests/1 (https://github.com/Tuvima/tuvima-library)",
            EnableResponseCaching = false
        });
        var logger = new CapturingLogger<ReconciliationAdapter>();
        var adapter = new ReconciliationAdapter(new ReconciliationProviderConfig(), handler,
            logger, new FuzzyMatchingService(), reconciler: reconciler);

        var claims = await adapter.FetchAsync(new ProviderLookupRequest
        {
            EntityType = EntityType.Person,
            PreResolvedQid = "Q1"
        });

        Assert.False(handler.ArticleRequested);
        Assert.DoesNotContain(claims, claim => claim.Key is "biography" or "wikipedia_url");
        Assert.Contains(logger.Messages, message => message.Contains("human identity was unverified", StringComparison.Ordinal));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("Q1", StringComparison.Ordinal));
    }

    // Synthetic identifiers isolate the article check from changes in the public catalogue.
    [Theory]
    [InlineData("Alex Pettyfer", "Alex Pettyfer (actor)", "Q1", true)]
    [InlineData("Emma Anzai", "Sick Puppies", "Q2", false)]
    [InlineData("Will Boyd", "Evanescence", "Q3", false)]
    public async Task NewCredit_OnlyReceivesItsOwnArticle(string name, string target, string item, bool accepted)
    {
        using var harness = new ImportFolderHarness();
        var path = harness.WriteImportFile(Path.Combine("Movies", "Sample.2021.mkv"), name);
        var processors = new TestProcessorLibraryItem();
        processors.SetResultForPath(path, new ProcessorResult
        {
            FilePath = path,
            DetectedType = MediaType.Movies,
            Claims = [
                new ExtractedClaim { Key = "title", Value = "Sample", Confidence = 0.9 },
                new ExtractedClaim { Key = "cast_member", Value = name, Confidence = 0.9 }
            ]
        });
        await ImportFolderPipelineTests.RunEngineAsync(harness, processors, () =>
        {
            using var db = harness.Db.Connection.CreateConnection();
            return Task.FromResult(db.ExecuteScalar<int>("SELECT COUNT(*) FROM identity_jobs") > 0);
        });

        using var connection = harness.Db.Connection.CreateConnection();
        var credit = connection.QuerySingle<string>("SELECT claim_value FROM metadata_claims WHERE claim_key='cast_member'");
        Assert.Equal(name, credit);
        var handler = new ArticleHandler(credit, target, item);
        using var client = new HttpClient(handler);
        using var reconciler = new WikidataReconciler(client, new WikidataReconcilerOptions
        {
            UserAgent = "Tuvima.Tests/1 (https://github.com/Tuvima/tuvima-library)",
            EnableResponseCaching = false
        });
        var reference = Assert.Single(PersonReferenceExtractor.FromRawClaimsUnlinked(
            [new ProviderClaim("cast_member", credit, 0.9)], MediaType.Movies));
        var matcher = new PersonReconciliationService(new StubConfigurationLoader(),
            NullLogger<PersonReconciliationService>.Instance, reconciler);
        var match = await matcher.SearchPersonAsync(reference.Name, reference.Role, "Sample",
            externalId: new ExternalPersonId("P4985", "12345"));
        Assert.Equal("Q1", match?.WikidataQid);
        var adapter = new ReconciliationAdapter(new ReconciliationProviderConfig(), handler,
            NullLogger<ReconciliationAdapter>.Instance, new FuzzyMatchingService(), reconciler: reconciler);
        var db = harness.Db.Connection;
        var people = new PersonRepository(db);
        var person = await people.CreateAsync(new Person
        {
            Id = Guid.NewGuid(),
            Name = credit,
            WikidataQid = match!.WikidataQid,
            Roles = [reference.Role]
        });
        var asset = connection.QuerySingle<Guid>("SELECT id FROM media_assets");
        await people.LinkToMediaAssetAsync(asset, person.Id, reference.Role);
        var config = new StubConfigurationLoader
        {
            Providers = [new ProviderConfiguration { Name = adapter.Name, Enabled = true, Weight = 1.0 }]
        };
        var claims = new MetadataClaimRepository(db);
        var canonical = new CanonicalValueRepository(db);
        var service = new MetadataHarvestingService(
            [adapter], claims, canonical, people, new FictionalEntityRepository(db),
            new NoRelationships(), new MetadataHarvestQueue(),
            new PriorityCascadeEngine(config, NullLogger<PriorityCascadeEngine>.Instance),
            new StubEventPublisher(), config, handler, new ImageCacheRepository(db),
            new SystemActivityRepository(db), new QidLabelRepository(db), new AssetPathService(harness.Root),
            NullLogger<MetadataHarvestingService>.Instance, entityAssetRepo: new EntityAssetRepository(db));
        await service.ProcessSynchronousAsync(new HarvestRequest
        {
            EntityId = person.Id,
            EntityType = EntityType.Person,
            MediaType = MediaType.Movies,
            Hints = new Dictionary<string, string> { [BridgeIdKeys.WikidataQid] = match.WikidataQid, ["name"] = credit }
        });
        Assert.True(handler.ArticleRequested);
        Assert.Equal(accepted ? "Article lead" : null, (await people.FindByIdAsync(person.Id))!.Biography);
        var persisted = await claims.GetByEntityAsync(person.Id);
        Assert.Equal(accepted, persisted.Any(c => c.ClaimKey == "biography" && c.ProviderId == WellKnownProviders.Wikipedia));
        Assert.Equal(accepted, (await canonical.GetByEntityAsync(person.Id)).Any(c => c.Key == "wikipedia_url"));
    }

    private sealed class NoRelationships : IRelationshipPopulationService
    {
        public Task PopulateAsync(string entityQid, IReadOnlyDictionary<string, string> canonicalValues,
            string universeQid, string? universeLabel, string? contextWorkQid = null,
            IReadOnlyDictionary<string, (string? StartTime, string? EndTime)>? temporalQualifiers = null,
            IReadOnlyList<FictionalEntityRelationshipStatement>? statementEvidence = null,
            int currentDepth = 0, int maxDepth = 1, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ArticleHandler(string name, string target, string item, bool human = true) : HttpMessageHandler, IHttpClientFactory
    {
        public bool ArticleRequested { get; private set; }
        public HttpClient CreateClient(string clientName) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.Query.Contains("list=search"))
            {
                Assert.Contains("haswbstatement:P4985=12345", Uri.UnescapeDataString(request.RequestUri.Query));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"query":{"search":[{"title":"Q1"}]}}""")
                });
            }
            var article = request.RequestUri!.Host.EndsWith(".wikipedia.org", StringComparison.Ordinal);
            ArticleRequested |= article;
            var json = article ? JsonSerializer.Serialize(new
            {
                query = new
                {
                    redirects = new[] { new { from = name, to = target } },
                    pages = new[] { new { title = target, pageprops = new { wikibase_item = item }, extract = "Article lead" } }
                }
            }) : """
                {"entities":{"Q1":{"id":"Q1","type":"item","labels":{"en":{"language":"en","value":"NAME"}},
                "sitelinks":{"enwiki":{"site":"enwiki","title":"NAME"}},
                "claims":{"P31":[{"rank":"normal","type":"statement","mainsnak":{"property":"P31","snaktype":"value",
                "datatype":"wikibase-item","datavalue":{"type":"wikibase-entityid","value":{"id":"Q5","numeric-id":5,"entity-type":"item"}}}}]}}}}
                """.Replace("NAME", name);
            if (!human && !article)
            {
                json = json.Replace("Q5", "Q215380").Replace("\"numeric-id\":5", "\"numeric-id\":215380");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
