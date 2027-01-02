using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Playback;

namespace MediaEngine.Web.Tests;

public sealed class ReadingChapterDisplayTests
{
    [Fact]
    public void OnlyAnAccessibleMatchingPlaceholderGetsTheDisplayLabel()
    {
        var audio = Guid.NewGuid();
        var profile = Guid.NewGuid();
        var display = new ReadingChapterDisplay(profile, audio, [new(audio, 1, 30000, "Chapter Two: The Lake")]);
        var chapter = new PlaybackChapterDto { AssetId = audio, Index = 1, StartSeconds = 30, Title = "Track 02" };
        Assert.Equal("Chapter Two: The Lake", display.Label(profile, audio, chapter));
        Assert.Null(display.Label(Guid.NewGuid(), audio, chapter));
        Assert.Null(display.Label(profile, Guid.NewGuid(), chapter));
        Assert.Null(display.Label(profile, audio, chapter with { StartSeconds = 3 }));
        Assert.Null(display.Label(profile, audio, chapter with { TitleSource = PlaybackChapterTitleSources.Override }));
        Assert.Null(display.Label(profile, audio, chapter with { Title = "Prologue" }));
        Assert.Equal("Track 02", chapter.Title);
    }
}
