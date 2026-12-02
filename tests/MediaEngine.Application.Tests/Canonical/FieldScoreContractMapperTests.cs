using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Tests;

/// <summary>Pins how a retail match's field scores are handed to the Dashboard (pinned before the Canonical area moved, health pass WP25).</summary>
public sealed class FieldScoreContractMapperTests
{
    [Fact]
    public void NoScores_StayNull_SoTheContractOmitsThem()
    {
        Assert.Null(Canonical.FieldScoreContractMapper.Map(null));
    }

    [Fact]
    public void EachScoreCarriesEveryFieldAcross_InTheSameOrder()
    {
        var rows = new[]
        {
            new RetailFieldScore("title", "Title", 0.9, 1.0, false, "required", 0.9, "ignore", "match", "Dune", "Dune"),
            new RetailFieldScore("year", "Year", null, 0.5, true, "suggested", 0.0, "neutral", "unknown", null, "1965"),
        };

        var mapped = Canonical.FieldScoreContractMapper.Map(rows)!;

        Assert.Equal(["title", "year"], mapped.Select(item => item.Key));
        var first = mapped[0];
        Assert.Equal("Title", first.Label);
        Assert.Equal(0.9, first.Score);
        Assert.Equal(1.0, first.Weight);
        Assert.False(first.Missing);
        Assert.Equal("required", first.Role);
        Assert.Equal(0.9, first.Contribution);
        Assert.Equal("ignore", first.MissingPolicy);
        Assert.Equal("match", first.Verdict);
        Assert.Equal("Dune", first.LocalValue);
        Assert.Equal("Dune", first.CandidateValue);
        var second = mapped[1];
        Assert.Null(second.Score);
        Assert.True(second.Missing);
        Assert.Null(second.LocalValue);
        Assert.Equal("1965", second.CandidateValue);
    }
}
