using MediaEngine.Application.Playback;

namespace MediaEngine.Application.Tests;

/// <summary>Pins the plain sentences shown for a graphics encoder's error text (pinned before the Playback area moved, health pass WP26).</summary>
public sealed class HardwareReasonsTests
{
    [Theory]
    [InlineData(null, "FFmpeg could not use the graphics card.")]
    [InlineData("  ", "FFmpeg could not use the graphics card.")]
    [InlineData("Minimum required Nvidia driver for nvenc is 470", "The graphics driver is too old for this card or this FFmpeg.")]
    [InlineData("OpenEncodeSessionEx failed: out of memory", "The graphics card is busy or has reached its limit of encodes.")]
    [InlineData("Cannot load nvcuda.dll", "No NVIDIA card could be opened for encoding.")]
    [InlineData("Frame dimension less than the minimum supported value", "The graphics card refused the test picture size.")]
    [InlineData("the probe did not finish", "The graphics card did not start encoding in time.")]
    [InlineData("Device creation failed: -22 /dev/dri/renderD128", "No graphics device was available to FFmpeg.")]
    [InlineData("something unexpected", "FFmpeg could not use the graphics card.")]
    public void FfmpegErrorText_BecomesOnePlainSentence(string? error, string expected)
    {
        Assert.Equal(expected, HardwareReasons.Plain(error));
    }
}
