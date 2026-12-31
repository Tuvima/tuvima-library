using MediaEngine.Application.ReadServices;
using MediaEngine.Storage;

namespace MediaEngine.Application.Tests;

public sealed class CharacterMediaTests
{
    private static CharacterTextIndex NewIndex() => new([(Guid.NewGuid(), "Jim Holden")]);

    [Fact]
    public void RepetitionIsNotParticipationAndFutureSpeechDoesNotBackdateIt()
    {
        var index = NewIndex();
        index.Add("They spoke of Holden and remembered Jim Holden.", 0);
        index.Add("Holden said hello. Holden replied.", 3);
        Assert.Null(Assert.Single(index.Results()).Appearance);
        index.Add("“Wait,” said Holden.", 5);
        var hit = Assert.Single(index.Results());
        Assert.Equal(0, hit.Mention);
        Assert.Equal(5, hit.Appearance);
    }

    [Fact]
    public void PublisherTeasersDoNotCountAsBookEvidence()
    {
        Assert.True(CharacterMediaReader.Supplement().IsMatch("s006-Teaser-01"));
        Assert.True(CharacterMediaReader.Preview().IsMatch("Read on for an excerpt from the sequel"));
        Assert.False(CharacterMediaReader.Supplement().IsMatch("s003-Chapter-001"));
    }

    [Fact]
    public void SharedSurnameAndSubstringAreNotIdentities()
    {
        var jim = Guid.NewGuid();
        var index = new CharacterTextIndex([(jim, "Jim Holden"), (Guid.NewGuid(), "Elise Holden")]);
        index.Add("Holden said hello to Holdensworth.", 1);
        Assert.Empty(index.Results());
        index.Add("Jim Holden asked a question.", 2);
        Assert.Equal(jim, Assert.Single(index.Results()).Person);
    }

    [Fact]
    public void UnlabeledSubtitlesAreOnlyMentions()
    {
        var index = NewIndex();
        index.Add("Holden said so.", 1200, true);
        index.Add("Holden replied.", 1500, true);
        Assert.Null(Assert.Single(index.Results()).Appearance);
        index.Add("[HOLDEN] Wait!", 2200, true);
        Assert.Equal(2200, Assert.Single(index.Results()).Appearance);
    }

    [Theory]
    [InlineData(0, "epubcfi(/6/8!/4)", -1)]
    [InlineData(50, null, -1)]
    [InlineData(50, "epubcfi(/6/3!/4)", -1)]
    [InlineData(50, "epubcfi(/6/2!/4)", -1)]
    [InlineData(50, "epubcfi(/6/8[chapter]!/4)", 2)]
    [InlineData(100, null, long.MaxValue)]
    public void OnlyEarlierSpineItemsCount(double percent, string? cfi, long expected)
    {
        var row = new CharacterMediaRepository.FileRow { Progress = percent, Cfi = cfi };
        Assert.Equal(expected, CharacterMediaReader.Through(row, true, false));
    }

    [Fact]
    public void MissingPositionDoesNotBorrowOtherProgress()
    {
        var row = new CharacterMediaRepository.FileRow { Progress = 75 };
        Assert.Equal(-1, CharacterMediaReader.Through(row, false, false));
        Assert.Equal(long.MaxValue, CharacterMediaReader.Through(row, false, true));
        row = new CharacterMediaRepository.FileRow { Progress = 1, Seconds = "3.25" };
        Assert.Equal(3250, CharacterMediaReader.Through(row, false, false));
    }
}
