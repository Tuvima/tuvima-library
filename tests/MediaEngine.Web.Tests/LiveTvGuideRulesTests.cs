using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.LiveTv;

namespace MediaEngine.Web.Tests;

/// <summary>The pure rules behind the Live TV guide: how programs fall into half-hour columns, and which address the player loads.</summary>
public sealed class LiveTvGuideRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    private static LiveTvProgramDto Program(string title, int startMinute, int endMinute) => new()
    {
        Title = title,
        StartsAt = Start.AddMinutes(startMinute),
        EndsAt = Start.AddMinutes(endMinute),
    };

    [Fact]
    public void RoundDownToSlot_PutsAMomentOnTheHalfHourAtOrBeforeIt()
    {
        Assert.Equal(Start, LiveTvGuideLayout.RoundDownToSlot(Start.AddMinutes(29)));
        Assert.Equal(Start.AddMinutes(30), LiveTvGuideLayout.RoundDownToSlot(Start.AddMinutes(30)));
        Assert.Equal(Start.AddMinutes(30), LiveTvGuideLayout.RoundDownToSlot(Start.AddMinutes(59)));
    }

    [Fact]
    public void Row_GivesAProgramTheColumnsItCoversAndFillsTheGapsWithEmptyCells()
    {
        var row = LiveTvGuideLayout.Row([Program("News", 30, 90)], Start, 4, Start.AddMinutes(45));

        Assert.Collection(row,
            gap => Assert.Equal((0, 1, false, true), (gap.StartSlot, gap.SpanSlots, gap.Program is not null, gap.Program is null)),
            news =>
            {
                Assert.Equal("News", news.Program!.Title);
                Assert.Equal((1, 2), (news.StartSlot, news.SpanSlots));
                Assert.True(news.IsNow);
            },
            tail => Assert.Equal((3, 1), (tail.StartSlot, tail.SpanSlots)));
    }

    [Fact]
    public void Row_ClipsAProgramThatStartsBeforeOrEndsAfterTheWindow()
    {
        var row = LiveTvGuideLayout.Row([Program("Long film", -60, 300)], Start, 4, Start);

        var cell = Assert.Single(row);
        Assert.Equal((0, 4), (cell.StartSlot, cell.SpanSlots));
    }

    [Fact]
    public void Row_IsOneEmptyCellAcrossTheWindow_WhenAChannelHasNoGuideData()
    {
        var row = LiveTvGuideLayout.Row([], Start, 4, Start);

        Assert.True(LiveTvGuideLayout.HasNoGuide(row));
        Assert.Equal(4, Assert.Single(row).SpanSlots);
    }

    [Theory]
    [InlineData("/stream/hls/grant/stream/playlist.m3u8", "/engine-hls/grant/stream/playlist.m3u8")]
    [InlineData("/api/v1/stream/hls/grant/stream/playlist.m3u8", "/engine-hls/grant/stream/playlist.m3u8")]
    public void ForPlayer_MapsTheEnginePlaylistAddressOntoTheDashboardsOwnOrigin(string engine, string expected) =>
        Assert.Equal(expected, LiveTvStreamUrl.ForPlayer(engine));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://elsewhere.example/stream/hls/a/b/playlist.m3u8")]
    public void ForPlayer_NeverLoadsAnAddressThatIsNotTheEnginesOwnStream(string? address) =>
        Assert.Null(LiveTvStreamUrl.ForPlayer(address));
}
