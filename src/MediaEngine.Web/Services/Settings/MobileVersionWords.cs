using System.Globalization;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Formatting;

namespace MediaEngine.Web.Services.Settings;

/// <summary>
/// The plain words for Mobile versions on every Dashboard surface (spec mobile-versions-of-films sections 6, 6b and 6c): the "..." menu row, the
/// editor's Versions tab, the Settings page and the Tools status row. The Engine sends codes and numbers; the sentences are made here so the
/// same state reads the same everywhere.
/// </summary>
public static class MobileVersionWords
{
    public const string MenuLabel = "Mobile version";

    /// <summary>The state a film's "..." menu row shows beside "Mobile version": Ready · 0.9 GB, Preparing · 35%, Waiting for tonight, Paused, Not enough space, Trying again.</summary>
    /// <remarks>The wording comes from the version's own <see cref="FilmVersionDto.QueueState"/>, which any signed-in viewer receives, never from the administrator-only overall status.</remarks>
    public static string MenuState(FilmVersionsDto? film)
    {
        if (film is null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(film.ReadOnlyReason))
        {
            return $"Not available · {film.ReadOnlyReason}";
        }

        var mobile = Mobile(film);
        if (mobile is null)
        {
            return "Not made yet";
        }

        // A failed or removed version has no queue state (its own state says it); every other one is worded from its queue state.
        return mobile.State switch
        {
            MobileVersionWire.StateFailed => "Trying again",
            MobileVersionWire.StateRemoved => "Removed",
            _ => mobile.QueueState switch
            {
                MobileVersionWire.QueueReady => SizeText(mobile.SizeBytes) is { } size ? $"Ready · {size}" : "Ready",
                MobileVersionWire.QueuePreparing => $"Preparing · {Math.Clamp(mobile.ProgressPct, 0, 100)}%",
                MobileVersionWire.QueuePaused => "Paused",
                MobileVersionWire.QueueNotEnoughSpace => "Not enough space",
                MobileVersionWire.QueueCheckingComputer => "Checking this computer",
                MobileVersionWire.QueueTryingAgain => "Trying again",
                MobileVersionWire.QueueReadOnlyFolder => "Not available · folder is read-only",
                _ => "Waiting for tonight",
            },
        };
    }

    /// <summary>The Mobile row of a film's versions, if it has one.</summary>
    public static FilmVersionDto? Mobile(FilmVersionsDto film) =>
        film.Versions.FirstOrDefault(version => string.Equals(version.Label, MobileVersionWire.LabelMobile, StringComparison.OrdinalIgnoreCase));

    public static FilmVersionDto? High(FilmVersionsDto film) =>
        film.Versions.FirstOrDefault(version => string.Equals(version.Label, MobileVersionWire.LabelHigh, StringComparison.OrdinalIgnoreCase));

    public static string LabelText(string label) =>
        string.Equals(label, MobileVersionWire.LabelHigh, StringComparison.OrdinalIgnoreCase) ? "High" : "Mobile";

    /// <summary>The chip beside a version's name in the editor's Versions tab.</summary>
    public static string StateChip(FilmVersionDto version) => version.State switch
    {
        MobileVersionWire.StateReady => "Ready",
        MobileVersionWire.StatePreparing => $"Preparing · {Math.Clamp(version.ProgressPct, 0, 100)}%",
        MobileVersionWire.StateFailed => "Trying again",
        MobileVersionWire.StateRemoved => "Removed",
        _ => "Waiting for tonight",
    };

