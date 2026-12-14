namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// One version file the planner may consider. <see cref="LastUsedAt"/> is when it was last streamed or downloaded (null when
/// never, then <see cref="CreatedAt"/> counts). <see cref="WarnedAt"/> is when it was first listed as a planned removal.
/// </summary>
public sealed record ExtraVersionUsage(
    string VersionId,
    VersionLabel Label,
    long SizeBytes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    bool ListedOnConnectedDevice,
    bool Keep,
    bool KeepForGood,
    DateTimeOffset? WarnedAt);

/// <summary>A version the plan would remove. <see cref="RemoveAfter"/> is when its warning period ends.</summary>
public sealed record PlannedRemoval(
    string VersionId,
    long SizeBytes,
    DateTimeOffset LastActivityAt,
    DateTimeOffset RemoveAfter,
    bool NewlyListed);

/// <summary>
/// What clean-up would do now. <see cref="Planned"/> is the list the warning shows (at the warning level and above);
/// <see cref="RemoveNow"/> is the part of it that may actually be removed this run.
/// </summary>
public sealed record CleanupPlan(
    bool WarningActive,
    IReadOnlyList<PlannedRemoval> Planned,
    long BytesToFree,
    IReadOnlyList<PlannedRemoval> RemoveNow)
{
    public static CleanupPlan Nothing { get; } = new(false, [], 0, []);
}

/// <summary>
/// Clean-up of unused extra versions (spec D16, A10). Only High is ever removed, only when unused for the set days AND storage is
/// at the removal level or above, oldest first until under the target, and only after the warning has been listed for the set
/// days. Keep and Keep for good stop it. Mobile is never removed.
/// </summary>
public static class CleanupPlanner
{
    /// <param name="versions">Every extra version on disk (anything that is not High is ignored).</param>
    /// <param name="usedBytes">Storage used by automatic copies.</param>
    /// <param name="limitBytes">The storage cap (D8); zero or less means there is no cap to measure against.</param>
    public static CleanupPlan Plan(
        DateTimeOffset now,
        IReadOnlyList<ExtraVersionUsage> versions,
        long usedBytes,
        long limitBytes,
        MobileVersionCleanupSettings settings)
    {
        if (limitBytes <= 0)
        {
            return CleanupPlan.Nothing;
        }

        var usedPercent = usedBytes * 100.0 / limitBytes;
        if (usedPercent < settings.WarnPercent)
        {
            return CleanupPlan.Nothing;
        }

        var unusedSince = now - TimeSpan.FromDays(settings.UnusedDays);
        var eligible = versions
            .Where(version => version.Label == VersionLabel.High
                              && !version.Keep
                              && !version.KeepForGood
                              && !version.ListedOnConnectedDevice
                              && LastActivity(version) <= unusedSince)
            .OrderBy(LastActivity)
            .ThenBy(version => version.VersionId, StringComparer.Ordinal)
            .ToList();

        // Oldest first until the projected usage is under the target.
        var planned = new List<PlannedRemoval>();
        var projected = usedBytes;
        foreach (var version in eligible)
        {
            if (projected * 100.0 / limitBytes < settings.TargetPercent)
            {
                break;
            }
            projected -= version.SizeBytes;
            planned.Add(new PlannedRemoval(
                version.VersionId,
                version.SizeBytes,
                LastActivity(version),
                (version.WarnedAt ?? now) + TimeSpan.FromDays(settings.WarnDaysBefore),
                NewlyListed: version.WarnedAt is null));
        }

        if (planned.Count == 0)
        {
            return CleanupPlan.Nothing;
        }

        var removeNow = usedPercent >= settings.StoragePercentToRemove
            ? planned.Where(item => !item.NewlyListed && item.RemoveAfter <= now).ToList()
            : [];
        return new CleanupPlan(true, planned, planned.Sum(item => item.SizeBytes), removeNow);
    }

    private static DateTimeOffset LastActivity(ExtraVersionUsage version) => version.LastUsedAt ?? version.CreatedAt;
}
