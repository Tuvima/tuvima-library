using MediaEngine.Domain.Configuration;
using MediaEngine.Providers.Adapters;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Tests;

public sealed class FictionalEntityGraphEvidenceTests
{
    [Fact]
    public void NarrationUsesOnlyCorroboratedFamiliarNames()
    {
        var entity = new WikidataEntityInfo
        {
            Id = "Q123",
            Label = "Alexandra Diaz",
            Aliases = ["Ali", "Ali Diaz", "Alex", "Other Name", "Ally Diaz"],
            Claims = new Dictionary<string, IReadOnlyList<WikidataClaim>>(),
        };
        var facts = ReconciliationAdapter.BuildFictionalEntityGraphEvidence(entity,
            new DataExtensionPropertyGroup(), new Dictionary<string, string>()).ScalarStatements;
        Assert.Equal("Ali", Assert.Single(facts, f => f.ClaimKey == MediaEngine.Domain.MetadataFieldConstants.NarrationName).Value);
    }

    [Theory]
    [InlineData("A traveler", true)]
    [InlineData("Q123", false)]
    [InlineData(" ", false)]
    public void SubjectIdentityDoesNotDependOnPropertyClaims(string label, bool named)
    {
        var entity = new WikidataEntityInfo { Id = "Q123", Label = label, Description = "A book character", Claims = new Dictionary<string, IReadOnlyList<WikidataClaim>>() };
        var facts = ReconciliationAdapter.BuildFictionalEntityGraphEvidence(entity,
            new DataExtensionPropertyGroup(), new Dictionary<string, string>()).ScalarStatements;
        Assert.Equal(named, facts.Any(s => s.ClaimKey == "name" && s.Value == label));
        Assert.Contains(facts, s => s.Value == "A book character");
    }

    [Fact]
    public void OnlyCurrentTypedCharacterIdsCanJoinAnIssueToTheGraph()
    {
        var entity = new WikidataEntityInfo
        {
            Id = "Q55",
            Claims = new Dictionary<string, IReadOnlyList<WikidataClaim>>
            {
                ["P5905"] = [
                    ScalarClaim("P5905", StringValue("4000-12")),
                    ScalarClaim("P5905", StringValue("4050-12")),
                    ScalarClaim("P5905", StringValue("4005-12")),
                    ScalarClaim("P5905", StringValue("4005-0")),
                    new WikidataClaim { PropertyId = "P5905", Rank = "deprecated", Value = StringValue("4005-66") }]
            }
        };
        var evidence = ReconciliationAdapter.BuildFictionalEntityGraphEvidence(entity,
            new DataExtensionPropertyGroup { Core = ["P5905"] }, new Dictionary<string, string> { ["P5905"] = "comic_vine_id" });
        var scalar = Assert.Single(evidence.ScalarStatements);
        Assert.Equal("character_external_alias", scalar.ClaimKey);
        Assert.Equal("cv:12", scalar.Value);
    }

