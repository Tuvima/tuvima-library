using MediaEngine.Domain.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Application.Tests;

/// <summary>Pins what a character portrait request gets back when no usable size is asked for (pinned before the Artwork area moved, health pass WP25).</summary>
public sealed class CharacterPortraitRenditionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("xl")]
    [InlineData("../../etc")]
    public async Task AnUnknownSize_GivesTheOriginalPicture_AsIs(string? size)
    {
        var resolved = await Artwork.CharacterPortraitRenditions.ResolveAsync(
            Guid.NewGuid(), "/library/portraits/hero.png", size, Paths(), NullLogger.Instance, CancellationToken.None);

        Assert.Equal("/library/portraits/hero.png", resolved.Path);
        Assert.True(resolved.IsRequestedSize);
    }

    private static AssetPathService Paths() => new(Path.Combine(Path.GetTempPath(), "tuvima-portrait-pin"));

    [Fact]
    public async Task APictureWithNoPath_IsRefused()
    {
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Artwork.CharacterPortraitRenditions.ResolveAsync(
            Guid.NewGuid(), " ", "s", Paths(), NullLogger.Instance, CancellationToken.None));
    }
}
