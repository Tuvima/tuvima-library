using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class ConversionScheduleTests
{
    // 2026-12-07 is a Monday.
    private static DateTimeOffset At(int hour, int minute = 0, int day = 7)
        => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    private static readonly MobileVersionSettings Defaults = new();

    [Fact]
    public void InsideAnActiveHour_BackgroundWorkMayStart()
    {
        Assert.True(ConversionSchedule.CanStartBackground(At(2), Defaults, isSomeonePlaying: false, isIngesting: false, isPaused: false));
    }

    [Fact]
    public void OutsideTheActiveHours_BackgroundWorkMayNotStart_WhenAlsoWhenIdleIsOff()
    {
        Assert.False(ConversionSchedule.CanStartBackground(At(15), Defaults, isSomeonePlaying: false, isIngesting: false, isPaused: false));
    }

    [Fact]
    public void TheHourAfterTheLastActiveHour_IsNotActive()
    {
        Assert.False(ConversionSchedule.CanStartBackground(At(5), Defaults, false, false, false));
        Assert.True(ConversionSchedule.CanStartBackground(At(4, 59), Defaults, false, false, false));
    }

    [Fact]
    public void OutsideTheActiveHours_AlsoWhenIdle_AllowsWorkOnlyWhileNobodyIsPlayingOrIngesting()
    {
        var idle = new MobileVersionSettings { AlsoWhenIdle = true };

        Assert.True(ConversionSchedule.CanStartBackground(At(15), idle, false, false, false));
        Assert.False(ConversionSchedule.CanStartBackground(At(15), idle, isSomeonePlaying: true, isIngesting: false, isPaused: false));
        Assert.False(ConversionSchedule.CanStartBackground(At(15), idle, isSomeonePlaying: false, isIngesting: true, isPaused: false));
    }

    [Fact]
    public void Pause_BlocksEveryBackgroundStart_EvenInsideTheWindowAndWhenIdle()
    {
        var idle = new MobileVersionSettings { AlsoWhenIdle = true };

        Assert.False(ConversionSchedule.CanStartBackground(At(2), idle, false, false, isPaused: true));
        Assert.False(ConversionSchedule.CanStartBackground(At(15), idle, false, false, isPaused: true));
    }

    [Fact]
    public void WhenMobileVersionsIsOff_NoBackgroundWorkStarts()
    {
        var off = new MobileVersionSettings { Enabled = false };

        Assert.False(ConversionSchedule.CanStartBackground(At(2), off, false, false, false));
    }

    [Fact]
    public void MakeNow_IgnoresTheHoursAndTheIdleRule_ButNotPause()
    {
        Assert.True(ConversionSchedule.CanStartOnDemand(isPaused: false));
        Assert.False(ConversionSchedule.CanStartOnDemand(isPaused: true));
    }

    [Fact]
    public void StateText_InsideTheWindow_SaysWhenItRunsUntil()
    {
        Assert.Equal("Running until 5:00 AM", ConversionSchedule.StateText(At(2, 30), Defaults, false, false, false));
    }

    [Fact]
    public void StateText_OutsideTheWindow_SaysWhatItIsWaitingFor()
    {
        Assert.Equal("Waiting for 1:00 AM", ConversionSchedule.StateText(At(15), Defaults, false, false, false));
    }

    [Fact]
    public void StateText_WhenTheNextHourIsMoreThanADayAway_NamesTheDay()
    {
        var wednesdayOnly = new MobileVersionSettings { ActiveHours = ActiveHoursGrid.Empty.With(DayOfWeek.Wednesday, 13, true) };

        Assert.Equal("Waiting for Wed 1:00 PM", ConversionSchedule.StateText(At(15), wednesdayOnly, false, false, false));
    }

    [Fact]
    public void StateText_WhenPausedUntilALaterTimeToday_SaysPausedUntilThatTime()
    {
        var paused = new MobileVersionSettings { PausedUntil = At(15) };

        Assert.Equal("Paused until 3 PM", ConversionSchedule.StateText(At(12), paused, false, false, isPaused: true));
    }

    [Fact]
    public void StateText_WhenPausedUntilAnOddMinute_ShowsTheMinutes()
    {
        var paused = new MobileVersionSettings { PausedUntil = At(15, 30) };

        Assert.Equal("Paused until 3:30 PM", ConversionSchedule.StateText(At(12), paused, false, false, isPaused: true));
    }

    [Fact]
    public void StateText_WhenPausedUntilResumed_SaysSo()
    {
        var paused = new MobileVersionSettings { PausedUntil = MobileVersionSettings.PausedUntilResumed };

        Assert.Equal("Paused until resumed", ConversionSchedule.StateText(At(12), paused, false, false, isPaused: true));
    }

    [Fact]
    public void StateText_OutsideTheWindow_WhileSomeoneWatchesAndIdleRunningIsOn_SaysSomeoneIsWatching()
    {
        var idle = new MobileVersionSettings { AlsoWhenIdle = true };

        Assert.Equal("Paused: someone is watching", ConversionSchedule.StateText(At(15), idle, isSomeonePlaying: true, isIngesting: false, isPaused: false));
    }

    [Fact]
    public void StateText_WhenIdleRunningIsOnAndNobodyIsUsingTheComputer_SaysItRunsWhileIdle()
    {
        var idle = new MobileVersionSettings { AlsoWhenIdle = true };

        Assert.Equal("Running while idle", ConversionSchedule.StateText(At(15), idle, false, false, false));
    }

    [Fact]
    public void StateText_WhenOff_SaysOff()
    {
        Assert.Equal("Off", ConversionSchedule.StateText(At(2), new MobileVersionSettings { Enabled = false }, false, false, false));
    }

    [Theory]
    [InlineData(120, 3.0, 40)]
    [InlineData(120, 1.0, 120)]
    [InlineData(100, 3.0, 34)]
    [InlineData(90, 6.0, 15)]
    public void EstimateMinutes_IsTheFilmLengthDividedByTheMeasuredSpeed_RoundedUp(int filmMinutes, double speed, int expected)
    {
        Assert.Equal(expected, ConversionSchedule.EstimateMinutes(TimeSpan.FromMinutes(filmMinutes), speed));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void EstimateMinutes_WithoutARealSpeed_IsUnknown(double speed)
    {
        Assert.Null(ConversionSchedule.EstimateMinutes(TimeSpan.FromMinutes(120), speed));
    }

    [Fact]
    public void EstimateMinutes_ForAFilmWithNoLength_IsUnknown()
    {
        Assert.Null(ConversionSchedule.EstimateMinutes(TimeSpan.Zero, 3.0));
    }
}
