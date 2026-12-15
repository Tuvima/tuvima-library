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

namespace MediaEngine.Providers.Tests;

public sealed class ProviderCoverageTests
{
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
