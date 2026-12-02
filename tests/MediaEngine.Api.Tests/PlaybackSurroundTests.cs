using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Tests;

/// <summary>Surround is never downmixed when the player can play it, and sound a player cannot play is converted to the best format it accepts (hdr-and-surround spec D3, WP4).</summary>
public sealed class PlaybackSurroundTests
{
    private static PlaybackProfileDto Player(params string[] audio) =>
        PlaybackCapabilitiesService.ProfileFor("web") with { SupportedVideoCodecs = ["h264", "hevc"], SupportedAudioCodecs = audio };

    private static PlaybackDecision Decide(string audioCodec, int channels, PlaybackProfileDto profile, int? deviceChannels = null, bool stereoOnly = false) =>
        PlaybackLadder.Decide(new PlaybackLadderInput(
            ".mkv",
            profile,
            new MediaProbeResult { VideoCodec = "h264", AudioCodec = audioCodec, Channels = channels, Height = 1080 },
            StereoOnly: stereoOnly,
            MaxAudioChannels: deviceChannels));

    [Fact]
    public void DtsSurround_ForAPlayerThatPlaysDolbyDigitalPlus_IsConvertedToDolbyDigitalPlusWithItsChannelsKept()
    {
        var decision = Decide("dts", 8, Player("aac", "eac3", "ac3"));

        Assert.Equal(PlaybackRungs.ConvertSound, decision.Rung);
        Assert.True(decision.CopyVideo);
        Assert.Equal("eac3", decision.Conversion.Codec);
        Assert.True(decision.Conversion.KeepsSurround);
        Assert.Contains("audio converted to Dolby Digital Plus 5.1", decision.FullReason);
    }

    [Fact]
    public void TrueHdSurround_ForAPlayerThatPlaysOnlyDolbyDigital_IsConvertedToDolbyDigitalBeforeStereo()
    {
        var decision = Decide("truehd", 8, Player("aac", "ac3"));

        Assert.Equal("ac3", decision.Conversion.Codec);
        Assert.Contains("audio converted to Dolby Digital 5.1", decision.FullReason);
    }

    [Fact]
    public void DolbyDigitalPlusIsPreferredOverDolbyDigitalWhenBothAreAccepted() =>
        Assert.Equal("eac3", AudioConversion.Choose(Player("ac3", "eac3"), 6, null, stereoOnly: false).Codec);

