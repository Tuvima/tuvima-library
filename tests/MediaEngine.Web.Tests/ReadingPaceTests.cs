using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Pages;
using MediaEngine.Web.Services.Playback;

namespace MediaEngine.Web.Tests;

public sealed class ReadingPaceTests
{
    [Fact]
    public void HighlightRequiresOneVerifiedSentenceInTheExactRecording()
    {
        var book = Guid.NewGuid();
        var audio = Guid.NewGuid();
        var anchor = new ReadingSyncAnchorDto(0, 3, 12, 3000, 4500, 10, 77) { IsSentence = true };
        var match = new ReadingSyncMatchDto(book, audio, Guid.NewGuid(), anchor);
        Assert.Equal(anchor, BookReader.ActiveSentence([match], book, audio, 3));
        Assert.Null(BookReader.ActiveSentence([match], book, audio, 4.5));
        Assert.Null(BookReader.ActiveSentence([match], book, Guid.NewGuid(), 4));
        Assert.Null(BookReader.ActiveSentence([match with { Anchor = anchor with { IsSentence = false } }], book, audio, 4));
        Assert.Null(BookReader.ActiveSentence([match, match with { Anchor = anchor with { SpineIndex = 1 } }], book, audio, 4));
    }

    [Fact]
    public void ReadingRequiresSteadySamplesForThisProfileAndThisFile()
    {
        var pace = new ReadingPace();
        var profile = Guid.NewGuid();
        var file = Guid.NewGuid();
        for (var i = 0; i < 4; i++)
        {
            pace.Observe(profile, file, .01 * i, .2, i * 20000);
            Assert.Null(pace.For(profile, file));
        }
        pace.Observe(profile, file, .04, .2, 80000);
        var result = Assert.IsType<TimeRemaining>(pace.For(profile, file));
        Assert.Equal(1920d, result.TitleSeconds, 3);
        Assert.Equal(384d, result.ChapterSeconds!.Value, 3);
        Assert.Null(pace.For(Guid.NewGuid(), file));
        Assert.Null(pace.For(profile, Guid.NewGuid()));
        pace.Observe(profile, file, .28, null, 83000);
        Assert.Null(pace.For(profile, file));
        pace.Observe(profile, file, .29, null, 800000);
        Assert.Null(pace.For(profile, file));
    }

    [Fact]
    public void SpeedAppliesToBothClocksAndUnknownChapterHasNoEstimate()
    {
        Assert.Equal(new TimeRemaining(200, 50), TimeRemaining.Timed(100, 500, 2, 200));
        Assert.Equal(new TimeRemaining(800, null), TimeRemaining.Timed(100, 500, .5, 50));
        Assert.Null(TimeRemaining.Timed(100, double.NaN, 1, null));
        Assert.Null(TimeRemaining.Timed(100, 500, 0, 120));
    }
}