    /// <summary>The Add High row's quiet line: "About 5.0 GB · about 30 minutes". Empty when the Engine does not know the film's length.</summary>
    public static string HighEstimateLine(FilmVersionsDto film)
    {
        var parts = new List<string>();
        if (film.HighSizeEstimateBytes is { } bytes && SizeText(bytes) is { } size)
        {
            parts.Add($"About {size}");
        }

        if (film.HighTimeEstimateMinutes is { } minutes && Estimate(minutes, null) is { } time)
        {
            parts.Add(parts.Count == 0 ? char.ToUpperInvariant(time[0]) + time[1..] : time);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>The quiet line under a version's name: size, what it holds and when it was last used.</summary>
    public static string VersionLine(FilmVersionDto version)
    {
        var parts = new List<string>();
        if (version.State == MobileVersionWire.StateFailed && !string.IsNullOrWhiteSpace(version.LastError))
        {
            parts.Add(version.LastError!);
        }

        if (version.State == MobileVersionWire.StateReady && SizeText(version.SizeBytes) is { } size)
        {
            parts.Add(size);
        }

        var holds = string.Join(", ", new[] { version.Picture, version.Audio, version.Subtitles }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (holds.Length > 0)
        {
            parts.Add(holds);
        }

        if (version.LastUsedAt is { } used)
        {
            parts.Add($"last used {DisplayFormat.FormatPlainDate(used)}");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>A copy's size as the spec writes it: "0.9 GB" (one decimal of a gigabyte from about 100 MB up), smaller sizes in the app's usual units.</summary>
    public static string? SizeText(long bytes)
    {
        const double gigabyte = 1024d * 1024 * 1024;
        return bytes >= gigabyte / 10
            ? (bytes / gigabyte).ToString("0.0", CultureInfo.InvariantCulture) + " GB"
            : DisplayFormat.FormatFileSize(bytes);
    }

    /// <summary>One sentence for the status card: the Engine's own state text.</summary>
    public static string StateSentence(MobileVersionStatusDto status) =>
        string.IsNullOrWhiteSpace(status.StateText) ? StateFallback(status.State) : status.StateText;

    private static string StateFallback(string state) => state switch
    {
        "off" => "Off",
        "paused" => "Paused",
        "measuring" => "Checking this computer",
        "not_measured" => "This computer has not been measured yet",
        "running" => "Running",
        "waiting" => "Waiting for active hours",
        "idle" => "Waiting for the server to be idle",
        "up_to_date" => "Up to date",
        _ => string.Empty,
    };

    /// <summary>"112 of 480 films done · 368 waiting · about 41 nights at this pace".</summary>
    public static string CountsLine(MobileVersionStatusDto status, MobileVersionHoursGrid? hours)
    {
        var total = Total(status);
        var parts = new List<string> { $"{DisplayFormat.FormatCount(status.DoneCount)} of {DisplayFormat.FormatCount(total)} films done" };
        if (status.WaitingCount > 0)
        {
            parts.Add($"{DisplayFormat.FormatCount(status.WaitingCount)} waiting");
        }

        if (status.FailedCount > 0)
        {
            parts.Add($"{DisplayFormat.FormatCount(status.FailedCount)} could not be made");
        }

        if (status.WaitingCount > 0 && Estimate(status.EstimateMinutes, hours) is { } estimate)
        {
            parts.Add(estimate);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Films with a Mobile version of their own, ready or still to come.</summary>
    public static int Total(MobileVersionStatusDto status) => status.DoneCount + status.WaitingCount + status.FailedCount;

    /// <summary>Percent done for a progress bar; 0 with nothing to do.</summary>
    public static int Percent(MobileVersionStatusDto status) =>
        Total(status) == 0 ? 0 : (int)Math.Round(100.0 * status.DoneCount / Total(status), MidpointRounding.AwayFromZero);

    /// <summary>"about 40 minutes", "about 6 hours" or, with the active hours known, "about 41 nights at this pace".</summary>
    public static string? Estimate(int? minutes, MobileVersionHoursGrid? hours)
    {
        if (minutes is not { } value || value <= 0)
        {
            return null;
        }

        if (value < 90)
        {
            return $"about {value} minutes";
        }

        if (hours is { IsEmpty: false } && value >= 24 * 60 / 2)
        {
            var perNight = Math.Max(1.0, hours.TotalHoursOn * 60.0 / MobileVersionHoursGrid.DayCount);
            var nights = (int)Math.Ceiling(value / perNight);
            return nights == 1 ? "about 1 night at this pace" : $"about {DisplayFormat.FormatCount(nights)} nights at this pace";
        }

        return $"about {(int)Math.Round(value / 60.0, MidpointRounding.AwayFromZero)} hours";
    }

    /// <summary>"Measured 12/1/2026 · NVIDIA RTX 5080".</summary>
    public static string MeasuredLine(IReadOnlyList<MobileVersionMeasurementDto> measurements)
    {
        if (measurements.Count == 0)
        {
            return string.Empty;
        }

        var first = measurements.OrderByDescending(measurement => measurement.MeasuredAt).First();
        var encoder = string.IsNullOrWhiteSpace(first.Encoder) ? null : first.Encoder;
        return encoder is null ? $"Measured {DisplayFormat.FormatPlainDate(first.MeasuredAt)}" : $"Measured {DisplayFormat.FormatPlainDate(first.MeasuredAt)} · {encoder}";
    }

    /// <summary>"14 times faster than playing (a 2 h film takes about 9 minutes)".</summary>
    public static string SpeedText(MobileVersionMeasurementDto measurement)
    {
        if (measurement.TimesRealTime <= 0)
        {
            return "Not measured";
        }

        var times = measurement.TimesRealTime >= 10
            ? Math.Round(measurement.TimesRealTime).ToString("0", CultureInfo.CurrentCulture)
            : measurement.TimesRealTime.ToString("0.#", CultureInfo.CurrentCulture);
        var twoHours = (int)Math.Max(1, Math.Round(120.0 / measurement.TimesRealTime, MidpointRounding.AwayFromZero));
        return $"{times} times faster than playing (a 2 h film takes about {twoHours} {(twoHours == 1 ? "minute" : "minutes")})";
    }

    /// <summary>"Library will start removing unused extra versions in 3 days. 37 versions, 62 GB."</summary>
    public static string WarningTitle(MobileVersionCleanupWarningDto warning, DateTimeOffset now)
    {
        var when = warning.StartsAt is { } starts ? InDays(starts - now) : "soon";
        return $"Library will start removing unused extra versions {when}";
    }

    public static string WarningDetail(MobileVersionCleanupWarningDto warning, MobileVersionStatusDto? status)
    {
        var versions = $"{DisplayFormat.FormatCount(warning.Count)} {(warning.Count == 1 ? "version" : "versions")}";
        var size = SizeText(warning.BytesToFree);
        var line = size is null ? $"{versions}." : $"{versions}, {size}.";
        return status is { StorageLimitBytes: > 0 }
            ? $"{line} Storage is at {(int)Math.Round(100.0 * status.StorageUsedBytes / status.StorageLimitBytes)}% of the limit."
            : line;
    }

    private static string InDays(TimeSpan span)
    {
        if (span <= TimeSpan.Zero)
        {
            return "now";
        }

        var days = (int)Math.Ceiling(span.TotalDays);
        return days <= 1 ? "in 1 day" : $"in {days} days";
    }

    /// <summary>
    /// The Tools row's status: "On · 112 of 480 films done", "Up to date", "Off", "Paused until 3 PM", "Waiting for FFmpeg", or a plain reason.
    /// <paramref name="ffmpegReady"/> is false while the video tool is not ready.
    /// </summary>
    public static ToolsRowStatus ToolsStatus(MobileVersionStatusDto? status, bool ffmpegReady)
    {
        if (status is null)
        {
            return new ToolsRowStatus("unavailable", "Not available", null, "Mobile versions could not be read just now.");
        }

        if (!ffmpegReady)
        {
            return new ToolsRowStatus("waiting", "Waiting for FFmpeg", null, null);
        }

        switch (status.State)
        {
            case "off":
                return new ToolsRowStatus("off", "Off", null, null);
            case "paused":
                return new ToolsRowStatus("paused", StateSentence(status), null, null);
            case "up_to_date":
                return new ToolsRowStatus("on", "Up to date", 100, null);
        }

        var total = Total(status);
        if (total > 0 && status.DoneCount >= total)
        {
            return new ToolsRowStatus("on", "Up to date", 100, null);
        }

        return new ToolsRowStatus("on", $"On · {DisplayFormat.FormatCount(status.DoneCount)} of {DisplayFormat.FormatCount(total)} films done", Percent(status), null);
    }

    /// <summary>True when at least one library can have mobile versions made (a Managed film library with file write-back on).</summary>
    public static bool HasManagedFilmLibrary(MobileVersionStatusDto? status) => status?.Libraries.Any(library => library.Enabled) == true;
}

/// <summary>What the Tools row draws: a code for tests and styling, the status words, an optional progress percent and an optional plain reason.</summary>
public sealed record ToolsRowStatus(string Code, string Text, int? Percent, string? Reason);
