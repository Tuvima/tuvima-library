using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Adapters;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Workers.Retail;
using MediaEngine.Providers.Workers.WikidataBridge;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Tests;

public sealed class ProviderCoverageTests
{
    [Fact]
    public void OnlyACompleteUniqueEditionListCanIdentifyThePrinting()
    {
        const string isbn = "9780441013593";
        var record = new Dictionary<string, IReadOnlyList<WikidataClaim>>
        {
            ["P212"] = [new WikidataClaim
            {
                PropertyId = "P212", Rank = "normal",
                Value = new WikidataValue { Kind = WikidataValueKind.String, RawValue = isbn },
            }],
        };
        var data = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<WikidataClaim>>> { ["Q2"] = record };
        Assert.Null(ReconciliationAdapter.VerifiedBookEdition("Q1", ["Q2"], data, isbn));
        record["P31"] = [new WikidataClaim
        {
            PropertyId = "P31", Rank = "normal",
            Value = new WikidataValue { Kind = WikidataValueKind.EntityId, EntityId = "Q3331189", RawValue = "edition" },
        }];
        Assert.Equal("Q2", ReconciliationAdapter.VerifiedBookEdition("Q1", ["Q2"], data, isbn));
        Assert.Null(ReconciliationAdapter.VerifiedBookEdition("Q2", ["Q2"], data, isbn));
        Assert.Null(ReconciliationAdapter.VerifiedBookEdition("Q1", ["Q2", "Q3"], data, isbn));
        data["Q3"] = record;
        Assert.Null(ReconciliationAdapter.VerifiedBookEdition("Q1", ["Q2", "Q3"], data, isbn));
        Assert.Null(ReconciliationAdapter.VerifiedBookEdition("Q1", ["Q2"], data, "9780441172719"));
    }

    [Fact]
    public void LargerBookEditionSetsNeedCompleteEvidenceAndAConsistentParent()
    {
        const string isbn = "9780593135211";
        const string work = "Q106852836";
        const string edition = "Q107545754";
        static WikidataClaim Link(string property, string id, string rank = "normal") => new()
        {
            PropertyId = property,
            Rank = rank,
            Value = new WikidataValue { Kind = WikidataValueKind.EntityId, EntityId = id, RawValue = id },
        };
        var record = new Dictionary<string, IReadOnlyList<WikidataClaim>>
        {
            ["P31"] = [Link("P31", "Q3331189")],
            ["P629"] = [Link("P629", work), Link("P629", "Q1", "deprecated")],
            ["P212"] = [new WikidataClaim
            {
                PropertyId = "P212", Rank = "normal",
                Value = new WikidataValue { Kind = WikidataValueKind.String, RawValue = "978-0-593-13521-1" },
            }],
        };
        var links = Enumerable.Range(1, 25).Select(i => $"Q{i}").Prepend(edition).ToArray();
        var data = links.ToDictionary(id => id, id => (IReadOnlyDictionary<string, IReadOnlyList<WikidataClaim>>)
            (id == edition ? record : new Dictionary<string, IReadOnlyList<WikidataClaim>>()));
        string? Match(int count) => ReconciliationAdapter.VerifiedBookEdition(work, links[..count], data, isbn);
        Assert.Equal(edition, Match(13));
        Assert.Equal(edition, Match(25));
        Assert.Null(Match(26));
        record["P629"] = [Link("P629", work), Link("P629", "Q1")];
        Assert.Null(Match(13));
        record["P629"] = [Link("P629", work)];
        data[links[12]] = record;
        Assert.Null(Match(13));
        data.Remove(links[12]);
        Assert.Null(Match(13));
    }

    [Fact]
    public void EditionNeedsConsistentLiveIdentifiers()
    {
        static WikidataClaim Number(string property, string number, string rank = "normal") => new()
        {
            PropertyId = property,
            Rank = rank,
            Value = new WikidataValue { Kind = WikidataValueKind.String, RawValue = number },
        };
        const string isbn = "9780441013593";
        var claims = new Dictionary<string, IReadOnlyList<WikidataClaim>>
        {
            ["P212"] = [Number("P212", isbn), Number("P212", "9780441172719", "deprecated")],
            ["P957"] = [Number("P957", "0-441-01359-7")],
        };
        Assert.True(ReconciliationAdapter.MatchesEditionNumbers(claims, isbn));
        claims["P957"] = [Number("P957", "1423101480")];
        Assert.False(ReconciliationAdapter.MatchesEditionNumbers(claims, isbn));
        claims["P957"] = [Number("P957", isbn)];
        Assert.False(ReconciliationAdapter.MatchesEditionNumbers(claims, isbn));
        claims.Remove("P957");
        claims["P212"] = [Number("P212", isbn, "deprecated")];
        Assert.False(ReconciliationAdapter.MatchesEditionNumbers(claims, isbn));
    }

