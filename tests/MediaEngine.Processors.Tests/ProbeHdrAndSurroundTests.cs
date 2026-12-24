using System.Reflection;
using MediaEngine.Domain.Models;
using MediaEngine.Processors;

namespace MediaEngine.Processors.Tests;

/// <summary>What ffprobe's stream listing becomes in the stored technical facts: picture range and sound format (hdr-and-surround spec WP1).</summary>
public sealed class ProbeHdrAndSurroundTests
{
    private static MediaProbeResult Parse(string json)
    {
        var parser = typeof(FFmpegService).GetMethod("ParseProbeJson", BindingFlags.NonPublic | BindingFlags.Static);
        return Assert.IsType<MediaProbeResult>(parser!.Invoke(null, [json, "movie.mkv"]));
    }

    [Fact]
    public void ReplayGainComesFromTheContainerOrFirstAudioStream()
    {
        var result = Parse("""
            {"format":{"size":"4096","tags":{"REPLAYGAIN_TRACK_GAIN":"-6.25 dB"}},
             "streams":[{"codec_type":"audio","codec_name":"flac","tags":{"replaygain_album_gain":"+1.50 db"}}]}
            """);
        Assert.Equal(-6.25, result.TrackGainDb);
        Assert.Equal(1.5, result.AlbumGainDb);
        Assert.Null(Parse("""{"format":{"size":"4096","tags":{"REPLAYGAIN_TRACK_GAIN":"NaN"}}}""").TrackGainDb);
    }

    private static string Video(string transfer, string sideData = "") => $$"""
        {
          "format": { "duration": "60", "size": "4096" },
          "streams": [
            { "codec_type": "video", "codec_name": "hevc", "width": 3840, "height": 2160, "pix_fmt": "yuv420p10le", "color_transfer": "{{transfer}}", "r_frame_rate": "24/1"{{sideData}} }
          ]
        }
        """;

    private static string Audio(string codec, string? profile, int channels, string layout) => $$"""
        {
          "format": { "duration": "60", "size": "4096" },
          "streams": [
            { "codec_type": "audio", "codec_name": "{{codec}}", {{(profile is null ? string.Empty : $"\"profile\": \"{profile}\",")}} "channels": {{channels}}, "channel_layout": "{{layout}}", "sample_rate": "48000" }
          ]
        }
        """;

    [Theory]
    [InlineData("smpte2084", "HDR10")]
    [InlineData("arib-std-b67", "HLG")]
    [InlineData("bt709", "SDR")]
    public void ParseProbeJson_NamesThePictureRangeFromTheTransferCharacteristic(string transfer, string expected) =>
        Assert.Equal(expected, Parse(Video(transfer)).HdrFormat);

    [Fact]
    public void ParseProbeJson_AnHdr10PictureWithDynamicMetadataIsHdr10Plus()
    {
        var sideData = """, "side_data_list": [ { "side_data_type": "HDR Dynamic Metadata SMPTE2094-40 (HDR10+)" } ]""";

        Assert.Equal("HDR10+", Parse(Video("smpte2084", sideData)).HdrFormat);
    }

    [Fact]
    public void ParseProbeJson_ADolbyVisionLayerWithAnHdr10BaseIsDolbyVisionAndKeepsItsProfile()
    {
        var sideData = """, "side_data_list": [ { "side_data_type": "DOVI configuration record", "dv_profile": 8, "dv_bl_signal_compatibility_id": 1 } ]""";

        var probe = Parse(Video("smpte2084", sideData));

        Assert.Equal("Dolby Vision", probe.HdrFormat);
        Assert.Equal(8, probe.DolbyVisionProfile);
        Assert.Equal(1, probe.DolbyVisionBaseCompatibility);
    }

    [Fact]
    public void ParseProbeJson_ADolbyVisionPictureWithNoNamedTransferIsStillDolbyVision()
    {
        var sideData = """, "side_data_list": [ { "side_data_type": "DOVI configuration record", "dv_profile": 5, "dv_bl_signal_compatibility_id": 0 } ]""";

        var probe = Parse(Video("unknown", sideData));

        Assert.Equal("Dolby Vision", probe.HdrFormat);
        Assert.Equal(5, probe.DolbyVisionProfile);
        Assert.Equal(0, probe.DolbyVisionBaseCompatibility);
    }

    [Fact]
    public void ParseProbeJson_APlainPictureHasNoDolbyVisionFacts()
    {
        var probe = Parse(Video("bt709"));

        Assert.Null(probe.DolbyVisionProfile);
        Assert.Null(probe.DolbyVisionBaseCompatibility);
    }

    [Fact]
    public void ParseProbeJson_AFileWithNoPictureHasNoRange() =>
        Assert.Null(Parse(Audio("flac", null, 2, "stereo")).HdrFormat);

    [Theory]
    [InlineData("truehd", "Dolby TrueHD + Dolby Atmos", 8, "7.1", "Dolby Atmos", "7.1")]
    [InlineData("truehd", null, 8, "7.1", "Dolby TrueHD", "7.1")]
    [InlineData("eac3", "Dolby Digital Plus + Dolby Atmos", 6, "5.1(side)", "Dolby Atmos", "5.1")]
    [InlineData("eac3", null, 6, "5.1(side)", "Dolby Digital Plus", "5.1")]
    [InlineData("dts", "DTS-HD MA + DTS:X", 8, "7.1", "DTS:X", "7.1")]
    [InlineData("dts", "DTS-HD MA", 6, "5.1(side)", "DTS-HD Master Audio", "5.1")]
    [InlineData("dts", "DTS-HD HRA", 6, "5.1", "DTS-HD High Resolution Audio", "5.1")]
    [InlineData("dts", "DTS", 6, "5.1", "DTS", "5.1")]
    [InlineData("ac3", null, 2, "stereo", "Dolby Digital", "2.0")]
    public void ParseProbeJson_NamesTheSoundFormatAndLayout(string codec, string? profile, int channels, string layout, string expectedFormat, string expectedLayout)
    {
        var probe = Parse(Audio(codec, profile, channels, layout));

        Assert.Equal(expectedFormat, probe.AudioFormat);
        Assert.Equal(expectedLayout, probe.AudioChannelLayout);
        Assert.Equal(channels, probe.Channels);
        Assert.Equal(channels, Assert.Single(probe.AudioStreams).Channels);
    }

    [Fact]
    public void ParseProbeJson_AnOrdinaryCodecHasNoSpecialFormatName()
    {
        var probe = Parse(Audio("aac", "LC", 2, "stereo"));

        Assert.Null(probe.AudioFormat);
        Assert.Equal("2.0", probe.AudioChannelLayout);
    }
}
