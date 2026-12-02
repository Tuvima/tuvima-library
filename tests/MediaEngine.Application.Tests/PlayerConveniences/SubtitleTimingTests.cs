using MediaEngine.Application.PlayerConveniences;

namespace MediaEngine.Application.Tests;

/// <summary>Reading, shifting and lining up subtitle lines (spec player-conveniences D3). The subtitle file itself is never changed.</summary>
public sealed class SubtitleTimingTests
{
    private const string SubRip = "1\n00:00:01,500 --> 00:00:03,000\nHello\n\n2\n00:01:05,250 --> 00:01:07,000\nWorld\n";
    private const string WebVtt = "WEBVTT\n\n00:01.500 --> 00:03.000\nHello\n\n01:00:00.000 --> 01:00:02.000\nLate\n";

    [Fact]
    public void ReadStarts_ReadsSubRipAndWebVttLineTimes()
    {
        Assert.Equal([1.5, 65.25], SubtitleCueReader.ReadStarts(SubRip));
        Assert.Equal([1.5, 3600.0], SubtitleCueReader.ReadStarts(WebVtt));
    }

    [Fact]
    public void ReadStarts_OfNothing_IsEmpty()
    {
        Assert.Empty(SubtitleCueReader.ReadStarts(null));
        Assert.Empty(SubtitleCueReader.ReadStarts("no cues here"));
    }

    [Fact]
    public void Shift_MovesEveryLineAndKeepsTheWords()
    {
        var shifted = SubtitleCueReader.Shift(SubRip, 2.5);

        Assert.Contains("00:00:04,000 --> 00:00:05,500", shifted);
        Assert.Contains("00:01:07,750 --> 00:01:09,500", shifted);
        Assert.Contains("Hello", shifted);
        Assert.Contains("World", shifted);
    }

    [Fact]
    public void Shift_ByANegativeAmount_NeverGoesBeforeTheStart()
    {
        var shifted = SubtitleCueReader.Shift(SubRip, -2);

        Assert.Contains("00:00:00,000 --> 00:00:01,000", shifted);
    }

    [Fact]
    public void Shift_ByNothing_ReturnsTheTextAsItWas() => Assert.Same(SubRip, SubtitleCueReader.Shift(SubRip, 0));

    [Fact]
    public void Shift_OfAWebVttShortTime_KeepsTheDotAndAddsHours()
    {
        var shifted = SubtitleCueReader.Shift(WebVtt, 1);

        Assert.Contains("00:00:02.500 --> 00:00:04.000", shifted);
    }

    [Fact]
    public void Estimate_OfASubtitleThatRunsLate_AnswersHowFarToMoveItBack()
    {
        var reference = Lines(60, seed: 7);
        var target = reference.Select(start => start + 3.4).ToList();

        var result = SubtitleSyncEstimator.Estimate(target, reference);

        Assert.True(result.Synced);
        Assert.Equal(-3.4, result.OffsetSeconds);
        Assert.Equal(60, result.MatchedLines);
    }

    [Fact]
    public void Estimate_OfASubtitleThatRunsEarly_AnswersHowFarToMoveItForward()
    {
        var reference = Lines(40, seed: 3);
        var target = reference.Select(start => Math.Max(0.1, start - 1.2)).ToList();

        var result = SubtitleSyncEstimator.Estimate(target, reference);

        Assert.True(result.Synced);
        Assert.Equal(1.2, result.OffsetSeconds, 1);
    }

    [Fact]
    public void Estimate_OfTwoSubtitlesThatAlreadyAgree_SaysTheyLineUp()
    {
        var reference = Lines(30, seed: 5);

        var result = SubtitleSyncEstimator.Estimate([.. reference], reference);

        Assert.True(result.Synced);
        Assert.Equal(0, result.OffsetSeconds);
        Assert.Contains("already line up", result.Message);
    }

    [Fact]
    public void Estimate_OfUnrelatedSubtitles_SaysItCannotSyncAndOffersTheNudge()
    {
        var reference = Lines(50, seed: 1);
        var target = Lines(50, seed: 99).Select(start => start * 1.37).ToList();

        var result = SubtitleSyncEstimator.Estimate(target, reference);

        Assert.False(result.Synced);
        Assert.Contains("use the nudge", result.Message);
    }

    [Fact]
    public void Estimate_WithTooFewLines_SaysItCannotSync()
    {
        var result = SubtitleSyncEstimator.Estimate([1, 2, 3], [1, 2, 3]);

        Assert.False(result.Synced);
        Assert.Contains("too few lines", result.Message);
    }

    private static List<double> Lines(int count, int seed)
    {
        var random = new Random(seed);
        var at = 5.0;
        var lines = new List<double>();
        for (var i = 0; i < count; i++)
        {
            at += 4 + random.NextDouble() * 20;
            lines.Add(Math.Round(at, 1));
        }

        return lines;
    }
}
