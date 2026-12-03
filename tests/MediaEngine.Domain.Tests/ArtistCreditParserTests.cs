using MediaEngine.Domain.Services;

namespace MediaEngine.Domain.Tests;

/// <summary>Who a song is credited to (spec music-similar-songs-and-radio D6): several artists, main and featured, shown as "Artist feat. Artist".</summary>
public sealed class ArtistCreditParserTests
{
    [Fact]
    public void AFeaturedArtist_IsCreditedAsFeatured_AndShownAfterFeat()
    {
        var credits = ArtistCreditParser.Parse("Daft Punk feat. Pharrell Williams & Nile Rodgers");

        Assert.Equal([("Daft Punk", ArtistCreditRole.Main), ("Pharrell Williams", ArtistCreditRole.Featured), ("Nile Rodgers", ArtistCreditRole.Featured)],
            credits.Select(credit => (credit.Name, credit.Role)).ToArray());
        Assert.Equal("Daft Punk feat. Pharrell Williams & Nile Rodgers", ArtistCreditParser.FormatDisplay(credits));
    }

    [Theory]
    [InlineData("Song Artist ft. Guest", "Song Artist feat. Guest")]
    [InlineData("Song Artist featuring Guest", "Song Artist feat. Guest")]
    [InlineData("Song Artist (feat. Guest)", "Song Artist feat. Guest")]
    [InlineData("Song Artist [ft. Guest]", "Song Artist feat. Guest")]
    public void EveryWayOfWritingFeaturing_ReadsTheSame(string text, string expected) =>
        Assert.Equal(expected, ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse(text)));

    [Theory]
    [InlineData("Simon & Garfunkel")]
    [InlineData("Earth, Wind & Fire")]
    [InlineData("Tyler, The Creator")]
    [InlineData("AC/DC")]
    public void ABandNameWithAnAmpersandCommaOrSlash_IsNeverSplit(string band)
    {
        var credit = Assert.Single(ArtistCreditParser.Parse(band));

        Assert.Equal(band, credit.Name);
        Assert.Equal(ArtistCreditRole.Main, credit.Role);
    }

    [Fact]
    public void SeveralEntriesOfTheArtistField_AreSeveralMainArtists_ReadAsAList()
    {
        Assert.Equal("Drake & Rihanna", ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse(["Drake", "Rihanna"])));
        Assert.Equal("A, B & C", ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse(["A", "B", "C"])));
    }

    [Fact]
    public void MainArtistsWrittenInOneTextWithASemicolon_AreSplit()
    {
        var credits = ArtistCreditParser.Parse("Calvin Harris; Dua Lipa");

        Assert.Equal(["Calvin Harris", "Dua Lipa"], credits.Select(credit => credit.Name).ToArray());
        Assert.All(credits, credit => Assert.Equal(ArtistCreditRole.Main, credit.Role));
    }

    [Fact]
    public void ANameCreditedTwice_IsListedOnce_AndBlankEntriesAreIgnored()
    {
        var credits = ArtistCreditParser.Parse(["Beyonce", " ", null, "beyonce", "Beyonce feat. Jay-Z"]);

        Assert.Equal(["Beyonce", "Jay-Z"], credits.Select(credit => credit.Name).ToArray());
    }

    [Fact]
    public void NoCredits_ShowNothing() =>
        Assert.Equal(string.Empty, ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse([])));

    [Fact]
    public void EveryCreditedName_ComesBackMainArtistsFirst() =>
        Assert.Equal(["Main", "Guest"], ArtistCreditParser.Names(ArtistCreditParser.Parse(["Main feat. Guest"])));
}

/// <summary>Browsing by artist lists a song under every credited artist (spec music-similar-songs-and-radio D6).</summary>
public sealed class CreditedArtistGroupingTests
{
    private sealed record Song(string Title, string? Artist);

    [Fact]
    public void ASongWithTwoCreditedArtists_IsListedUnderBoth_AndAFeaturedArtistToo()
    {
        Song[] songs =
        [
            new("Get Lucky", "Daft Punk feat. Pharrell Williams"),
            new("Happy", "Pharrell Williams"),
            new("Around the World", "Daft Punk"),
            new("Duet", "Drake; Rihanna"),
        ];

        var groups = CreditedArtistGrouping.GroupByArtist(songs, song => song.Artist).ToDictionary(group => group.Key, group => group.Select(song => song.Title).ToArray());

        Assert.Equal(["Get Lucky", "Around the World"], groups["Daft Punk"]);
        Assert.Equal(["Get Lucky", "Happy"], groups["Pharrell Williams"]);
        Assert.Equal(["Duet"], groups["Drake"]);
        Assert.Equal(["Duet"], groups["Rihanna"]);
    }

    [Fact]
    public void ArtistNamesDifferingOnlyByCase_AreOneArtist_AndSongsWithoutAnArtistAreLeftOut()
    {
        Song[] songs = [new("A", "BEYONCE"), new("B", "beyonce"), new("C", null), new("D", "  ")];

        var group = Assert.Single(CreditedArtistGrouping.GroupByArtist(songs, song => song.Artist));

        Assert.Equal(["A", "B"], group.Select(song => song.Title).ToArray());
    }
}
