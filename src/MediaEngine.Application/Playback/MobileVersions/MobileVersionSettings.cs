namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>What one filter of the "Also make High for films that match" rule looks at (spec D14).</summary>
public enum HighRuleFilterKind
{
    Library,
    Folder,
    Genre,
    Tag,
    Rating,
    AddedInLastDays,
    OnMyList,
    ResolutionAbove1080,
}

/// <summary>
/// One filter of the High rule. <see cref="Value"/> carries the library, folder, genre, tag or rating text and
/// <see cref="Days"/> the day count of <see cref="HighRuleFilterKind.AddedInLastDays"/>; the other kinds carry neither.
/// All filters of a rule must match (for example "Genre is Action and Added in the last 60 days").
/// </summary>
public sealed record HighRuleFilter(HighRuleFilterKind Kind, string? Value = null, int? Days = null);

/// <summary>The rules that decide which films also get a High version (spec D14).</summary>
public sealed record HighVersionRules
{
    public bool Enabled { get; init; }

    public IReadOnlyList<HighRuleFilter> Filters { get; init; } = [];
}

/// <summary>Clean-up of unused extra versions (spec D16). Thresholds are percentages of the storage limit.</summary>
public sealed record MobileVersionCleanupSettings
{
    /// <summary>An extra must have been unused this many days before it can be removed.</summary>
    public int UnusedDays { get; init; } = 30;

    /// <summary>Nothing is removed while usage is under this percentage.</summary>
    public int StoragePercentToRemove { get; init; } = 90;

    /// <summary>The warning starts at this percentage.</summary>
    public int WarnPercent { get; init; } = 85;

    /// <summary>Removal stops once usage is under this percentage.</summary>
    public int TargetPercent { get; init; } = 80;

    /// <summary>How many days a planned removal is listed before it may happen.</summary>
    public int WarnDaysBefore { get; init; } = 3;
}

/// <summary>
/// Everything Settings > Playback > Mobile versions stores (spec sections 6b, 6c, D5, D12, D14, D16, D19). Defaults match the spec.
/// </summary>
public sealed record MobileVersionSettings
{
    /// <summary>Marks a pause that lasts until the person resumes (Pause "until I resume").</summary>
    public static readonly DateTimeOffset PausedUntilResumed = DateTimeOffset.MaxValue;

    /// <summary>Off stops automatic conversion; on-demand copies still work (D19).</summary>
    public bool Enabled { get; init; } = true;

    public ActiveHoursGrid ActiveHours { get; init; } = ActiveHoursGrid.Default;

    /// <summary>Also run outside the active hours while nobody is playing and no ingestion is running. Off by default.</summary>
    public bool AlsoWhenIdle { get; init; }

    /// <summary>Null when not paused; <see cref="PausedUntilResumed"/> for "until I resume"; otherwise when the pause ends.</summary>
    public DateTimeOffset? PausedUntil { get; init; }

    /// <summary>The share of the measured slots background conversions may use (0 to 1, default half).</summary>
    public double BackgroundSlotShare { get; init; } = 0.5;

    public HighVersionRules High { get; init; } = new();

    public MobileVersionCleanupSettings Cleanup { get; init; } = new();

    public static MobileVersionSettings Default { get; } = new();

    /// <summary>True when a pause is in force at <paramref name="now"/>.</summary>
    public bool IsPausedAt(DateTimeOffset now) => PausedUntil is { } until && now < until;

    /// <summary>True when the pause lasts until the person resumes.</summary>
    public bool IsPausedUntilResumed => PausedUntil == PausedUntilResumed;

    /// <summary>Plain-English problems with these settings; empty when they are valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (double.IsNaN(BackgroundSlotShare) || BackgroundSlotShare <= 0 || BackgroundSlotShare > 1)
        {
            problems.Add("The share of this computer used for background conversions must be more than 0 and at most 1.");
        }

        if (High.Enabled && High.Filters.Count == 0)
        {
            problems.Add("Turning on High versions needs at least one rule, otherwise every film would get one.");
        }
        foreach (var filter in High.Filters)
        {
            switch (filter.Kind)
            {
                case HighRuleFilterKind.Library:
                case HighRuleFilterKind.Folder:
                case HighRuleFilterKind.Genre:
                case HighRuleFilterKind.Tag:
                case HighRuleFilterKind.Rating:
                    if (string.IsNullOrWhiteSpace(filter.Value))
                    {
                        problems.Add($"The {filter.Kind} rule needs a value.");
                    }
                    break;
                case HighRuleFilterKind.AddedInLastDays:
                    if (filter.Days is null or <= 0)
                    {
                        problems.Add("The added-in-the-last-days rule needs a number of days above 0.");
                    }
                    break;
            }
        }

        var cleanup = Cleanup;
        if (cleanup.UnusedDays < 1)
        {
            problems.Add("Unused days must be at least 1.");
        }
        if (cleanup.StoragePercentToRemove is < 1 or > 100)
        {
            problems.Add("The storage percentage to start removing must be between 1 and 100.");
        }
        if (cleanup.WarnPercent is < 1 or > 100)
        {
            problems.Add("The warning percentage must be between 1 and 100.");
        }
        if (cleanup.TargetPercent is < 1 or > 100)
        {
            problems.Add("The target percentage must be between 1 and 100.");
        }
        if (cleanup.WarnPercent >= cleanup.StoragePercentToRemove)
        {
            problems.Add("The warning must come before removal starts.");
        }
        if (cleanup.TargetPercent >= cleanup.StoragePercentToRemove)
        {
            problems.Add("The target must be lower than the percentage where removal starts.");
        }
        if (cleanup.WarnDaysBefore is < 0 or > 365)
        {
            problems.Add("The warning delay must be between 0 and 365 days.");
        }

        return problems;
    }

    public bool IsValid => Validate().Count == 0;
}

/// <summary>
/// Where the Mobile versions settings are kept. The Application module owns the port; the loader that reads and writes
/// them (config file or data store) comes later and implements it.
/// </summary>
public interface IMobileVersionSettingsStore
{
    Task<MobileVersionSettings> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Saves valid settings. Throws <see cref="ArgumentException"/> for settings that fail <see cref="MobileVersionSettings.Validate"/>.</summary>
    Task SaveAsync(MobileVersionSettings settings, CancellationToken cancellationToken);
}
