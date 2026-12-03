using System.Globalization;
using System.Text;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// The weekly grid of hours in which background mobile-version conversion may run (spec D12): 7 days by 24 hours, each on or off.
/// Immutable. Hours are on the computer's wall clock, so callers pass local time. Day 0 is Sunday (<see cref="DayOfWeek"/>).
/// Stored as seven comma-separated 6-digit hex numbers, one per day from Sunday, bit N set meaning hour N is active.
/// </summary>
public sealed class ActiveHoursGrid : IEquatable<ActiveHoursGrid>
{
    public const int Days = 7;
    public const int HoursPerDay = 24;

    private readonly int[] _days;

    private ActiveHoursGrid(int[] days) => _days = days;

    /// <summary>Nothing is active.</summary>
    public static ActiveHoursGrid Empty { get; } = new(new int[Days]);

    /// <summary>Every night from 1 AM to 5 AM (hours 1, 2, 3 and 4), the spec's default (D5).</summary>
    public static ActiveHoursGrid Default { get; } = FromEveryDay(1, 5);

    /// <summary>Every day active for the hours from <paramref name="startHour"/> up to, not including, <paramref name="endHour"/>.</summary>
    public static ActiveHoursGrid FromEveryDay(int startHour, int endHour)
    {
        if (startHour is < 0 or >= HoursPerDay || endHour is < 0 or > HoursPerDay || endHour < startHour)
        {
            throw new ArgumentOutOfRangeException(nameof(startHour), "Hours must be 0-24 with the start before the end.");
        }
        var mask = 0;
        for (var hour = startHour; hour < endHour; hour++)
        {
            mask |= 1 << hour;
        }
        var days = new int[Days];
        Array.Fill(days, mask);
        return new ActiveHoursGrid(days);
    }

    /// <summary>True when every one of the 168 hours is active.</summary>
    public bool IsAlwaysActive => _days.All(mask => mask == AllHoursMask);

    /// <summary>True when no hour is active.</summary>
    public bool IsEmpty => _days.All(mask => mask == 0);

    private const int AllHoursMask = (1 << HoursPerDay) - 1;

    public bool IsActive(DayOfWeek day, int hour)
    {
        if (hour is < 0 or >= HoursPerDay)
        {
            throw new ArgumentOutOfRangeException(nameof(hour));
        }
        return (_days[(int)day] & (1 << hour)) != 0;
    }

    /// <summary>True when the hour containing <paramref name="moment"/> is active.</summary>
    public bool IsActiveAt(DateTimeOffset moment) => IsActive(moment.DayOfWeek, moment.Hour);

    /// <summary>A copy with one hour switched on or off.</summary>
    public ActiveHoursGrid With(DayOfWeek day, int hour, bool active)
    {
        if (hour is < 0 or >= HoursPerDay)
        {
            throw new ArgumentOutOfRangeException(nameof(hour));
        }
        var copy = (int[])_days.Clone();
        copy[(int)day] = active ? copy[(int)day] | (1 << hour) : copy[(int)day] & ~(1 << hour);
        return new ActiveHoursGrid(copy);
    }

    /// <summary>
    /// When the active run that contains <paramref name="moment"/> ends (the top of the first inactive hour), or null when the
    /// hour is not active or every hour of the week is active.
    /// </summary>
    public DateTimeOffset? ActiveRunEnd(DateTimeOffset moment)
    {
        if (!IsActiveAt(moment) || IsAlwaysActive)
        {
            return null;
        }
        var cursor = TopOfHour(moment);
        for (var step = 1; step <= Days * HoursPerDay; step++)
        {
            cursor = cursor.AddHours(1);
            if (!IsActiveAt(cursor))
            {
                return cursor;
            }
        }
        return null;
    }

    /// <summary>When the next active hour begins after <paramref name="moment"/>, or null when no hour is active.</summary>
    public DateTimeOffset? NextActiveStart(DateTimeOffset moment)
    {
        if (IsEmpty)
        {
            return null;
        }
        var cursor = TopOfHour(moment);
        for (var step = 1; step <= Days * HoursPerDay; step++)
        {
            cursor = cursor.AddHours(1);
            if (IsActiveAt(cursor))
            {
                return cursor;
            }
        }
        return null;
    }

    /// <summary>The compact stored form, for example <c>00001E,00001E,...</c>.</summary>
    public string Serialize()
    {
        var text = new StringBuilder();
        for (var day = 0; day < Days; day++)
        {
            if (day > 0)
            {
                text.Append(',');
            }
            text.Append(_days[day].ToString("X6", CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }

    /// <summary>Reads the stored form. Returns false (and the default grid) for anything that is not seven 6-digit hex days.</summary>
    public static bool TryParse(string? text, out ActiveHoursGrid grid)
    {
        grid = Default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        var parts = text.Trim().Split(',');
        if (parts.Length != Days)
        {
            return false;
        }
        var days = new int[Days];
        for (var day = 0; day < Days; day++)
        {
            var part = parts[day].Trim();
            if (part.Length != 6
                || !int.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var mask)
                || (mask & ~AllHoursMask) != 0)
            {
                return false;
            }
            days[day] = mask;
        }
        grid = new ActiveHoursGrid(days);
        return true;
    }

    /// <summary>Reads the stored form, or the default grid when it is missing or damaged.</summary>
    public static ActiveHoursGrid ParseOrDefault(string? text) => TryParse(text, out var grid) ? grid : Default;

    public bool Equals(ActiveHoursGrid? other) => other is not null && _days.AsSpan().SequenceEqual(other._days);

    public override bool Equals(object? obj) => Equals(obj as ActiveHoursGrid);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var mask in _days)
        {
            hash.Add(mask);
        }
        return hash.ToHashCode();
    }

    public override string ToString() => Serialize();

    private static DateTimeOffset TopOfHour(DateTimeOffset moment)
        => new(moment.Year, moment.Month, moment.Day, moment.Hour, 0, 0, moment.Offset);
}
