using MediaEngine.Contracts.LiveTv;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>One cell of a channel's row in the guide grid: a program (or an empty stretch) across a run of half-hour slots.</summary>
/// <param name="Program">The program, or null for a stretch the guide has nothing for.</param>
/// <param name="StartSlot">The first half-hour slot of the window the cell covers (0-based).</param>
/// <param name="SpanSlots">How many slots it covers.</param>
/// <param name="IsNow">True when the program is on at the guide's own "now".</param>
public sealed record LiveTvGuideCell(LiveTvProgramDto? Program, int StartSlot, int SpanSlots, bool IsNow);

/// <summary>
/// The pure rules of the guide grid (spec live-tv-and-dvr section 4): time across in half-hour slots, channels down, the program on now
/// highlighted. A program that starts before the window or ends after it is clipped to it; two programs that overlap in the guide never draw
/// over each other; a stretch with no program is left empty.
/// </summary>
public static class LiveTvGuideLayout
{
    public const int SlotMinutes = 30;

    /// <summary>The half hour at or before a moment, so the grid's columns line up with how a broadcast schedules.</summary>
    public static DateTimeOffset RoundDownToSlot(DateTimeOffset moment)
    {
        var minutes = moment.Minute - (moment.Minute % SlotMinutes);
        return new DateTimeOffset(moment.Year, moment.Month, moment.Day, moment.Hour, minutes, 0, moment.Offset);
    }

    public static IReadOnlyList<DateTimeOffset> Slots(DateTimeOffset windowStart, int slotCount) =>
        [.. Enumerable.Range(0, Math.Max(0, slotCount)).Select(index => windowStart.AddMinutes(index * SlotMinutes))];

    /// <summary>The row of cells for one channel across the window. A channel with no program in the window has one empty cell across it.</summary>
    public static IReadOnlyList<LiveTvGuideCell> Row(IEnumerable<LiveTvProgramDto> programs, DateTimeOffset windowStart, int slotCount, DateTimeOffset now)
    {
        var windowEnd = windowStart.AddMinutes(slotCount * SlotMinutes);
        var cells = new List<LiveTvGuideCell>();
        var cursor = 0;
        foreach (var program in programs.Where(item => item.EndsAt > windowStart && item.StartsAt < windowEnd).OrderBy(item => item.StartsAt))
        {
            var first = (int)Math.Floor((Max(program.StartsAt, windowStart) - windowStart).TotalMinutes / SlotMinutes);
            var last = (int)Math.Ceiling((Min(program.EndsAt, windowEnd) - windowStart).TotalMinutes / SlotMinutes);
            first = Math.Max(first, cursor);
            last = Math.Min(last, slotCount);
            if (last <= first)
            {
                continue;
            }

            if (first > cursor)
            {
                cells.Add(new LiveTvGuideCell(null, cursor, first - cursor, false));
            }

            cells.Add(new LiveTvGuideCell(program, first, last - first, program.StartsAt <= now && now < program.EndsAt));
            cursor = last;
        }

        if (cursor < slotCount)
        {
            cells.Add(new LiveTvGuideCell(null, cursor, slotCount - cursor, false));
        }

        return cells;
    }

    /// <summary>True when the channel has no program at all in the window ("No guide data").</summary>
    public static bool HasNoGuide(IReadOnlyList<LiveTvGuideCell> row) => row.All(cell => cell.Program is null);

    private static DateTimeOffset Max(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;
}
