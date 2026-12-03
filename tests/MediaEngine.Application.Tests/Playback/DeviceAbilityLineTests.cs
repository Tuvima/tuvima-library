using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;

namespace MediaEngine.Application.Tests;

/// <summary>Pins the one line "What this device can play" that every client shows (pinned before the Playback area moved, health pass WP26).</summary>
public sealed class DeviceAbilityLineTests
{
    [Fact]
    public void ADeviceThatReportedNothing_HasNoLine()
    {
        Assert.Null(DeviceAbilityLine.Describe(null));
        Assert.Null(DeviceAbilityLine.Describe(new ClientCapabilitiesDto()));
    }

    [Fact]
    public void CodecsWithoutHardware_AreListedAsPlayed()
    {
        var line = DeviceAbilityLine.Describe(new ClientCapabilitiesDto { VideoCodecs = ["h264", "hevc", "av1"] });

        Assert.Equal("Plays H.264, HEVC and AV1", line);
    }

    [Fact]
    public void EveryCodecInHardware_SaysSoOnce_AndAddsHdrAndHeight()
    {
        var line = DeviceAbilityLine.Describe(new ClientCapabilitiesDto
        {
            VideoCodecs = ["h264", "hevc"],
            HardwareDecodeVideoCodecs = ["H264", "hevc"],
            SupportsHdr = true,
            MaxHeight = 2160,
        });

        Assert.Equal("Plays H.264 and HEVC in hardware · HDR · up to 4K", line);
    }

    [Fact]
    public void SomeCodecsInHardware_NameThemOnTheirOwn_AndALowerHeightIsInLines()
    {
        var line = DeviceAbilityLine.Describe(new ClientCapabilitiesDto
        {
            VideoCodecs = ["h264", "vp9", "mpeg2video"],
            HardwareDecodeVideoCodecs = ["h264", "av1"],
            MaxHeight = 1080,
        });

        Assert.Equal("Plays H.264, VP9 and MPEG-2 · H.264 in hardware · up to 1080p", line);
    }
}
