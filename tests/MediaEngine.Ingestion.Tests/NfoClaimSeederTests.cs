using MediaEngine.Domain;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Processors.Models;

namespace MediaEngine.Ingestion.Tests;

public sealed class NfoClaimSeederTests
{
    private static NfoHints Hints(string key, string value, int? s = null, int? e = null) =>
        new(new Dictionary<string, string> { [key] = value }, s, e, null);

    [Fact]
    public void Apply_NoOtherSource_AddsNfoIdAtBridgeConfidence()
    {
        var result = NfoClaimSeeder.Apply([], Hints(BridgeIdKeys.TmdbId, "603"));

        var claim = Assert.Single(result.Claims);
        Assert.Equal("603", claim.Value);
        Assert.Equal(ClaimConfidence.BridgeId, claim.Confidence);
    }

    [Fact]
    public void Apply_NfoDisagreesWithFolderId_KeepsNeitherAsExact()
    {
        var folder = new ExtractedClaim { Key = BridgeIdKeys.TmdbId, Value = "1", Confidence = ClaimConfidence.BridgeId };

        var result = NfoClaimSeeder.Apply([folder], Hints(BridgeIdKeys.TmdbId, "2"));

        Assert.Empty(result.Claims);
        Assert.Equal([BridgeIdKeys.TmdbId], result.Conflicts);
    }

    [Fact]
    public void Apply_NfoAgreesWithFolderId_ChangesNothing()
    {
        var folder = new ExtractedClaim { Key = BridgeIdKeys.TmdbId, Value = "603", Confidence = ClaimConfidence.BridgeId };

        var result = NfoClaimSeeder.Apply([folder], Hints(BridgeIdKeys.TmdbId, "603"));

        Assert.Single(result.Claims);
        Assert.Empty(result.Conflicts);
    }

    [Fact]
    public void Apply_EpisodeNumbers_UsedOnlyWhenFileNameGaveNone()
    {
        var hints = Hints(BridgeIdKeys.TvdbId, "1", 2, 5);

        Assert.Contains(NfoClaimSeeder.Apply([], hints).Claims, c => c.Key == MetadataFieldConstants.EpisodeNumber && c.Value == "5");

        var named = new ExtractedClaim { Key = MetadataFieldConstants.EpisodeNumber, Value = "3", Confidence = 0.55 };
        Assert.DoesNotContain(NfoClaimSeeder.Apply([named], hints).Claims, c => c.Key == MetadataFieldConstants.SeasonNumber);
    }
}
