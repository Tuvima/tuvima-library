using System.Globalization;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Settings;

/// <summary>
/// The weekly grid of active hours (mobile versions spec D12): seven days by 24 hours, each on or off. It is the one model behind the desktop
/// grid, the phone's day picker with hour taps and the summary line, and it converts to and from the wire's day list. Days run Monday first,
/// as the mock draws them.
/// </summary>
public sealed class MobileVersionHoursGrid
{
    public const int DayCount = 7;
    public const int HourCount = 24;

    /// <summary>The wire's day names in the order the grid draws them (Monday first).</summary>
    public static IReadOnlyList<string> WireDays { get; } = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public static IReadOnlyList<string> DayNames { get; } = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    public static IReadOnlyList<string> ShortDayNames { get; } = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    private readonly bool[,] _on = new bool[DayCount, HourCount];

    /// <summary>The Engine's default: every night, 1 AM to 5 AM.</summary>
    public static MobileVersionHoursGrid Nights() => new MobileVersionHoursGrid().FillNights();

    public static MobileVersionHoursGrid FromDto(IEnumerable<MobileVersionActiveDayDto>? days)
    {
        var grid = new MobileVersionHoursGrid();
        foreach (var day in days ?? [])
        {
            var index = IndexOf(day.Day);
            if (index < 0)
            {
                continue;
            }

            foreach (var hour in day.Hours.Where(hour => hour is >= 0 and < HourCount))
            {
                grid._on[index, hour] = true;
            }
        }

        return grid;
    }

    public List<MobileVersionActiveDayDto> ToDto()
    {
        var days = new List<MobileVersionActiveDayDto>(DayCount);
        for (var day = 0; day < DayCount; day++)
        {
            days.Add(new MobileVersionActiveDayDto { Day = WireDays[day], Hours = [.. Enumerable.Range(0, HourCount).Where(hour => _on[day, hour])] });
        }

        return days;
    }

    public MobileVersionHoursGrid Clone()
    {
        var copy = new MobileVersionHoursGrid();
        Array.Copy(_on, copy._on, _on.Length);
        return copy;
    }

    public bool IsOn(int day, int hour) => InRange(day, hour) && _on[day, hour];

    public void Set(int day, int hour, bool on)
    {
        if (InRange(day, hour))
        {
            _on[day, hour] = on;
        }
    }

    public void Toggle(int day, int hour) => Set(day, hour, !IsOn(day, hour));

    public MobileVersionHoursGrid Clear()
    {
        Array.Clear(_on);
        return this;
    }

    public MobileVersionHoursGrid FillEveryHour()
    {
        for (var day = 0; day < DayCount; day++)
        {
            for (var hour = 0; hour < HourCount; hour++)
            {
                _on[day, hour] = true;
            }
        }

        return this;
    }

    /// <summary>The shortcut "Nights 1 AM to 5 AM": the four hours from 1:00 to 5:00 every day, nothing else.</summary>
    public MobileVersionHoursGrid FillNights()
    {
        Clear();
        for (var day = 0; day < DayCount; day++)
        {
            for (var hour = 1; hour < 5; hour++)
            {
                _on[day, hour] = true;
            }
        }

        return this;
    }

    /// <summary>"Copy Monday to every day" (the phone's shortcut): every day takes the hours of <paramref name="fromDay"/>.</summary>
    public MobileVersionHoursGrid CopyDayToAll(int fromDay)
    {
        if (fromDay is < 0 or >= DayCount)
        {
            return this;
        }

        for (var day = 0; day < DayCount; day++)
        {
            for (var hour = 0; hour < HourCount; hour++)
            {
                _on[day, hour] = _on[fromDay, hour];
            }
        }

        return this;
    }

    public int HoursOn(int day) => Enumerable.Range(0, HourCount).Count(hour => _on[day, hour]);

    public int TotalHoursOn => Enumerable.Range(0, DayCount).Sum(HoursOn);

    public bool IsEmpty => TotalHoursOn == 0;

    /// <summary>True when every day has the same hours (the grid then reads as one pattern, "Nightly, 1:00 AM to 5:00 AM").</summary>
    public bool EveryDayAlike
    {
        get
        {
            for (var day = 1; day < DayCount; day++)
            {
                for (var hour = 0; hour < HourCount; hour++)
                {
                    if (_on[day, hour] != _on[0, hour])
                    {
                        return false;
                    }
                }
            }

            return true;
        }
    }

    /// <summary>The runs of hours (start inclusive, end exclusive, in hours 0 to 24) one day holds; a run that ends at midnight joins one that starts there when <paramref name="joinOvernight"/> is set.</summary>
    public IReadOnlyList<(int Start, int End)> Runs(int day, bool joinOvernight)
    {
        var runs = new List<(int Start, int End)>();
        var hour = 0;
        while (hour < HourCount)
        {
            if (!_on[day, hour])
            {
                hour++;
                continue;
            }

            var start = hour;
            while (hour < HourCount && _on[day, hour])
            {
                hour++;
            }

            runs.Add((start, hour));
        }

        // 10 PM to midnight and midnight to 2 AM are one night: "10:00 PM to 2:00 AM".
        if (joinOvernight && runs.Count > 1 && runs[0].Start == 0 && runs[^1].End == HourCount)
        {
            var first = runs[0];
            var last = runs[^1];
            runs.RemoveAt(runs.Count - 1);
            runs.RemoveAt(0);
            runs.Add((last.Start, first.End + HourCount));
        }

        return runs;
    }

    /// <summary>
    /// The summary line the card shows: "Nightly, 1:00 AM to 5:00 AM" when every day is the same, "Every hour" when all hours are on, "No hours
    /// chosen" when none are, otherwise "Custom hours, 18 hours a week".
    /// </summary>
    public string Summary(CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (IsEmpty)
        {
            return "No hours chosen";
        }

        if (TotalHoursOn == DayCount * HourCount)
        {
            return "Every hour";
        }

        if (!EveryDayAlike)
        {
            return $"Custom hours, {TotalHoursOn} hours a week";
        }

        var ranges = Runs(0, joinOvernight: true).Select(run => $"{ClockText(run.Start, culture)} to {ClockText(run.End, culture)}");
        return "Nightly, " + string.Join(" and ", ranges);
    }

    /// <summary>One hour of the clock on the region's pattern: "1:00 AM" or "13:00".</summary>
    public static string ClockText(int hour, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return new DateTime(2000, 1, 1, ((hour % HourCount) + HourCount) % HourCount, 0, 0, DateTimeKind.Unspecified).ToString("t", culture);
    }

    /// <summary>The short hour label above the grid: "12a", "3a", "12p", "9p", or "0", "3", "12" on a 24-hour clock.</summary>
    public static string HourLabel(int hour, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (culture.DateTimeFormat.ShortTimePattern.Contains('H'))
        {
            return hour.ToString(CultureInfo.InvariantCulture);
        }

        var twelve = hour % 12 == 0 ? 12 : hour % 12;
        return $"{twelve.ToString(CultureInfo.InvariantCulture)}{(hour < 12 ? "a" : "p")}";
    }

    /// <summary>What a screen reader hears for one cell: "Monday 1 AM, on".</summary>
    public static string CellName(int day, int hour, bool on, CultureInfo? culture = null) =>
        $"{DayNames[day]} {ClockText(hour, culture)}, {(on ? "on" : "off")}";

    private static int IndexOf(string? wireDay)
    {
        for (var index = 0; index < DayCount; index++)
        {
            if (string.Equals(WireDays[index], wireDay?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool InRange(int day, int hour) => day is >= 0 and < DayCount && hour is >= 0 and < HourCount;
}