    [Fact]
    public void BuildGraphEvidence_ExcludesDeprecatedClaimsAndRetainsTypedStatementContext()
    {
        var entity = new WikidataEntityInfo
        {
            Id = "Q-entity",
            Claims = new Dictionary<string, IReadOnlyList<WikidataClaim>>
            {
                ["P1080"] = [EntityClaim("P1080", "Q-universe", "Authoritative universe")],
                ["P1441"] =
                [
                    EntityClaim("P1441", "Q-deprecated-work", "Deprecated work", rank: "deprecated"),
                    new WikidataClaim
                    {
                        PropertyId = "P1441",
                        Rank = "normal",
                        Value = EntityValue("Q-present-work", "Present work"),
                        Qualifiers = new Dictionary<string, IReadOnlyList<WikidataValue>>
                        {
                            ["P10663"] = [EntityValue("Q-work-scope")],
                            ["P580"] = [TimeValue("+0001-01-01T00:00:00Z")],
                            ["P582"] = [TimeValue("+0002-01-01T00:00:00Z")],
                            ["P4895"] = [StringValue("chapter-7")],
                            ["P7528"] = [EntityValue("Q-spoiler-work")],
                        },
                        QualifierOrder = ["P10663", "P580", "P582", "P4895", "P7528"],
                    },
                ],
                ["P4584"] = [EntityClaim("P4584", "Q-first-work", "First work")],
                ["P585"] = [ScalarClaim("P585", TimeValue("+0019-01-01T00:00:00Z"))],
                ["P580"] = [ScalarClaim("P580", TimeValue("+0018-01-01T00:00:00Z"))],
                ["P582"] = [ScalarClaim("P582", TimeValue("+0020-01-01T00:00:00Z"))],
                ["P4895"] = [ScalarClaim("P4895", StringValue("battle-12"))],
            },
        };
        var propertyGroup = new DataExtensionPropertyGroup
        {
            Core = ["P1080", "P1441", "P4584", "P585", "P580", "P582", "P4895"],
        };
        var labels = new Dictionary<string, string>
        {
            ["P1080"] = "narrative_universe",
            ["P1441"] = "present_in_work",
            ["P4584"] = "first_appearance",
            ["P585"] = "point_in_time",
            ["P580"] = "start_time",
            ["P582"] = "end_time",
            ["P4895"] = "time_index",
        };

        var evidence = ReconciliationAdapter.BuildFictionalEntityGraphEvidence(entity, propertyGroup, labels);

        Assert.Equal("Q-universe", evidence.NarrativeUniverseQid);
        Assert.Equal("Authoritative universe", evidence.NarrativeUniverseLabel);
        Assert.DoesNotContain(evidence.Statements, statement => statement.TargetQid == "Q-deprecated-work");
        Assert.Contains(evidence.Statements, statement => statement.ClaimKey == "present_in_work_qid"
            && statement.TargetQid == "Q-present-work");
        Assert.Contains(evidence.Statements, statement => statement.ClaimKey == "first_appearance_qid"
            && statement.TargetQid == "Q-first-work");

        var presentInWork = Assert.Single(evidence.Statements, statement => statement.TargetQid == "Q-present-work");
        Assert.Contains(presentInWork.Qualifiers, qualifier => qualifier.PropertyId == "P10663"
            && qualifier.Value == "Q-work-scope" && qualifier.ValueKind == "WikidataQid");
        Assert.Contains(presentInWork.Qualifiers, qualifier => qualifier.PropertyId == "P580"
            && qualifier.ValueKind == "Time");
        Assert.Contains(presentInWork.Qualifiers, qualifier => qualifier.PropertyId == "P582"
            && qualifier.ValueKind == "Time");
        Assert.Contains(presentInWork.Qualifiers, qualifier => qualifier.PropertyId == "P4895"
            && qualifier.Value == "chapter-7" && qualifier.ValueKind == "Text");
        Assert.Contains(presentInWork.Qualifiers, qualifier => qualifier.PropertyId == "P7528"
            && qualifier.Value == "Q-spoiler-work" && qualifier.ValueKind == "WikidataQid");
        Assert.Contains(evidence.ScalarStatements, statement => statement.ClaimKey == "point_in_time"
            && statement.Value == "+0019-01-01T00:00:00Z" && statement.ValueKind == "Time");
        Assert.Contains(evidence.ScalarStatements, statement => statement.ClaimKey == "time_index"
            && statement.Value == "battle-12" && statement.ValueKind == "Text");
    }

    private static WikidataClaim EntityClaim(string propertyId, string entityId, string? label = null, string rank = "normal") => new()
    {
        PropertyId = propertyId,
        Rank = rank,
        Value = EntityValue(entityId, label),
    };

    private static WikidataClaim ScalarClaim(string propertyId, WikidataValue value) => new()
    {
        PropertyId = propertyId,
        Rank = "normal",
        Value = value,
    };

    private static WikidataValue EntityValue(string entityId, string? label = null) => new()
    {
        Kind = WikidataValueKind.EntityId,
        EntityId = entityId,
        EntityLabel = label,
        RawValue = label ?? entityId,
    };

    private static WikidataValue TimeValue(string value) => new()
    {
        Kind = WikidataValueKind.Time,
        RawValue = value,
    };

    private static WikidataValue StringValue(string value) => new()
    {
        Kind = WikidataValueKind.String,
        RawValue = value,
    };
}
