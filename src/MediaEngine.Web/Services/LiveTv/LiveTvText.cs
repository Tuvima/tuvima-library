using System.Globalization;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Web.Services.Formatting;

namespace MediaEngine.Web.Services.LiveTv;

/// <summary>The plain words Live TV screens use for times, sizes and states. No wording lives in a component's code-behind twice.</summary>
public static class LiveTvText
{
    /// <summary>"8:00 PM" in the computer's own time zone.</summary>
    public static string Time(DateTimeOffset moment) => moment.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

    /// <summary>"Tonight 8:00 PM", "Tomorrow 10:30 PM" or "Fri 8:00 PM", read against <paramref name="now"/>.</summary>
    public static string DayAndTime(DateTimeOffset moment, DateTimeOffset now)
    {
        var local = moment.ToLocalTime();
        var today = now.ToLocalTime().Date;
        var clock = local.ToString("t", CultureInfo.CurrentCulture);
        if (local.Date == today)
        {
            return local.Hour >= 17 ? $"Tonight {clock}" : $"Today {clock}";
        }

        if (local.Date == today.AddDays(1))
        {
            return $"Tomorrow {clock}";
        }

        return local.Date < today
            ? $"{local.ToString("ddd d MMM", CultureInfo.CurrentCulture)} {clock}"
            : $"{local.ToString("ddd", CultureInfo.CurrentCulture)} {clock}";
    }

    /// <summary>"8:00 PM to 9:00 PM".</summary>
    public static string Range(DateTimeOffset start, DateTimeOffset end) => $"{Time(start)} to {Time(end)}";

    /// <summary>"412 GB" (or the plain "Nothing yet" for an empty folder).</summary>
    public static string Size(long bytes) => bytes <= 0 ? "Nothing yet" : DisplayFormat.FormatFileSize(bytes) ?? "Nothing yet";

    /// <summary>The state of a recording in a word or two.</summary>
    public static string RecordingState(string state) => state switch
    {
        LiveTvRecordingStates.Scheduled => "Booked",
        LiveTvRecordingStates.Conflict => "Conflict",
        LiveTvRecordingStates.Recording => "Recording",
        LiveTvRecordingStates.Recorded => "Recorded",
        LiveTvRecordingStates.Partial => "Ended early",
        LiveTvRecordingStates.Failed => "Failed",
        LiveTvRecordingStates.Missed => "Missed",
        LiveTvRecordingStates.Cancelled => "Cancelled",
        _ => state,
    };

    /// <summary>"S2 E5 · Episode name", or just the name, or null.</summary>
    public static string? EpisodeLine(int? season, int? episode, string? subtitle)
    {
        var number = season is { } s && episode is { } e ? $"S{s} E{e}" : episode is { } only ? $"E{only}" : null;
        return (number, string.IsNullOrWhiteSpace(subtitle) ? null : subtitle) switch
        {
            (null, null) => null,
            ({ } n, null) => n,
            (null, { } t) => t,
            ({ } n, { } t) => $"{n} · {t}",
        };
    }

    /// <summary>The refresh schedules a person may choose, as words.</summary>
    public static string RefreshEvery(int minutes) => minutes switch
    {
        <= 0 => "Only when I ask",
        60 => "Hourly",
        1440 => "Every night",
        10080 => "Weekly",
        _ => $"Every {minutes} minutes",
    };

    /// <summary>How a source reads in a list: "4 tuners · 1 in use" or "2 streams at once".</summary>
    public static string SourceLine(LiveTvSourceDto source, int? inUse)
    {
        var parts = new List<string>();
        if (source.Kind == LiveTvSourceKindNames.NetworkTuner)
        {
            parts.Add(source.TunerCount == 1 ? "1 tuner" : $"{source.TunerCount} tuners");
            if (inUse is not null)
            {
                parts.Add(inUse > 0 ? $"{inUse} in use" : "none in use");
            }
        }
        else
        {
            parts.Add(source.StreamsAtOnce == 1 ? "1 stream at once" : $"{source.StreamsAtOnce} streams at once");
        }

        return string.Join(" · ", parts);
    }
}
