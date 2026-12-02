using MediaEngine.Application.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Tests;

/// <summary>Which audio and subtitles a film copy keeps (mobile versions spec D6).</summary>
public sealed class EncodeTrackSelectorTests
{
    private static MediaProbeAudioStream Track(int index, string? language, bool isDefault = false, string? title = null, bool commentary = false, bool descriptive = false) =>
        new(index, "ac3", language, isDefault, 6, title, commentary, descriptive);

    [Fact]
    public void TheTrackInTheProfilesLanguage_IsChosenOverTheOriginalLanguage()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "jpn", isDefault: true), Track(1, "eng")], new EncodeLanguages("English", "Japanese"));

        Assert.Equal(1, chosen?.Index);
    }

    [Fact]
    public void WithoutATrackInTheProfilesLanguage_TheFilmsOriginalLanguageIsChosen()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "eng", isDefault: true), Track(1, "jpn")], new EncodeLanguages("French", "Japanese"));

        Assert.Equal(1, chosen?.Index);
    }

    [Fact]
    public void WithNeitherLanguageAvailable_TheFirstOrdinaryTrackIsChosen()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "deu"), Track(1, "spa")], new EncodeLanguages("English", "Japanese"));

        Assert.Equal(0, chosen?.Index);
    }

    [Fact]
    public void ACommentaryTrack_IsSkippedEvenWhenItIsInTheProfilesLanguage()
    {
        var chosen = EncodeTrackSelector.ChooseAudio(
            [Track(0, "eng", title: "Director's Commentary", commentary: true), Track(1, "eng")],
            new EncodeLanguages("English", null));

        Assert.Equal(1, chosen?.Index);
    }

    [Fact]
    public void ATrackTitledCommentaryWithoutTheFlag_IsSkippedAsWell()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "eng", title: "Commentary with the writers"), Track(1, "eng")], new EncodeLanguages(null, null));

        Assert.Equal(1, chosen?.Index);
    }

    [Fact]
    public void AnAudioDescriptionTrack_IsSkippedWhenAnOrdinaryOneExists()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "eng", descriptive: true), Track(1, "eng")], new EncodeLanguages("English", null));

        Assert.Equal(1, chosen?.Index);
    }

    [Fact]
    public void WhenEveryTrackIsACommentary_OneOfThemIsStillKept()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "eng", commentary: true)], new EncodeLanguages("English", null));

        Assert.Equal(0, chosen?.Index);
    }

    [Fact]
    public void ALanguageWrittenAsACodeOrAName_MatchesTheSameLanguage()
    {
        var chosen = EncodeTrackSelector.ChooseAudio([Track(0, "jpn"), Track(1, "en")], new EncodeLanguages("eng", null));

        Assert.Equal(1, chosen?.Index);
    }

    [Fact]
    public void AFileWithoutAudio_HasNoTrackToKeep()
    {
        Assert.Null(EncodeTrackSelector.ChooseAudio([], new EncodeLanguages("English", null)));
    }

    [Fact]
    public void ForcedOnlySubtitles_AreNotKeptAsSideFiles()
    {
        var probe = new MediaProbeResult
        {
            AudioStreams = [Track(0, "eng")],
            SubtitleStreams =
            [
                new EmbeddedSubtitleStream(2, "subrip", "eng", IsForced: true, IsHearingImpaired: false),
                new EmbeddedSubtitleStream(3, "subrip", "eng", IsForced: false, IsHearingImpaired: true),
                new EmbeddedSubtitleStream(4, "subrip", "eng", IsForced: false, IsHearingImpaired: false),
            ],
        };

        var plan = EncodeTrackSelector.Plan(probe, new EncodeLanguages("English", null));

        var side = Assert.Single(plan.SideSubtitles);
        Assert.Equal(4, side.StreamIndex);
        Assert.Equal("eng", side.Language);
    }

    [Fact]
    public void WhenTheProfileAndOriginalLanguagesAreTheSame_OneSideFileIsMade()
    {
        var probe = new MediaProbeResult
        {
            AudioStreams = [Track(0, "eng")],
            SubtitleStreams = [new EmbeddedSubtitleStream(2, "webvtt", "eng", false, false)],
        };

        var plan = EncodeTrackSelector.Plan(probe, new EncodeLanguages("English", "English"));

        Assert.Single(plan.SideSubtitles);
    }

    [Fact]
    public void ASubtitleInAnotherLanguage_IsNotKept()
    {
        var probe = new MediaProbeResult
        {
            AudioStreams = [Track(0, "eng")],
            SubtitleStreams = [new EmbeddedSubtitleStream(2, "subrip", "fra", false, false)],
        };

        var plan = EncodeTrackSelector.Plan(probe, new EncodeLanguages("English", "English"));

        Assert.Empty(plan.SideSubtitles);
        Assert.Null(plan.BurnedSubtitleStreamIndex);
    }

    [Fact]
    public void WithoutAnInspection_NothingIsChosen()
    {
        var plan = EncodeTrackSelector.Plan(null, new EncodeLanguages("English", "English"));

        Assert.Null(plan.AudioIndex);
        Assert.Empty(plan.SideSubtitles);
        Assert.Null(plan.BurnedSubtitleStreamIndex);
    }

    [Fact]
    public void AForeignFilmWithNoTextSubtitle_BurnsInThePictureSubtitleOfTheProfileLanguage()
    {
        var probe = new MediaProbeResult
        {
            AudioStreams = [Track(0, "jpn")],
            SubtitleStreams =
            [
                new EmbeddedSubtitleStream(2, "hdmv_pgs_subtitle", "fra", false, false),
                new EmbeddedSubtitleStream(3, "hdmv_pgs_subtitle", "eng", false, false),
            ],
        };

        var plan = EncodeTrackSelector.Plan(probe, new EncodeLanguages("English", "Japanese"));

        Assert.Equal(3, plan.BurnedSubtitleStreamIndex);
    }

    [Fact]
    public void AutomaticCopiesWithNoProfileLanguage_NeverBurnInAPicture()
    {
        var probe = new MediaProbeResult
        {
            AudioStreams = [Track(0, "jpn")],
            SubtitleStreams = [new EmbeddedSubtitleStream(3, "hdmv_pgs_subtitle", "eng", false, false)],
        };

        var plan = EncodeTrackSelector.Plan(probe, new EncodeLanguages(null, "Japanese"));

        Assert.Null(plan.BurnedSubtitleStreamIndex);
    }
}
