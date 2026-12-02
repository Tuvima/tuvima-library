using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class HighVersionPolicyTests
{
    [Theory]
    [InlineData(1080)]
    [InlineData(720)]
    [InlineData(480)]
    public void AnOriginalAt1080pOrLower_ThatPlaysEverywhere_GetsNoHigh(int height)
    {
        Assert.False(HighVersionPolicy.IsUseful(height, originalCodecPlaysEverywhere: true));
    }

    [Theory]
    [InlineData(2160)]
    [InlineData(1440)]
    [InlineData(1081)]
    public void AnOriginalAbove1080p_GetsHigh_EvenWhenItsCodecPlaysEverywhere(int height)
    {
        Assert.True(HighVersionPolicy.IsUseful(height, originalCodecPlaysEverywhere: true));
    }

    [Fact]
    public void A1080pOriginal_ThatSomeDevicesCannotPlay_GetsHigh()
    {
        Assert.True(HighVersionPolicy.IsUseful(1080, originalCodecPlaysEverywhere: false));
    }

    [Fact]
    public void AnUnknownHeight_IsNotShownToAddNothing_SoHighIsUseful()
    {
        Assert.True(HighVersionPolicy.IsUseful(0, originalCodecPlaysEverywhere: true));
    }
}
