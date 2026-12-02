using MediaEngine.Application.PlayerConveniences;

namespace MediaEngine.Application.Tests;

/// <summary>The plain words every client shows for an audio or subtitle track (spec player-conveniences D6).</summary>
public sealed class TrackNamingTests
{
    [Fact]
    public void AnAudioTrack_IsNamedByLanguageLayoutAndRole() =>
        Assert.Equal("English, 5.1, Commentary", TrackNaming.AudioName("eng", 6, "commentary", isExternal: false, ordinal: 1));

    [Fact]
    public void AnAudioTrackWithNoKnownLanguage_FallsBackToItsPosition() =>
        Assert.Equal("Audio 2, Stereo", TrackNaming.AudioName("und", 2, null, isExternal: false, ordinal: 1));

    [Fact]
    public void ASeparateAudioFile_SaysSo() =>
        Assert.Equal("Japanese, Stereo, Separate file", TrackNaming.AudioName("ja", 2, null, isExternal: true, ordinal: 0));

    [Fact]
    public void AnAudioDescriptionTrack_IsNamedInPlainWords() =>
        Assert.Equal("English, Audio description", TrackNaming.AudioName("en", null, "description", isExternal: false, ordinal: 0));

    [Fact]
    public void ASubtitleTrack_ListsForcedHearingImpairedAndPicture() =>
        Assert.Equal("French, Forced, Hearing impaired, Picture", TrackNaming.SubtitleName("fre", forced: true, hearingImpaired: true, isPicture: true, ordinal: 0));

    [Fact]
    public void ASubtitleTrackWithNoLanguage_FallsBackToItsPosition() =>
        Assert.Equal("Subtitles 3", TrackNaming.SubtitleName(null, forced: false, hearingImpaired: false, isPicture: false, ordinal: 2));

    [Theory]
    [InlineData(1, "Mono")]
    [InlineData(2, "Stereo")]
    [InlineData(6, "5.1")]
    [InlineData(8, "7.1")]
    [InlineData(4, "4 channels")]
    public void AChannelCount_BecomesALayoutName(int channels, string expected) =>
        Assert.Equal(expected, TrackNaming.ChannelLayout(channels));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void AMissingChannelCount_HasNoLayout(int? channels) => Assert.Null(TrackNaming.ChannelLayout(channels));

    [Theory]
    [InlineData("Director's Commentary", false, false, "commentary")]
    [InlineData("Audio Description", false, false, "description")]
    [InlineData("Main", true, false, "commentary")]
    [InlineData("Main", false, true, "description")]
    public void ATrackTitleOrFlag_SaysWhatTheTrackIsFor(string title, bool commentary, bool description, string expected) =>
        Assert.Equal(expected, TrackNaming.RoleOf(title, commentary, description));

    [Fact]
    public void AnOrdinaryTrack_HasNoRole() => Assert.Null(TrackNaming.RoleOf("Surround", false, false));

    [Fact]
    public void AWordThatOnlyLooksLikeALanguage_IsNotAKnownLanguage() => Assert.Null(TrackNaming.KnownLanguageName("commentary"));
}
