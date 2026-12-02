using MediaEngine.Application.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Tests;

/// <summary>Every offline copy is 8-bit H.264 with normal colour, however the source was mastered (issue 1490).</summary>
public sealed class EncodeQueueArgumentsTests
{
    private static MediaProbeResult Source(string? transfer, string pixelFormat = "yuv420p10le", int height = 2160) => new()
    {
        Height = height,
        PixelFormat = pixelFormat,
        ColorTransfer = transfer,
    };

    [Theory]
    [InlineData("mobile-small", "scale=-2:540,format=yuv420p")]
    [InlineData("mobile-standard", "scale=-2:720,format=yuv420p")]
    [InlineData("something-else", "scale=-2:720,format=yuv420p")]
    public void ACopyOfA10BitSdrFilm_IsForcedTo8Bit(string profile, string filter)
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", profile, Source("bt709"));

        Assert.Contains($"-vf {filter} ", args);
        Assert.DoesNotContain("-color_trc", args);
    }

    [Theory]
    [InlineData("smpte2084")]
    [InlineData("arib-std-b67")]
    public void ACopyOfAnHdrFilm_IsToneMappedAndTaggedAsOrdinaryColour(string transfer)
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile-standard", Source(transfer));

        Assert.Contains(AdaptiveHlsService.BuildVideoFilter(720, transfer), args);
        Assert.Contains("tonemap=tonemap=hable", args);
        Assert.Contains("format=yuv420p", args);
        Assert.Contains("-color_primaries bt709 -color_trc bt709 -colorspace bt709", args);
    }

    [Fact]
    public void ACopyWhoseSourceIsNotKnown_StillComesOutAs8BitVideo()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile-small");

        Assert.Contains("-vf scale=-2:540,format=yuv420p ", args);
    }

    [Fact]
    public void TheTvCopyOfA10BitFilm_KeepsItsSizeButIsForcedTo8Bit()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m3u8", "tv-adaptive-hls", Source("bt709"));

        Assert.Contains("-vf format=yuv420p ", args);
        Assert.DoesNotContain("scale=", args);
    }

    [Fact]
    public void TheTvCopyOfAnHdrFilm_IsToneMappedAtTheSourceHeight()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m3u8", "tv-adaptive-hls", Source("smpte2084", height: 1080));

        Assert.Contains(AdaptiveHlsService.BuildVideoFilter(1080, "smpte2084"), args);
        Assert.Contains("-color_trc bt709", args);
    }

    [Fact]
    public void AnAudioCopy_HasNoPictureArguments()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.m4a", "audio-mobile", Source("smpte2084"));

        Assert.DoesNotContain("-vf", args);
        Assert.DoesNotContain("-color_trc", args);
    }

    [Fact]
    public void ACopyMadeWithTheAppleVideoEncoder_UsesABitrateAndTheSame8BitPicture()
    {
        var args = EncodeQueueService.BuildArguments("in.mkv", "out.mp4", "mobile-standard", Source("smpte2084"), "h264_videotoolbox");

        Assert.Contains("-c:v h264_videotoolbox -b:v 2500k", args);
        Assert.Contains("-profile:v main", args);
        Assert.DoesNotContain("-crf", args);
        Assert.DoesNotContain("-preset", args);
        Assert.Contains(AdaptiveHlsService.BuildVideoFilter(720, "smpte2084"), args);
    }
}
