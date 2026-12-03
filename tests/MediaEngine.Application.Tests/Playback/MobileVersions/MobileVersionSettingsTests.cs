using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class MobileVersionSettingsTests
{
    [Fact]
    public void Defaults_MatchTheSpec()
    {
        var settings = new MobileVersionSettings();

        Assert.True(settings.Enabled);
        Assert.False(settings.AlsoWhenIdle);
        Assert.Null(settings.PausedUntil);
        Assert.Equal(0.5, settings.BackgroundSlotShare);
        Assert.False(settings.High.Enabled);
        Assert.Equal(30, settings.Cleanup.UnusedDays);
        Assert.Equal(90, settings.Cleanup.StoragePercentToRemove);
        Assert.Equal(85, settings.Cleanup.WarnPercent);
        Assert.Equal(80, settings.Cleanup.TargetPercent);
        Assert.Equal(3, settings.Cleanup.WarnDaysBefore);
        Assert.True(settings.IsValid);
    }

    [Fact]
    public void DefaultActiveHours_AreOneToFiveInTheMorningEveryNight()
    {
        var grid = new MobileVersionSettings().ActiveHours;

        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            for (var hour = 0; hour < 24; hour++)
            {
                Assert.Equal(hour is >= 1 and <= 4, grid.IsActive(day, hour));
            }
        }
    }

    [Fact]
    public void ActiveHours_RoundTripThroughTheCompactString()
    {
        var grid = ActiveHoursGrid.Default
            .With(DayOfWeek.Saturday, 22, true)
            .With(DayOfWeek.Monday, 2, false);

        var text = grid.Serialize();
        var parsed = ActiveHoursGrid.TryParse(text, out var back);

        Assert.True(parsed);
        Assert.Equal(grid, back);
        Assert.True(back.IsActive(DayOfWeek.Saturday, 22));
        Assert.False(back.IsActive(DayOfWeek.Monday, 2));
    }

    [Fact]
    public void DefaultActiveHours_SerializeToSevenCompactDays()
    {
        Assert.Equal("00001E,00001E,00001E,00001E,00001E,00001E,00001E", ActiveHoursGrid.Default.Serialize());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("00001E")]
    [InlineData("00001E,00001E,00001E,00001E,00001E,00001E,00001E,00001E")]
    [InlineData("00001E,00001E,00001E,00001E,00001E,00001E,ZZZZZZ")]
    [InlineData("1FFFFFF,00001E,00001E,00001E,00001E,00001E,00001E")]
    public void ActiveHours_ThatAreDamaged_DoNotParse_AndFallBackToTheDefault(string? text)
    {
        Assert.False(ActiveHoursGrid.TryParse(text, out _));
        Assert.Equal(ActiveHoursGrid.Default, ActiveHoursGrid.ParseOrDefault(text));
    }

    [Fact]
    public void AnEmptyGridHasNoActiveHour_AndAFullGridIsAlwaysActive()
    {
        Assert.True(ActiveHoursGrid.Empty.IsEmpty);
        Assert.True(ActiveHoursGrid.FromEveryDay(0, 24).IsAlwaysActive);
        Assert.False(ActiveHoursGrid.Default.IsEmpty);
        Assert.False(ActiveHoursGrid.Default.IsAlwaysActive);
    }

    [Fact]
    public void ActiveRunEnd_IsTheTopOfTheFirstInactiveHour_AndRunsOverMidnight()
    {
        var grid = ActiveHoursGrid.Empty
            .With(DayOfWeek.Monday, 23, true)
            .With(DayOfWeek.Tuesday, 0, true)
            .With(DayOfWeek.Tuesday, 1, true);
        var monday = new DateTimeOffset(2026, 12, 7, 23, 30, 0, TimeSpan.Zero);

        var end = grid.ActiveRunEnd(monday);

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 2, 0, 0, TimeSpan.Zero), end);
    }

    [Fact]
    public void NextActiveStart_IsTheNextActiveHour_OrNullWhenNothingIsActive()
    {
        var now = new DateTimeOffset(2026, 12, 7, 15, 10, 0, TimeSpan.Zero);

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero), ActiveHoursGrid.Default.NextActiveStart(now));
        Assert.Null(ActiveHoursGrid.Empty.NextActiveStart(now));
    }

    [Fact]
    public void Validate_RejectsASlotShareOutsideZeroToOne()
    {
        Assert.False(new MobileVersionSettings { BackgroundSlotShare = 0 }.IsValid);
        Assert.False(new MobileVersionSettings { BackgroundSlotShare = 1.5 }.IsValid);
        Assert.False(new MobileVersionSettings { BackgroundSlotShare = double.NaN }.IsValid);
        Assert.True(new MobileVersionSettings { BackgroundSlotShare = 1 }.IsValid);
    }

    [Fact]
    public void Validate_RejectsCleanupThresholdsInTheWrongOrder()
    {
        var warnAfterRemove = new MobileVersionSettings { Cleanup = new MobileVersionCleanupSettings { WarnPercent = 95 } };
        var targetAboveRemove = new MobileVersionSettings { Cleanup = new MobileVersionCleanupSettings { TargetPercent = 92 } };
        var noDays = new MobileVersionSettings { Cleanup = new MobileVersionCleanupSettings { UnusedDays = 0 } };

        Assert.False(warnAfterRemove.IsValid);
        Assert.False(targetAboveRemove.IsValid);
        Assert.False(noDays.IsValid);
    }

    [Fact]
    public void Validate_RequiresARuleBeforeHighCanBeSwitchedOn()
    {
        var noRules = new MobileVersionSettings { High = new HighVersionRules { Enabled = true } };
        var withRule = new MobileVersionSettings
        {
            High = new HighVersionRules { Enabled = true, Filters = [new HighRuleFilter(HighRuleFilterKind.Genre, "Action")] },
        };

        Assert.False(noRules.IsValid);
        Assert.True(withRule.IsValid);
    }

    [Fact]
    public void Validate_RejectsFiltersMissingTheirValue()
    {
        var noGenre = new MobileVersionSettings
        {
            High = new HighVersionRules { Enabled = true, Filters = [new HighRuleFilter(HighRuleFilterKind.Genre, " ")] },
        };
        var noDays = new MobileVersionSettings
        {
            High = new HighVersionRules { Enabled = true, Filters = [new HighRuleFilter(HighRuleFilterKind.AddedInLastDays)] },
        };
        var fine = new MobileVersionSettings
        {
            High = new HighVersionRules
            {
                Enabled = true,
                Filters =
                [
                    new HighRuleFilter(HighRuleFilterKind.AddedInLastDays, Days: 60),
                    new HighRuleFilter(HighRuleFilterKind.OnMyList),
                    new HighRuleFilter(HighRuleFilterKind.ResolutionAbove1080),
                ],
            },
        };

        Assert.False(noGenre.IsValid);
        Assert.False(noDays.IsValid);
        Assert.True(fine.IsValid);
    }

    [Fact]
    public void IsPausedAt_IsTrueUntilThePauseEnds_AndForeverWhenPausedUntilResumed()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

        Assert.False(new MobileVersionSettings().IsPausedAt(now));
        Assert.True(new MobileVersionSettings { PausedUntil = now.AddHours(1) }.IsPausedAt(now));
        Assert.False(new MobileVersionSettings { PausedUntil = now.AddHours(-1) }.IsPausedAt(now));
        Assert.True(new MobileVersionSettings { PausedUntil = MobileVersionSettings.PausedUntilResumed }.IsPausedAt(now.AddYears(50)));
    }
}
