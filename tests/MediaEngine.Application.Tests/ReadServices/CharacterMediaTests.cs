using MediaEngine.Application.ReadServices;
using MediaEngine.Domain.Services;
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
    public void AccentVariantsAndActionsRequireIndependentCues()
    {
        var id = Guid.NewGuid();
        var index = new CharacterTextIndex([(id, "Élodie Caron")]);
        index.Add("They remembered Elodie.", 1);
        index.Add("If Elodie stepped forward, they would see.", 2);
        index.Add("Elodie turned. Élodie smiled.", 7);
        var first = Assert.Single(index.Results());
        Assert.Equal(1, first.Mention);
        Assert.Equal(7, first.Speech);
        Assert.Null(first.Appearance);
        index.Add("Wait, murmured Élodie.", 13);
        Assert.Equal(13, Assert.Single(index.Results()).Appearance);
    }

    [Fact]
    public void FoldedNamesAndFamiliarNamesMustBeUnique()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var index = new CharacterTextIndex([(a, "René Vega"), (b, "Rene Stone"), (a, "Ren"), (b, "Ren")]);
        index.Add("René smiled. Ren said hello.", 4);
        Assert.Empty(index.Results());
        index.Add("Rene Vega stepped aboard.", 7);
        Assert.Equal(a, Assert.Single(index.Results()).Person);
    }

    [Fact]
    public void FamiliarNameNeedsAnExplicitIdentityAndSubtitleActionsRemainMentions()
    {
        var person = Guid.NewGuid();
        var index = new CharacterTextIndex([(person, "Alexandra Diaz"), (person, "Ali")]);
        index.Add("Ali stood up.", 3, subtitles: true);
        index.Add("Ali spoke.", 8, subtitles: true);
        Assert.Null(Assert.Single(index.Results()).Speech);
        index.Add("Ali sprang forward.", 10);
        index.Add("Ali got up.", 11);
        Assert.Equal(11, Assert.Single(index.Results()).Appearance);
        var absent = new CharacterTextIndex([(person, "Alexandra Diaz")]);
        absent.Add("Ali spoke.", 8);
        Assert.Empty(absent.Results());
    }

    [Fact]
    public void NarrationVariantNeedsDialogueAndPriorExactContextAndCannotClaimAnotherIdentity()
    {
        var person = Guid.NewGuid();
        var friend = Guid.NewGuid();
        (Guid, string)[] cast = [(person, "William Vega"), (person, "Willy"), (friend, "Alex Stone")];
        var index = new CharacterTextIndex(cast, narration: true);
        index.Add("Waly said goodbye.", 1);
        Assert.Empty(index.Results());
        index.Add("Alex remembered Waly.", 2);
        index.Add("Waly smiled.", 3);
        Assert.DoesNotContain(index.Results(), h => h.Person == person);
        index.Add("Waly whispered.", 4);
        Assert.Null(Assert.Single(index.Results(), h => h.Person == person).Appearance);
        index.Add("Wait, said Waly.", 5);
        Assert.Equal(5, Assert.Single(index.Results(), h => h.Person == person).Appearance);

        var other = Guid.NewGuid();
        var explicitName = new CharacterTextIndex([.. cast, (other, "Waly Moss")], narration: true);
        explicitName.Add("Alex stopped. Waly said hello.", 8);
        Assert.DoesNotContain(explicitName.Results(), h => h.Person == person);
        Assert.Contains(explicitName.Results(), h => h.Person == other);
        var prose = new CharacterTextIndex(cast);
        prose.Add("Alex stopped. Waly said hello.", 8);
        Assert.DoesNotContain(prose.Results(), h => h.Person == person);
    }

    [Fact]
    public void FullSingleNameCanSpeakWithoutTakingCreditForItsLongerNamesake()
    {
        var shortName = Guid.NewGuid();
        var full = Guid.NewGuid();
        var index = new CharacterTextIndex([(shortName, "Jasper"), (full, "Jasper Vale")]);
        index.Add("A portrait of Jasper.", 1);
        Assert.Empty(index.Results());
        index.Add("Jasper Vale nodded. Jasper smiled.", 2);
        Assert.Equal(full, Assert.Single(index.Results()).Person);
        index.Add("Jasper whispered.", 4);
        index.Add("Yes, replied Jasper.", 8);
        var hit = Assert.Single(index.Results(), h => h.Person == shortName);
        Assert.Equal(4, hit.Mention);
        Assert.Equal(8, hit.Appearance);
        Assert.Null(Assert.Single(index.Results(), h => h.Person == full).Appearance);
    }

    [Fact]
    public void SharedFragmentsNeedAPrecedingUncontestedFullNameInTheSamePassage()
    {
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var index = new CharacterTextIndex([(one, "Andrea Reed"), (two, "Robin Reed")]);
        index.Add("Reed spoke. Andrea Reed paused.", 1);
        index.Add("Reed spoke.", 2);
        index.Add("Andrea Reed paused. Robin Reed arrived. Reed spoke.", 3);
        Assert.All(index.Results(), h => Assert.Null(h.Speech));
        index.Add("Robin Reed paused. Reed asked why.", 4);
        Assert.Equal(4, Assert.Single(index.Results(), h => h.Person == two).Speech);
        Assert.Null(Assert.Single(index.Results(), h => h.Person == one).Speech);
    }

    [Fact]
    public void SpokenVowelVariantNeedsAnImmediateMatchingResponseAndUniqueRoster()
    {
        var id = Guid.NewGuid();
        var index = new CharacterTextIndex([(id, "Lúcia")], narration: true);
        index.Add("Stand, Lecia!", 1000);
        Assert.Empty(index.Results());
        index.Add("She stood up.", 3500);
        var hit = Assert.Single(index.Results());
        Assert.Equal(3500, hit.Mention);
        Assert.Equal(3500, hit.Appearance);
        Assert.Null(hit.Speech);
        var ambiguous = new CharacterTextIndex([(id, "Lúcia"), (Guid.NewGuid(), "Lacia")], narration: true);
        ambiguous.Add("Stand, Lecia!", 1000);
        ambiguous.Add("She stood up.", 2000);
        Assert.Empty(ambiguous.Results());
    }

    [Theory]
    [InlineData("She waited.", 2000)]
    [InlineData("She stood up.", 15000)]
    [InlineData("A stranger stood up.", 2000)]
    public void UnconfirmedCommandsDontAssignSimilarNames(string response, int end)
    {
        var index = new CharacterTextIndex([(Guid.NewGuid(), "Lúcia")], narration: true);
        index.Add("Stand, Lecia!", 1000);
        index.Add(response, end);
        Assert.Empty(index.Results());
    }

    [Fact]
    public void AMeetingNeedsAPersonAndIndependentEvidence()
    {
        var index = new CharacterTextIndex([(Guid.NewGuid(), "Clara")]);
        index.Add("Clara met the deadline.", 1);
        Assert.Null(Assert.Single(index.Results()).Speech);
        index.Add("Clara wondered why.", 2);
        index.Add("Clara met Elena at the door.", 3);
        Assert.Equal(3, Assert.Single(index.Results()).Appearance);
    }

    [Fact]
    public void PublisherTeasersDoNotCountAsBookEvidence()
    {
        Assert.Matches(CharacterMediaReader.Supplement(), "s006-Teaser-01");
        Assert.Matches(CharacterMediaReader.Preview(), "Read on for an excerpt from the sequel");
        Assert.DoesNotMatch(CharacterMediaReader.Supplement(), "s003-Chapter-001");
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
    public void TwoPartsRequireIndependentReachedCuesWithinOneRecording()
    {
        var selected = Guid.NewGuid();
        CharacterMediaRepository.FileRow Part(string recording) =>
            new() { SelectedAssetId = selected, AssetId = Guid.NewGuid(), Recording = recording };
        var speakers = new CharacterMediaReader.RecordingSpeakers();
        var first = Part("one");
        var second = Part("one");
        var hit = new CharacterTextIndex.Hit(Guid.NewGuid(), 1000, null, 2000);
        Assert.False(speakers.Appears(first, hit, 1999));
        Assert.False(speakers.Appears(second, hit, 2000));
        Assert.False(speakers.Appears(second, hit, 3000));
        Assert.False(speakers.Appears(Part("other"), hit, 2000));
        Assert.False(speakers.Appears(first, hit with { Speech = null }, 3000));
        Assert.True(speakers.Appears(first, hit, 2000));
    }

    [Fact]
    public void ARepeatedSampleDoesNotUnlockAnAppearance()
    {
        var person = Guid.NewGuid();
        var first = new CharacterTextIndex.Hit(person, 4000, null, 7000);
        var repeat = Assert.Single(CharacterTextIndex.MergeSamples([first, first]));
        Assert.Null(repeat.Appearance);
        var later = new CharacterTextIndex.Hit(person, 60000, 70000, 63000);
        var result = Assert.Single(CharacterTextIndex.MergeSamples([repeat, later]));
        Assert.Equal(4000, result.Mention);
        Assert.Equal(63000, result.Appearance);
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
