using System.Reflection;
using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Tests;

/// <summary>Guards the book identity rules of the Wikidata step (wrong, foreign-language and edition matches).</summary>
public sealed class ReconciliationAdapterBookIdentityTests
{
    [Theory]
    [InlineData("The Archive and the Sea, Book Two: The Key", "The Archive and the Sea", "The Key")]
    [InlineData("The Archive & the Sea: The Guide", "The Archive and the Sea", "The Guide")]
    [InlineData("Sapiens: A Brief History", "History", "Sapiens: A Brief History")]
    public void SeriesPrefixIsRemovedOnlyWhenItNamesTheSameSeries(string title, string series, string expected) =>
        Assert.Equal(expected, ReconciliationAdapter.IndividualBookTitle(title, series));

    [Theory]
    [InlineData("The Sea of Monsters", "The Sea of Monsters", BridgeResolutionStrategy.BridgeId)]
    [InlineData("The Sea of Monsters", "The Demigod Files", BridgeResolutionStrategy.BridgeId)]
    [InlineData("Percy Jackson and the Olympians", "Percy Jackson & the Olympians: The Ultimate Guide", BridgeResolutionStrategy.TextSearch)]
    [InlineData("The Archive: The Lost Key", "The Archive: The Complete Companion", BridgeResolutionStrategy.TextSearch)]
    public async Task BridgeRespectsTheBooksIndividualTitle(string file, string provider, BridgeResolutionStrategy strategy)
    {
        using var http = new HttpClient(new BooksHttpHandler(provider));
        using var reconciler = new WikidataReconciler(http, new WikidataReconcilerOptions
        {
            WikidataRateLimit = ProviderRateLimitOptions.Unthrottled,
            MaxRetries = 0,
            MaxLag = 0,
        });
        var adapter = new ReconciliationAdapter(new ReconciliationProviderConfig(), new HttpFactory(),
            NullLogger<ReconciliationAdapter>.Instance, new TokenFuzzy(), reconciler: reconciler);
        var method = typeof(ReconciliationAdapter).GetMethod("PopulateResultsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var selected = new BridgeCandidate { Qid = "Q123", Label = provider };
        var reply = new BridgeResolutionResult
        {
            CorrelationKey = "book",
            Status = BridgeResolutionStatus.Resolved,
            MatchedBy = strategy,
            SelectedCandidate = selected,
            Candidates = [selected],
            Rollup = strategy == BridgeResolutionStrategy.BridgeId ? new CanonicalRollup
            {
                ResolvedEntityQid = "Q123",
                CanonicalWorkQid = "Q456",
                IsRollup = true,
                RelationshipPath = [new BridgeRelationshipPathStep { SubjectQid = "Q123", PropertyId = "P629", ObjectQid = "Q456" }],
            } : null,
        };
        var request = new WikidataResolveRequest
        {
            CorrelationKey = "book",
            MediaType = MediaType.Books,
            Title = file,
            SeriesTitle = file.StartsWith("The Archive", StringComparison.Ordinal) ? "The Archive" : "Percy Jackson and the Olympians",
            Author = "Rick Riordan",
            AllowConstrainedTextFallback = true,
        };
        var results = new Dictionary<string, WikidataResolveResult>();
        await (Task)method.Invoke(adapter, [new Dictionary<string, BridgeResolutionResult> { ["book"] = reply },
            results, new Dictionary<string, WikidataResolveRequest> { ["book"] = request }, CancellationToken.None])!;
        Assert.Equal(file == provider, results["book"].Found);
        if (file != provider)
        {
            Assert.Empty(results["book"].Claims);
        }
    }

    [Theory]
    [InlineData("Author One", "Q7725634", true)]
    [InlineData("Other Writer", "Q7725634", false)]
    [InlineData("Author One", "Q11424", false)]
    public async Task MissingLabelBatchRetainsStatementsAndStillChecksTheAuthorAndType(
        string author, string type, bool expected)
    {
        var handler = new EvidenceHandler(type);
        var results = await VerifyTwoBooksAsync(handler, author);
        Assert.Equal(expected, results["Q101"].Found);
        Assert.True(results["Q102"].Found);
        Assert.Null(results["Q101"].LookupFailure());
        Assert.DoesNotContain(handler.LabelRequests, ids => ids.Contains(type) || ids.Contains("Q301") || ids.Contains("Q302"));
        Assert.Contains(handler.LabelRequests, ids => ids.Length == 2);
        Assert.Contains(handler.LabelRequests, ids => ids.SequenceEqual(["Q201"]));
        if (expected)
        {
            Assert.Contains(results["Q101"].Claims, c => c.Key == "author" && c.Value == "Author One");
            Assert.Contains(results["Q101"].Claims, c => c.Key == "series_placement_qid" && c.Value == "Q202::2");
        }
    }

    [Fact]
    public async Task ThrottledLookupKeepsTheDeadlineWithoutInvalidatingCompletedSiblings()
    {
        var handler = new EvidenceHandler("Q7725634", throttle: true);
        var results = await VerifyTwoBooksAsync(handler, "Author One");
        Assert.True(results["Q102"].Found);
        Assert.False(results["Q101"].Found);
        var failure = Assert.IsType<MediaEngine.Domain.Jobs.RateLimitedDependencyException>(results["Q101"].LookupFailure());
        Assert.True(failure.RetryAfter > TimeSpan.FromMinutes(9));
        Assert.Single(handler.LabelRequests);
    }

    private static async Task<Dictionary<string, WikidataResolveResult>> VerifyTwoBooksAsync(
        EvidenceHandler handler, string author)
    {
        using var http = new HttpClient(handler);
        using var reconciler = new WikidataReconciler(http, new WikidataReconcilerOptions
        {
            WikidataRateLimit = ProviderRateLimitOptions.Unthrottled,
            MaxLag = 0,
            MaxRetries = 0,
            MaxInlineRetryAfter = TimeSpan.FromSeconds(1),
            EntityBatchWindow = TimeSpan.Zero
        });
        var config = new ReconciliationProviderConfig();
        config.InstanceOfClasses["Books"] = ["Q7725634"];
        config.DataExtension.PropertyLabels["P50"] = "author";
        config.DataExtension.PropertyLabels["P179"] = "series";
        var adapter = new ReconciliationAdapter(config, new HttpFactory(), NullLogger<ReconciliationAdapter>.Instance,
            new TokenFuzzy(), reconciler: reconciler);
        var ids = new[] { "Q102", "Q101" };
        var replies = ids.ToDictionary(id => id, id => new BridgeResolutionResult
        {
            CorrelationKey = id,
            Status = BridgeResolutionStatus.Resolved,
            MatchedBy = BridgeResolutionStrategy.BridgeId,
            SelectedCandidate = new BridgeCandidate { Qid = id, Label = "The Mist" }
        });
        var requests = ids.ToDictionary(id => id, id => new WikidataResolveRequest
        {
            CorrelationKey = id,
            MediaType = MediaType.Books,
            Title = "The Mist",
            Author = author,
            SeriesTitle = "Stories",
            SeriesPosition = "2",
        });
        var output = new Dictionary<string, WikidataResolveResult>();
        var method = typeof(ReconciliationAdapter).GetMethod("PopulateResultsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)method.Invoke(adapter, [replies, output, requests, CancellationToken.None])!;
        return output;
    }

    private sealed class EvidenceHandler(string type, bool throttle = false) : HttpMessageHandler
    {
        internal List<string[]> LabelRequests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var ids = query["ids"]!.Split('|');
            if (query["props"] == "labels")
            {
                LabelRequests.Add(ids);
                if (throttle)
                {
                    var response = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
                    response.Headers.RetryAfter = new(TimeSpan.FromMinutes(10));
                    return Task.FromResult(response);
                }
                if (ids.Length > 1)
                {
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
                }
            }

            static object Statement(string property, string target) => new
            {
                type = "statement",
                rank = "normal",
                mainsnak = new
                {
                    snaktype = "value",
                    property,
                    datatype = "wikibase-item",
                    datavalue = new { type = "wikibase-entityid", value = new { id = target } }
                },
                qualifiers = property != "P179" ? null : new
                {
                    P1545 = new[] { new { snaktype = "value", property = "P1545", datatype = "string",
                        datavalue = new { type = "string", value = "2" } } },
                    P155 = new[] { new { snaktype = "value", property = "P155", datatype = "wikibase-item",
                        datavalue = new { type = "wikibase-entityid", value = new { id = "Q301" } } } },
                    P156 = new[] { new { snaktype = "value", property = "P156", datatype = "wikibase-item",
                        datavalue = new { type = "wikibase-entityid", value = new { id = "Q302" } } } }
                }
            };
            var entities = ids.ToDictionary(id => id, id => new
            {
                id,
                type = "item",
                labels = new { en = new { language = "en", value = id == "Q201" ? "Author One" : "Stories" } },
                claims = id == "Q101"
                    ? new Dictionary<string, object[]>
                    {
                        ["P31"] = [Statement("P31", type)],
                        ["P50"] = [Statement("P50", "Q201")],
                        ["P179"] = [Statement("P179", "Q202")]
                    }
                    : new Dictionary<string, object[]> { ["P31"] = [Statement("P31", "Q7725634")] }
            });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { entities, success = 1 }))
            });
        }
    }

    private sealed class BooksHttpHandler(string title) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var entities = new[] { "Q123", "Q456", "Q8261" }.ToDictionary(id => id, id => new
            {
                id,
                type = "item",
                labels = new { en = new { language = "en", value = title } },
                claims = new
                {
                    P31 = new[] { new
                {
                    type = "statement", rank = "normal", mainsnak = new
                    {
                        snaktype = "value", property = "P31", datatype = "wikibase-item",
                        datavalue = new { type = "wikibase-entityid", value = new { id = "Q8261" } },
                    },
                } }
                },
            });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { entities, success = 1 })),
            });
        }
    }

    [Fact]
    public void SeriesLabelAsSeriesClaim_KeepsAnIssuesOwnTitle_AndNamesTheSeriesInstead()
    {
        IReadOnlyList<ProviderClaim> claims =
        [
            new ProviderClaim(MetadataFieldConstants.Title, "Batman", 0.98),
            new ProviderClaim(MetadataFieldConstants.Genre, "superhero", 0.9),
        ];

        var result = ReconciliationAdapter.SeriesLabelAsSeriesClaim(claims);

        Assert.DoesNotContain(result, c => c.Key == MetadataFieldConstants.Title);
        Assert.Equal("Batman", Assert.Single(result, c => c.Key == MetadataFieldConstants.Series).Value);
        Assert.Contains(result, c => c.Key == MetadataFieldConstants.Genre);
    }

    [Fact]
    public void SeriesLabelAsSeriesClaim_DoesNotAddASecondSeriesClaim_WhenOneExists()
    {
        IReadOnlyList<ProviderClaim> claims =
        [
            new ProviderClaim(MetadataFieldConstants.Series, "Batman (1940)", 0.95),
            new ProviderClaim(MetadataFieldConstants.Title, "Batman", 0.98),
        ];

        var result = ReconciliationAdapter.SeriesLabelAsSeriesClaim(claims);

        Assert.Equal("Batman (1940)", Assert.Single(result).Value);
    }

    [Theory]
    [InlineData("2009", "1989", MediaType.Books, true)]       // a newer edition of an older book is normal
    [InlineData("2011", "2008", MediaType.Books, true)]       // box set year, later than the book
    [InlineData("2019", "1965", MediaType.Audiobooks, true)]
    [InlineData("1987", "1989", MediaType.Books, true)]       // small slack for early printings
    [InlineData("1950", "1989", MediaType.Books, false)]      // an edition older than the book is wrong
    [InlineData("2010", "2001", MediaType.Movies, false)]     // other kinds keep the tight window
    [InlineData("2001", "2001", MediaType.Movies, true)]
    public void IsResolvedYearCompatible_ComparesEditionYearFairly(string hint, string resolved, MediaType type, bool expected)
    {
        var method = typeof(ReconciliationAdapter).GetMethod("IsResolvedYearCompatible", BindingFlags.Static | BindingFlags.NonPublic)!;
        IReadOnlyList<ProviderClaim> claims = [new ProviderClaim(MetadataFieldConstants.Year, resolved, 0.9)];

        Assert.Equal(expected, (bool)method.Invoke(null, [hint, claims, type])!);
    }

    [Fact]
    public void IsBareEditionRecord_OnlyTrueForEditionWithoutAWrittenWorkClass()
    {
        var method = typeof(ReconciliationAdapter).GetMethod("IsBareEditionRecord", BindingFlags.Static | BindingFlags.NonPublic)!;

        Assert.True((bool)method.Invoke(null, [new List<string> { "Q3331189" }])!);
        Assert.False((bool)method.Invoke(null, [new List<string> { "Q3331189", "Q8261" }])!);
        Assert.False((bool)method.Invoke(null, [new List<string> { "Q8261" }])!);
    }

    [Theory]
    [InlineData("The Hunger Games", "The Hunger Games", true)]
    [InlineData("The Hunger Games", "Mockingjay", false)]
    [InlineData("Pyramids", "The Red Pyramid", false)]
    [InlineData("Eric", "Saga of Erik the Red", false)]
    [InlineData("The Eye of the World", "L'oeil du monde", false)]
    [InlineData("The Eye of the World", "The Eye of the World", true)]
    [InlineData("", "Anything", true)]
    public void TitleAgreesWithFile_RejectsUnrelatedAndTranslatedNames(string fileTitle, string wikidataName, bool expected)
    {
        var adapter = new ReconciliationAdapter(
            new ReconciliationProviderConfig(),
            new HttpFactory(),
            NullLogger<ReconciliationAdapter>.Instance,
            new TokenFuzzy());
        var method = typeof(ReconciliationAdapter).GetMethod("TitleAgreesWithFile", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IReadOnlyList<ProviderClaim> claims = [];

        Assert.Equal(expected, (bool)method.Invoke(adapter, [fileTitle, claims, wikidataName])!);
    }

    [Theory]
    [InlineData("The Martian", "The War of The Worlds: The Unabridged Original Classic Martian Invasion of Earth", false)]
    [InlineData("The Martian", "The War of the Worlds", false)]
    [InlineData("The Martian", "The Martian", true)]
    [InlineData("Sapiens", "Sapiens: A Brief History of Humankind", true)]
    [InlineData("Sapiens: A Brief History of Humankind", "Sapiens", true)]
    [InlineData("Pyramids", "The Red Pyramid", false)]
    [InlineData("", "Anything", true)]
    public void TitleIsSameBook_NeedsTheBooksOwnName_NotALongLabelContainingTheWords(string fileTitle, string wikidataName, bool expected)
    {
        Assert.Equal(expected, ReconciliationAdapter.TitleIsSameBook(fileTitle, [wikidataName]));
    }

    [Fact]
    public void TitleIsSameBook_AcceptsWhenAnyNameFits_SoARolledUpEditionKeepsItsBook()
    {
        Assert.True(ReconciliationAdapter.TitleIsSameBook("Dune", ["Dune (Penguin Classics 2019 paperback edition)", "Dune"]));
    }

    [Theory]
    [InlineData("Andy Weir", "H. G. Wells", false)]
    [InlineData("Andy Weir", "Andy Weir", true)]
    [InlineData("Herbert Frank", "Frank Herbert", true)]
    [InlineData("", "H. G. Wells", true)]
    public void AuthorAgreesWithFile_RejectsOnlyADifferentNamedAuthor(string fileAuthor, string wikidataAuthor, bool expected)
    {
        var adapter = new ReconciliationAdapter(
            new ReconciliationProviderConfig(),
            new HttpFactory(),
            NullLogger<ReconciliationAdapter>.Instance,
            new TokenFuzzy());
        var method = typeof(ReconciliationAdapter).GetMethod("AuthorAgreesWithFile", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IReadOnlyList<ProviderClaim> claims = [new ProviderClaim(MetadataFieldConstants.Author, wikidataAuthor, 0.9)];

        Assert.Equal(expected, (bool)method.Invoke(adapter, [fileAuthor, claims])!);
    }

    [Fact]
    public void AuthorAgreesWithFile_AcceptsWhenWikidataNamesNoAuthor()
    {
        var adapter = new ReconciliationAdapter(
            new ReconciliationProviderConfig(),
            new HttpFactory(),
            NullLogger<ReconciliationAdapter>.Instance,
            new TokenFuzzy());
        var method = typeof(ReconciliationAdapter).GetMethod("AuthorAgreesWithFile", BindingFlags.Instance | BindingFlags.NonPublic)!;

        Assert.True((bool)method.Invoke(adapter, ["Andy Weir", new List<ProviderClaim>()])!);
    }

    [Fact]
    public void CleanAudiobookTitle_DropsTheStoresUnabridgedMarkerBeforeTheTitleSearch()
    {
        Assert.Equal("The Martian", ReconciliationAdapter.CleanAudiobookTitle("The Martian (Unabridged)"));
    }

    private sealed class HttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    /// <summary>Minimal token-set similarity: shared words over the smaller word set (subsets score 1).</summary>
    private sealed class TokenFuzzy : IFuzzyMatchingService
    {
        public double ComputeTokenSetRatio(string a, string b)
        {
            var left = Tokens(a);
            var right = Tokens(b);
            if (left.Count == 0 || right.Count == 0)
            {
                return 0;
            }

            return (double)left.Intersect(right).Count() / Math.Min(left.Count, right.Count);
        }

        public FieldMatchResult ScoreCandidate(LocalMetadata local, CandidateMetadata candidate) => new();

        private static HashSet<string> Tokens(string value) =>
            value.ToLowerInvariant()
                .Split([' ', '\'', '-'], StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet();
    }
}
