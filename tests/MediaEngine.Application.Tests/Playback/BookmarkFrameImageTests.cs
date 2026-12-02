using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Tests;

/// <summary>Pins which bookmark pictures a bookmark file may carry (pinned before the Playback area moved, health pass WP26).</summary>
public sealed class BookmarkFrameImageTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0xFF, 0xD9];

    [Fact]
    public void ASmallJpegWithBothMarkers_IsValid()
    {
        Assert.True(BookmarkFrameImage.IsValid(Jpeg));
    }

    [Fact]
    public void MissingTooShortWrongStartOrWrongEnd_IsNotValid()
    {
        Assert.False(BookmarkFrameImage.IsValid(null));
        Assert.False(BookmarkFrameImage.IsValid([0xFF, 0xD8, 0xFF, 0xD9]));
        Assert.False(BookmarkFrameImage.IsValid([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0xFF, 0xD9]));
        Assert.False(BookmarkFrameImage.IsValid([0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02, 0x03, 0x04]));
    }

    [Fact]
    public void APictureOverTheSizeLimit_IsNotValid()
    {
        var big = new byte[BookmarkPackLimits.MaximumFrameBytes + 1];
        big[0] = 0xFF; big[1] = 0xD8; big[2] = 0xFF; big[^2] = 0xFF; big[^1] = 0xD9;

        Assert.False(BookmarkFrameImage.IsValid(big));
    }

    [Fact]
    public void APicture_RoundTripsThroughBase64()
    {
        var text = BookmarkFrameImage.ToBase64(Jpeg);

        Assert.Equal(Convert.ToBase64String(Jpeg), text);
        Assert.Equal(Jpeg, BookmarkFrameImage.FromBase64(text));
    }

    [Fact]
    public void TextThatIsMissingNotBase64OrNotAPicture_GivesNothing()
    {
        Assert.Null(BookmarkFrameImage.ToBase64([0x00, 0x01, 0x02, 0x03, 0x04]));
        Assert.Null(BookmarkFrameImage.FromBase64(null));
        Assert.Null(BookmarkFrameImage.FromBase64(""));
        Assert.Null(BookmarkFrameImage.FromBase64("not base64 !!"));
        Assert.Null(BookmarkFrameImage.FromBase64(Convert.ToBase64String([0x00, 0x01, 0x02, 0x03, 0x04])));
        Assert.Null(BookmarkFrameImage.FromBase64(new string('A', BookmarkPackLimits.MaximumFrameBytes * 2)));
    }
}
