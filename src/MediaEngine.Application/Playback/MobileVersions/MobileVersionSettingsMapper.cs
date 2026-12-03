using MediaEngine.Contracts.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Turns the Mobile versions settings into the wire shape and back (spec mobile-versions-of-films section 6b, 6c). The wire shape is also
/// the shape of <c>config/mobile-versions.json</c>, so one mapping serves the file and the Engine connection points.
/// </summary>
public static class MobileVersionSettingsMapper
{
    private static readonly DayOfWeek[] Days =
    [
        DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday,
    ];

    private static readonly (HighRuleFilterKind Kind, string Word)[] FilterWords =
    [
        (HighRuleFilterKind.Library, "library"),
        (HighRuleFilterKind.Folder, "folder"),
        (HighRuleFilterKind.Genre, "genre"),
        (HighRuleFilterKind.Tag, "tag"),
        (HighRuleFilterKind.Rating, "rating"),
        (HighRuleFilterKind.AddedInLastDays, "added_in_last_days"),
        (HighRuleFilterKind.OnMyList, "on_my_list"),
        (HighRuleFilterKind.ResolutionAbove1080, "resolution_above_1080"),
    ];

    public static MobileVersionSettingsDto ToDto(MobileVersionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new MobileVersionSettingsDto
        {
            Enabled = settings.Enabled,
            ActiveHours = [.. Days.Select(day => new MobileVersionActiveDayDto
            {
                Day = day.ToString().ToLowerInvariant(),
                Hours = [.. Enumerable.Range(0, ActiveHoursGrid.HoursPerDay).Where(hour => settings.ActiveHours.IsActive(day, hour))],
            })],
            AlsoWhenIdle = settings.AlsoWhenIdle,
            PausedUntilResumed = settings.IsPausedUntilResumed,
            PausedUntil = settings.IsPausedUntilResumed ? null : settings.PausedUntil,
            BackgroundSlotShare = settings.BackgroundSlotShare,
            High = new MobileVersionHighRulesDto
            {
                Enabled = settings.High.Enabled,
                Filters = [.. settings.High.Filters.Select(filter => new MobileVersionHighFilterDto
                {
                    Kind = FilterWords.First(entry => entry.Kind == filter.Kind).Word,
                    Value = filter.Value,
                    Days = filter.Days,
                })],
            },
            Cleanup = new MobileVersionCleanupSettingsDto
            {
                UnusedDays = settings.Cleanup.UnusedDays,
                StoragePercentToRemove = settings.Cleanup.StoragePercentToRemove,
                WarnPercent = settings.Cleanup.WarnPercent,
                TargetPercent = settings.Cleanup.TargetPercent,
                WarnDaysBefore = settings.Cleanup.WarnDaysBefore,
            },
        };
    }

    /// <summary>Reads the wire filters of a High rule. Returns the filters and no problems when every one is understood and has what it needs.</summary>
    public static IReadOnlyList<HighRuleFilter> ToFilters(IEnumerable<MobileVersionHighFilterDto>? dtos, out IReadOnlyList<string> problems)
    {
        var found = new List<string>();
        var filters = new List<HighRuleFilter>();
        foreach (var filter in dtos ?? [])
        {
            var match = FilterWords.Where(entry => string.Equals(entry.Word, filter.Kind?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0)
            {
                found.Add($"'{filter.Kind}' is not a rule for High versions.");
                continue;
            }
            filters.Add(new HighRuleFilter(match[0].Kind, filter.Value, filter.Days));
        }

        found.AddRange(new MobileVersionSettings { High = new HighVersionRules { Enabled = true, Filters = filters } }.Validate());
        problems = found;
        return filters;
    }

    /// <summary>
    /// Reads the wire shape. Returns the settings and no problems when it is understood and valid; otherwise <paramref name="problems"/> says in
    /// plain words what is wrong and the returned settings are the defaults.
    /// </summary>
    public static MobileVersionSettings ToSettings(MobileVersionSettingsDto dto, out IReadOnlyList<string> problems)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var found = new List<string>();

        var grid = ActiveHoursGrid.Empty;
        foreach (var entry in dto.ActiveHours ?? [])
        {
            var day = Days.Cast<DayOfWeek?>().FirstOrDefault(candidate =>
                string.Equals(candidate.ToString(), entry.Day?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (day is null)
            {
                found.Add($"'{entry.Day}' is not a day of the week.");
                continue;
            }
            foreach (var hour in entry.Hours ?? [])
            {
                if (hour is < 0 or >= ActiveHoursGrid.HoursPerDay)
                {
                    found.Add($"Hour {hour} is not an hour of the day (0 to 23).");
                    continue;
                }
                grid = grid.With(day.Value, hour, true);
            }
        }

        var filters = new List<HighRuleFilter>();
        foreach (var filter in dto.High?.Filters ?? [])
        {
            var match = FilterWords.Where(entry => string.Equals(entry.Word, filter.Kind?.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (match.Count == 0)
            {
                found.Add($"'{filter.Kind}' is not a rule for High versions.");
                continue;
            }
            filters.Add(new HighRuleFilter(match[0].Kind, filter.Value, filter.Days));
        }

        DateTimeOffset? pausedUntil = dto.PausedUntilResumed ? MobileVersionSettings.PausedUntilResumed : dto.PausedUntil;
        var cleanup = dto.Cleanup ?? new MobileVersionCleanupSettingsDto();
        var settings = new MobileVersionSettings
        {
            Enabled = dto.Enabled,
            ActiveHours = grid,
            AlsoWhenIdle = dto.AlsoWhenIdle,
            PausedUntil = pausedUntil,
            BackgroundSlotShare = dto.BackgroundSlotShare,
            High = new HighVersionRules { Enabled = dto.High?.Enabled ?? false, Filters = filters },
            Cleanup = new MobileVersionCleanupSettings
            {
                UnusedDays = cleanup.UnusedDays,
                StoragePercentToRemove = cleanup.StoragePercentToRemove,
                WarnPercent = cleanup.WarnPercent,
                TargetPercent = cleanup.TargetPercent,
                WarnDaysBefore = cleanup.WarnDaysBefore,
            },
        };

        found.AddRange(settings.Validate());
        problems = found;
        return found.Count == 0 ? settings : MobileVersionSettings.Default;
    }
}
