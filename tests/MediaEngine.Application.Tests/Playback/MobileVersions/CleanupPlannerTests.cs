using MediaEngine.Application.Playback.MobileVersions;

namespace MediaEngine.Application.Tests.Playback.MobileVersions;

public sealed class CleanupPlannerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly MobileVersionCleanupSettings Settings = new();
    private const long Gb = 1_000_000_000L;
    private const long Limit = 100 * Gb;

    private static ExtraVersionUsage High(
        string id,
        int unusedDays,
        long sizeGb = 5,
        bool keep = false,
        bool keepForGood = false,
        bool onDevice = false,
        int? warnedDaysAgo = null,
        VersionLabel label = VersionLabel.High)
        => new(
            id,
            label,
            sizeGb * Gb,
            Now.AddDays(-400),
            Now.AddDays(-unusedDays),
            onDevice,
            keep,
            keepForGood,
            warnedDaysAgo is { } days ? Now.AddDays(-days) : null);

    private static CleanupPlan Plan(long usedGb, params ExtraVersionUsage[] versions)
        => CleanupPlanner.Plan(Now, versions, usedGb * Gb, Limit, Settings);

    [Fact]
    public void WithPlentyOfSpace_NothingIsPlannedOrRemoved_HoweverOldTheExtraIs()
    {
        var plan = Plan(60, High("old", unusedDays: 365));

        Assert.False(plan.WarningActive);
        Assert.Empty(plan.Planned);
        Assert.Empty(plan.RemoveNow);
    }

    [Fact]
    public void AtTheWarningLevel_TheRemovalsAreListedWithTheirThreeDayDelay_ButNothingIsRemovedYet()
    {
        var plan = Plan(86, High("a", unusedDays: 200, sizeGb: 3), High("b", unusedDays: 100, sizeGb: 4));

        Assert.True(plan.WarningActive);
        Assert.Equal(["a", "b"], plan.Planned.Select(item => item.VersionId));
        Assert.All(plan.Planned, item => Assert.Equal(Now.AddDays(3), item.RemoveAfter));
        Assert.All(plan.Planned, item => Assert.True(item.NewlyListed));
        Assert.Equal(7 * Gb, plan.BytesToFree);
        Assert.Empty(plan.RemoveNow);
    }

    [Fact]
    public void BelowTheRemovalLevel_NothingIsRemoved_EvenAfterTheWarningPeriod()
    {
        var plan = Plan(88, High("a", unusedDays: 200, warnedDaysAgo: 10));

        Assert.True(plan.WarningActive);
        Assert.Empty(plan.RemoveNow);
    }

    [Fact]
    public void AtTheRemovalLevel_AnExtraUnusedForThirtyDaysAndWarnedThreeDaysAgo_IsRemoved()
    {
        var plan = Plan(92, High("a", unusedDays: 30, sizeGb: 5, warnedDaysAgo: 3));

        Assert.Equal(["a"], plan.RemoveNow.Select(item => item.VersionId));
    }

    [Fact]
    public void AtTheRemovalLevel_AnExtraNotYetWarnedAboutForThreeDays_IsListedButKept()
    {
        var plan = Plan(92, High("a", unusedDays: 90, warnedDaysAgo: 2), High("b", unusedDays: 80));

        Assert.Equal(["a", "b"], plan.Planned.Select(item => item.VersionId));
        Assert.Empty(plan.RemoveNow);
    }

    [Fact]
    public void AnExtraUnusedForLessThanThirtyDays_IsNeverPlanned()
    {
        var plan = Plan(95, High("recent", unusedDays: 29), High("old", unusedDays: 31, sizeGb: 20, warnedDaysAgo: 5));

        Assert.Equal(["old"], plan.Planned.Select(item => item.VersionId));
    }

    [Fact]
    public void TheOldestUnusedExtraGoesFirst_UntilUsageIsUnderTheTarget()
    {
        // 92 GB used, target is under 80 GB: two extras of 8 GB each free 16 GB (76 GB), so the third stays.
        var plan = Plan(
            92,
            High("newest", unusedDays: 40, sizeGb: 8, warnedDaysAgo: 4),
            High("oldest", unusedDays: 300, sizeGb: 8, warnedDaysAgo: 4),
            High("middle", unusedDays: 120, sizeGb: 8, warnedDaysAgo: 4));

        Assert.Equal(["oldest", "middle"], plan.Planned.Select(item => item.VersionId));
        Assert.Equal(["oldest", "middle"], plan.RemoveNow.Select(item => item.VersionId));
        Assert.Equal(16 * Gb, plan.BytesToFree);
    }

    [Fact]
    public void RemovalStopsOnceUsageIsUnderTheTarget_NotAtTheTarget()
    {
        // Exactly 80% is not under 80%, so one more extra goes.
        var plan = Plan(
            90,
            High("a", unusedDays: 300, sizeGb: 10, warnedDaysAgo: 4),
            High("b", unusedDays: 200, sizeGb: 5, warnedDaysAgo: 4));

        Assert.Equal(["a", "b"], plan.Planned.Select(item => item.VersionId));
    }

    [Fact]
    public void KeepAndKeepForGood_StopAnExtraBeingPlanned()
    {
        var plan = Plan(
            95,
            High("kept", unusedDays: 300, keep: true, warnedDaysAgo: 5),
            High("kept-for-good", unusedDays: 300, keepForGood: true, warnedDaysAgo: 5),
            High("free", unusedDays: 100, warnedDaysAgo: 5));

        Assert.Equal(["free"], plan.Planned.Select(item => item.VersionId));
    }

    [Fact]
    public void AnExtraListedAsDownloadedOnAConnectedDevice_IsNotUnused()
    {
        var plan = Plan(95, High("downloaded", unusedDays: 300, onDevice: true, warnedDaysAgo: 5));

        Assert.False(plan.WarningActive);
        Assert.Empty(plan.Planned);
    }

    [Fact]
    public void TheMobileVersion_IsNeverRemoved()
    {
        var plan = Plan(99, High("mobile", unusedDays: 900, label: VersionLabel.Mobile, warnedDaysAgo: 30));

        Assert.False(plan.WarningActive);
        Assert.Empty(plan.Planned);
        Assert.Empty(plan.RemoveNow);
    }

    [Fact]
    public void AnExtraNeverUsed_CountsFromWhenItWasMade()
    {
        var neverUsed = new ExtraVersionUsage("fresh", VersionLabel.High, 5 * Gb, Now.AddDays(-10), null, false, false, false, null);
        var oldNeverUsed = new ExtraVersionUsage("stale", VersionLabel.High, 5 * Gb, Now.AddDays(-60), null, false, false, false, null);

        var plan = Plan(95, neverUsed, oldNeverUsed);

        Assert.Equal(["stale"], plan.Planned.Select(item => item.VersionId));
    }

    [Fact]
    public void ThresholdsAndDelayFollowTheSettings()
    {
        var custom = new MobileVersionCleanupSettings { UnusedDays = 10, WarnPercent = 50, StoragePercentToRemove = 60, TargetPercent = 40, WarnDaysBefore = 1 };
        var versions = new[] { High("a", unusedDays: 12, sizeGb: 20, warnedDaysAgo: 1) };

        var plan = CleanupPlanner.Plan(Now, versions, 65 * Gb, Limit, custom);

        Assert.Equal(["a"], plan.RemoveNow.Select(item => item.VersionId));
    }

    [Fact]
    public void WithNoStorageLimit_NothingIsPlanned()
    {
        var plan = CleanupPlanner.Plan(Now, [High("a", unusedDays: 300)], 50 * Gb, 0, Settings);

        Assert.Same(CleanupPlan.Nothing, plan);
    }
}