    [Theory]
    [InlineData(MediaType.Books)]
    [InlineData(MediaType.Audiobooks)]
    public void DropAmbiguousEditionHintsAndRetainIndependentIds(MediaType type)
    {
        var id = Guid.NewGuid();
        var values = new CanonicalValue[]
        {
            new() { EntityId = id, Key = "isbn_13", Value = "9780441013593" },
            new() { EntityId = id, Key = "isbn_10", Value = "1423101480" },
        };
        Assert.Null(BridgeResolutionRules.LocalIsbn(values, id));
        var other = new BridgeIdEntry { EntityId = id, IdType = "apple_books_id", IdValue = "12345" };
        var result = BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, type, null, [other], values);
        Assert.Same(other, Assert.Single(result));
        Assert.Equal("9780441013593", BridgeResolutionRules.LocalIsbn([values[0]], id));
        values[0].IsConflicted = true;
        Assert.Null(BridgeResolutionRules.LocalIsbn([values[0]], id));
        Assert.Empty(BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, type, null, [], [values[0]]));
        values[0].IsConflicted = false;
        values[0].NeedsReview = true;
        var retained = new BridgeIdEntry { EntityId = id, IdType = "isbn_13", IdValue = values[0].Value };
        Assert.Null(BridgeResolutionRules.LocalIsbn([values[0]], id));
        Assert.Same(other, Assert.Single(BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(
            id, type, null, [retained, other], [values[0]])));
    }

    [Fact]
    public void TypedFileIsbnOutranksRetailGenericButTwoLocalPrintingsNeedReview()
    {
        var id = Guid.NewGuid();
        var file = new CanonicalValue { EntityId = id, Key = "isbn_13", Value = "9780441013593", WinningProviderId = WellKnownProviders.LocalProcessor };
        var other = new CanonicalValue { EntityId = id, Key = "isbn", Value = "9780441172719", WinningProviderId = Guid.NewGuid() };
        var entries = BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, MediaType.Books, null, [], [other, file]);
        Assert.Equal(file.Value, Assert.Single(entries).IdValue);
        other.WinningProviderId = WellKnownProviders.LibraryScanner;
        Assert.Null(BridgeResolutionRules.LocalIsbn([file, other], id));
        Assert.Empty(BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, MediaType.Books, null, [], [file, other]));
    }

    [Fact]
    public void PrefixedFileIsbnHasTypedHintAndSuppressesStaleGenericId()
    {
        var id = Guid.NewGuid();
        var result = BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, MediaType.Books, null,
            [new BridgeIdEntry { EntityId = id, IdType = "isbn", IdValue = "9780441172719" }],
            [new CanonicalValue { EntityId = id, Key = "isbn", Value = "urn:isbn:978-0-441-01359-3" }]);
        Assert.Equal("9780441013593", Assert.Single(result, r => r.IdType == "isbn_13").IdValue);
        Assert.DoesNotContain(result, r => r.IdValue == "9780441172719");
    }

    [Theory]
    [InlineData("978-0-441-01359-3", "isbn_13", "9780441013593")]
    [InlineData("1-4231-0148-0", "isbn_10", "1423101480")]
    [InlineData("0-8044-2957-X", "isbn_10", "080442957X")]
    public void ValidIsbnReachesTheConfiguredScope(string source, string kind, string number)
    {
        var id = Guid.NewGuid();
        var entries = BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, MediaType.Books, null, [],
            [new CanonicalValue { EntityId = id, Key = "isbn", Value = source, WinningProviderId = WellKnownProviders.LocalProcessor }]);
        var entry = Assert.Single(entries, e => e.IdType == kind);
        Assert.Equal(number, entry.IdValue);
    }

    [Fact]
    public void FileIsbnDisplacesStaleBridgeAndConflictingAlias()
    {
        var id = Guid.NewGuid();
        var entries = BridgeResolutionRules.MergeCanonicalBridgeIdsForResolution(id, MediaType.Books, null,
            [new BridgeIdEntry { EntityId = id, IdType = "isbn_13", IdValue = "9780441172719" }],
            [
                new CanonicalValue { EntityId = id, Key = "isbn", Value = "9780441013593", WinningProviderId = WellKnownProviders.LocalProcessor },
                new CanonicalValue { EntityId = id, Key = "isbn_10", Value = "1423101480" }
            ]);
        Assert.Equal("9780441013593", Assert.Single(entries, e => e.IdType == "isbn_13").IdValue);
        Assert.DoesNotContain(entries, e => e.IdType == "isbn_10");
    }

    [Theory]
    [InlineData("9780441013592")]
    [InlineData("1423101489")]
    [InlineData("1234567890128")]
    [InlineData("ISBN?9780441013593")]
    public void InvalidOrUnrelatedNumbersAreNotBookIds(string source) =>
        Assert.Null(BookEvidence.TypedIsbn(source));

    [Theory]
    [InlineData("The Voyage", "A. Writer", true)]
    [InlineData("The Voyage", "Another Author", false)]
    [InlineData("The Voyage", null, false)]
    [InlineData("The Voyage: Study Guide", "A. Writer", false)]
    [InlineData("Series, Book One: The Voyage", "A Writer", true)]
    public void AmbiguousRetailEditionRequiresIndependentWorkEvidence(string title, string? author, bool accepted) =>
        Assert.Equal(accepted, BookEvidence.Confirms("The Voyage", "Series", "A. Writer", [title], [author]));

    [Fact]
    public void StoreEvidenceCannotContradictTheFilesAuthor()
    {
        var claim = new MetadataClaim { ClaimKey = "author", ClaimValue = "A. Writer", ProviderId = WellKnownProviders.LocalProcessor };
        Assert.True(BookEvidence.ConflictsWithFile("The Voyage", null, "B. Writer", [claim]));
        Assert.False(BookEvidence.ConflictsWithFile("The Voyage", null, "A Writer", [claim]));
    }

    [Fact]
    public void OriginalLanguageTitleAndAuthorMustBothAgree()
    {
        Assert.True(BookEvidence.Confirms("La forêt", null, "Zoë Writer", ["The Forest", "La forêt"], ["Zoe Writer"]));
        Assert.False(BookEvidence.Confirms("La forêt", null, "Zoë Writer", ["The Forest"], ["Zoe Writer"]));
    }

    [Theory]
    [InlineData("4050-12", "2001", "Publisher Comics", true)]
    [InlineData("4050-13", "2001", "Publisher Comics", false)]
    [InlineData("4050-12", "2020", "Publisher Comics", false)]
    [InlineData("4050-12", "2001", "Different Comics", false)]
    public void RunEvidenceCannotOverrideAContradiction(string id, string year, string publisher, bool expected) =>
        Assert.Equal(expected, ReconciliationAdapter.CompatibleRun("4050-12", "2001", "Publisher",
            [id], ["+" + year + "-01-01T00:00:00Z"], [publisher]));

    [Theory]
    [InlineData(true, "4050-12", true)]
    [InlineData(true, "4050-13", false)]
    [InlineData(true, "4000-12", false)]
    [InlineData(false, "4050-12", false)]
    public void OngoingSeriesRequiresExactVolumeAndRunScope(bool run, string result, bool expected)
    {
        var request = new WikidataResolveRequest
        {
            CorrelationKey = "test",
            MediaType = MediaType.Comics,
            IsComicRunLookup = run,
            ComicVolume = "4050-12",
        };
        Assert.Equal(expected, ReconciliationAdapter.IsExactOngoingRun(request, ["Q7093850"],
            new Dictionary<string, string> { [BridgeIdKeys.ComicVineId] = result }));
    }

    [Theory]
    [InlineData("1988", true, "Example Comics", true)]
    [InlineData("1988", false, "Example Comics", false)]
    [InlineData("1988", true, "Another Publisher", false)]
    [InlineData("1987", true, "Example Comics", false)]
    public void CoverYearExceptionNeedsMatchingWriterAndPublisher(string start, bool writer, string publisher, bool expected) =>
        Assert.Equal(expected, ReconciliationAdapter.CompatibleRun("4050-12", "1989", "Example",
            [], [start], [publisher], writer));

    [Fact]
    public void ACompilationIsNotAPersonEvenWithAWikidataId()
    {
        ProviderClaim[] claims = [new("performer", "Divers", 1), new("performer_qid", "Q3108914::Divers", 1),
            new("album_artist", "Various Artists", 1), new("artist", "Vocalist", 1)];
        Assert.Empty(PersonReferenceExtractor.FromRawClaims(claims, MediaType.Music));
        var names = PersonReferenceExtractor.FromRawClaimsUnlinked(claims, MediaType.Music);
        Assert.Equal("Vocalist", Assert.Single(names).Name);
        var arrays = new Dictionary<string, IReadOnlyList<CanonicalArrayEntry>>
        {
            ["performer"] = [new() { Value = "Divers", ValueQid = "Q3108914" }],
        };
        Assert.Empty(PersonReferenceExtractor.FromCanonicalArrays(arrays, MediaType.Music));
    }

    [Fact]
    public void CreatorIdsAreScopedToPeople()
    {
        Assert.Equal(new ExternalPersonId("P5905", "4040-25"), ExternalPersonId.ComicVinePerson("25"));
    }

    [Fact]
    public void CombinedBookCreditsRequireExactlyTheFilesContributors()
    {
        ProviderClaim[] claims = [new("author", "A & B", 1)];
        CanonicalArrayEntry[] authors = [new() { Value = "B" }, new() { Value = "A" }];
        Assert.Equal(["A", "B"], RetailClaimWriter.SeparateAuthors(claims, authors).Select(a => a.Value));
        Assert.Same(claims, RetailClaimWriter.SeparateAuthors(claims, [new() { Value = "A & B" }]));
        Assert.Same(claims, RetailClaimWriter.SeparateAuthors(claims, [new() { Value = "A" }, new() { Value = "C" }]));
    }
}
