using MediaEngine.Application.Display;

namespace MediaEngine.Application.Tests;

/// <summary>
/// The small rules the Dashboard's lanes and the activity record share: which lane a kind of media sits in, and how a kind is
/// named on screen. Pinned in the health pass before the helper moved into the Application module (D8): it had no direct tests,
/// only the ones that reached it through the display composer.
/// </summary>
public sealed class DisplayMediaRulesTests
{
    [Theory]
    [InlineData("watch", "watch")]
    [InlineData("  READ ", "read")]
    [InlineData("Listen", "listen")]
    [InlineData("music", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void ALane_IsKnownOnlyWhenItIsWatchReadOrListen(string? lane, string? expected)
    {
        Assert.Equal(expected, DisplayMediaRules.NormalizeLane(lane));
    }

    [Theory]
    [InlineData("Movies", "Movie")]
    [InlineData("TV", "TV")]
    [InlineData("Videos", "Video")]
    [InlineData("Books", "Book")]
    [InlineData("Comics", "Comic")]
    [InlineData("Audiobooks", "Audiobook")]
    [InlineData("Music", "Music")]
    public void AMediaType_HasOneOnScreenKind(string mediaType, string kind)
    {
        Assert.Equal(kind, DisplayMediaRules.NormalizeDisplayKind(mediaType));
    }

    [Theory]
    [InlineData("Movies", "Movies")]
    [InlineData("Movie", "Movies")]
    [InlineData("TV", "TV")]
    [InlineData("Videos", "Videos")]
    [InlineData("Books", "Books")]
    [InlineData("Comics", "Comics")]
    [InlineData("Audiobooks", "Audiobooks")]
    [InlineData("Music", "Music")]
    public void AMediaType_IsStoredUnderOneName(string mediaType, string stored)
    {
        Assert.Equal(stored, DisplayMediaRules.NormalizeMediaType(mediaType));
    }

    [Theory]
    [InlineData("Movies", true, false, false)]
    [InlineData("TV", true, false, false)]
    [InlineData("Videos", true, false, false)]
    [InlineData("Books", false, true, false)]
    [InlineData("Comics", false, true, false)]
    [InlineData("Music", false, false, true)]
    [InlineData("Audiobooks", false, false, true)]
    [InlineData("Photos", false, false, false)]
    public void EveryKind_SitsInAtMostOneLane(string mediaType, bool watch, bool read, bool listen)
    {
        Assert.Equal(watch, DisplayMediaRules.IsWatchKind(mediaType));
        Assert.Equal(read, DisplayMediaRules.IsReadKind(mediaType));
        Assert.Equal(listen, DisplayMediaRules.IsListenKind(mediaType));
    }

    [Fact]
    public void SplitValues_SplitsOnBarSemicolonAndComma_TrimsAndDropsRepeatsIgnoringCase()
    {
        Assert.Equal(["Drama", "Sci-Fi", "Horror"], DisplayMediaRules.SplitValues(" Drama | Sci-Fi;drama, Horror ,, "));
        Assert.Empty(DisplayMediaRules.SplitValues(null));
        Assert.Empty(DisplayMediaRules.SplitValues("  "));
    }

    [Theory]
    [InlineData("Science Fiction", "science-fiction")]
    [InlineData("  Rock & Roll!! ", "rock-roll")]
    [InlineData("a--b", "a-b")]
    [InlineData("", "group")]
    [InlineData("***", "group")]
    public void StableKey_IsALowerCaseDashedName_OrGroupWhenNothingIsLeft(string value, string expected)
    {
        Assert.Equal(expected, DisplayMediaRules.StableKey(value));
    }

    [Fact]
    public void ParseDouble_ReadsANumber_AndAnswersNothingForAnythingElse()
    {
        Assert.Equal(7.5, DisplayMediaRules.ParseDouble("7.5"));
        Assert.Null(DisplayMediaRules.ParseDouble("seven"));
        Assert.Null(DisplayMediaRules.ParseDouble(null));
    }
}
