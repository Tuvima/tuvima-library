using MediaEngine.Domain;
using MediaEngine.Domain.Entities;
using MediaEngine.Providers.Workers.Retail;

namespace MediaEngine.Providers.Tests;

public sealed class RetailSearchEvidenceTests
{
    [Theory]
    [InlineData("Monday's Song", "Monday’s Song", "Monday's Song")]
    [InlineData("“Light”", "\"Light\"", "“Light”")]
    [InlineData("Monday's Song", "Monday’s Song (Live)", "Monday’s Song (Live)")]
    [InlineData("Moon", "Moonlight", "Moonlight")]
    public void RestartKeepsTheOriginalQueryForEquivalentTypographyOnly(string local, string scored, string expected)
    {
        var canonical = new CanonicalValue { Key = "title", Value = scored, WinningProviderId = WellKnownProviders.MusicBrainz };
        var file = new MetadataClaim { ProviderId = WellKnownProviders.LocalProcessor, ClaimKey = "title", ClaimValue = local };
        Assert.Equal(expected, RetailFileHints.SearchValue(canonical, [file]));
        Assert.Equal(scored, canonical.Value);
        Assert.Equal(local, file.ClaimValue);

        file.IsCurrent = false;
        Assert.Equal(scored, RetailFileHints.SearchValue(canonical, [file]));
        file.IsCurrent = true;
        var locked = new MetadataClaim { ClaimKey = "title", ClaimValue = scored, IsUserLocked = true };
        Assert.Equal(scored, RetailFileHints.SearchValue(canonical, [file, locked]));
        canonical.WinningProviderId = WellKnownProviders.UserManual;
        Assert.Equal(scored, RetailFileHints.SearchValue(canonical, [file]));
    }
}
