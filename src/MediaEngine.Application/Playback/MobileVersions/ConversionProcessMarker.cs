using System.Globalization;
using MediaEngine.Domain.Models;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// A small note kept in a version's pieces folder while the video tool runs for it: which process it is (id, start time and program file). If
/// the Engine is killed the tool can outlive it and keep writing into the same folder; the next start reads the note, checks the process still
/// running under that id is the very same one, and ends it before the conversion is started again. A process is never found by name.
/// </summary>
internal static class ConversionProcessMarker
{
    internal const string FileName = "encoder-process.txt";

    /// <summary>How far apart two readings of one process's start time may be (the system clock is only so exact).</summary>
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);

    internal static void Write(string folder, BackgroundProcessStart start, ILogger logger)
    {
        try
        {
            File.WriteAllLines(
                Path.Combine(folder, FileName),
                [start.ProcessId.ToString(CultureInfo.InvariantCulture), start.StartedAt.UtcTicks.ToString(CultureInfo.InvariantCulture), start.ExecutablePath]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The conversion goes on; only the safety net after a kill is missing for this process.
            logger.LogWarning(ex, "Could not note the video tool process in {Folder}", folder);
        }
    }

    internal static BackgroundProcessStart? Read(string folder)
    {
        var path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
        {
            return null;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // Unreadable means unverifiable, so nothing is ended.
        }

        return lines.Length >= 3
            && int.TryParse(lines[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
            && long.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)
            && ticks > 0 && ticks <= DateTimeOffset.MaxValue.Ticks
            && lines[2].Length > 0
                ? new BackgroundProcessStart(id, new DateTimeOffset(ticks, TimeSpan.Zero), lines[2])
                : null;
    }

    internal static void Delete(string folder)
    {
        try
        {
            File.Delete(Path.Combine(folder, FileName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A note that stays is harmless: the next start finds no such process and removes it.
        }
    }

    /// <summary>Whether the running process is the one that was noted: same start time (to the second) and the same program file.</summary>
    internal static bool IsTheSameProcess(BackgroundProcessStart noted, RunningProcessFacts running)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return running.ExecutablePath is not null
            && string.Equals(running.ExecutablePath, noted.ExecutablePath, comparison)
            && (running.StartedAt - noted.StartedAt).Duration() <= StartTolerance;
    }
}