    [Fact]
    public void Surround_ForAPlayerThatPlaysNeitherDolbyFormatAndReportsNoChannels_FallsBackToAacStereo()
    {
        var decision = Decide("dts", 6, Player("aac", "mp3"));

        Assert.Equal(PlaybackRungs.ConvertSound, decision.Rung);
        Assert.Equal(AudioConversion.StereoAac, decision.Conversion);
        Assert.DoesNotContain(" to ", decision.FullReason[decision.FullReason.IndexOf("audio converted", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Surround_ForAPlayerThatPlaysNeitherDolbyFormatButReportsSixChannels_IsConvertedToAacSurround()
    {
        var decision = Decide("dts", 6, Player("aac", "mp3"), deviceChannels: 6);

        Assert.Equal("aac", decision.Conversion.Codec);
        Assert.Equal(6, decision.Conversion.MaxChannels);
    }

    [Fact]
    public void StereoOnly_ConvertsToAacStereoEvenWhenThePlayerPlaysDolbyDigitalPlus()
    {
        var decision = Decide("dts", 6, Player("aac", "eac3"), stereoOnly: true);

        Assert.Equal(AudioConversion.StereoAac, decision.Conversion);
        Assert.Empty(decision.CopyAudioCodecs);
    }

    [Fact]
    public void StereoSound_IsConvertedToAacStereoNotToDolbyDigitalPlus() =>
        Assert.Equal(AudioConversion.StereoAac, Decide("dts", 2, Player("aac", "eac3")).Conversion);

    [Fact]
    public void DolbyDigitalPlusSurround_ForAPlayerThatPlaysIt_IsCopiedNotConverted()
    {
        var decision = Decide("eac3", 6, Player("aac", "eac3"));

        Assert.Equal(PlaybackRungs.Repackage, decision.Rung);
        Assert.Contains("eac3", decision.CopyAudioCodecs);
    }

    [Fact]
    public void AnEightChannelSource_IsMixedDownToTheSixChannelsDolbyDigitalPlusCarries()
    {
        var arguments = new AudioConversion("eac3", 6).Arguments(8);

        Assert.Equal(["-c:a", "eac3", "-b:a", "768k", "-ac", "6"], arguments);
    }

    [Fact]
    public void ASixChannelSource_KeepsItsSixChannels() =>
        Assert.Equal(["-c:a", "ac3", "-b:a", "640k", "-ac", "6"], new AudioConversion("ac3", 6).Arguments(6));

    [Fact]
    public void ATrackOfUnknownWidth_IsNeverSqueezedToStereoByAGuess() =>
        Assert.DoesNotContain("-ac", new AudioConversion("eac3", 6).Arguments(null));

    [Fact]
    public void AacStereoConversion_KeepsTheOldArguments() =>
        Assert.Equal(["-c:a", "aac", "-b:a", "160k", "-ac", "2"], AudioConversion.StereoAac.Arguments(6));

    [Fact]
    public void AStereoTrackInASurroundConversion_IsConvertedToAacStereo() =>
        Assert.Equal(AudioConversion.StereoAac, new AudioConversion("eac3", 6).ForTrack(2));

    [Fact]
    public void TheSourceChannelsOfATrack_ComeFromItsOwnStreamThenFromTheFirstTrackFact()
    {
        var probe = new MediaProbeResult
        {
            Channels = 8,
            AudioStreams = [new MediaProbeAudioStream(0, "truehd", "en", true), new MediaProbeAudioStream(1, "ac3", "en", false, 2)],
        };

        Assert.Equal(8, AudioConversion.SourceChannels(probe, 0));
        Assert.Equal(2, AudioConversion.SourceChannels(probe, 1));
        Assert.Null(AudioConversion.SourceChannels(probe, 2));
    }

    [Fact]
    public void ThePlaybackInformation_CarriesTheRealPictureAndSoundLabels()
    {
        var probe = new MediaProbeResult
        {
            ColorTransfer = "smpte2084",
            HdrFormat = "Dolby Vision",
            AudioCodec = "truehd",
            AudioFormat = "Dolby Atmos",
            AudioChannelLayout = "7.1.4",
        };

        var technical = PlaybackCapabilitiesService.BuildTechnicalInfo(".mkv", probe, "A.mkv");

        Assert.Equal("Dolby Vision", technical.ColorFormat);
        Assert.Equal("Dolby Atmos", technical.AudioFormat);
        Assert.Equal("7.1.4", technical.ChannelLayout);
    }

    [Fact]
    public void ThePlaybackInformation_ForFactsStoredBeforeTheRangeWasNamed_StillReadsHdr10FromTheTransfer()
    {
        var technical = PlaybackCapabilitiesService.BuildTechnicalInfo(".mkv", new MediaProbeResult { ColorTransfer = "smpte2084" }, "A.mkv");

        Assert.Equal("HDR10", technical.ColorFormat);
        Assert.Null(technical.AudioFormat);
        Assert.Null(technical.ChannelLayout);
    }

    [Theory]
    [InlineData("Dolby Vision", "bt709", true)]
    [InlineData("HDR10+", "smpte2084", true)]
    [InlineData("HLG", "arib-std-b67", true)]
    [InlineData("SDR", "bt709", false)]
    [InlineData(null, "smpte2084", true)]
    [InlineData(null, "bt709", false)]
    [InlineData(null, null, false)]
    public void AllowHdrOff_TreatsEveryHdrKindAsHdr(string? range, string? transfer, bool expected) =>
        Assert.Equal(expected, PlaybackChoiceRules.IsHdr(new MediaProbeResult { HdrFormat = range, ColorTransfer = transfer }));
}
