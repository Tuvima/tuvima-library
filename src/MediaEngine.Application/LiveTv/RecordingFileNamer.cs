using System.Globalization;
using System.Text;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Names a recording's file so the library recognises it as TV (spec live-tv-and-dvr D5): "Show - S01E02 - Title.ts" in a folder named for the
/// show when the guide gave a season and episode, otherwise "Show - 2026-12-02 - Title.ts". While it is recorded it carries an extra ".recording"
/// ending that ingestion ignores, so a file that is still growing is never picked up half written.
/// </summary>
public static class RecordingFileNamer
{
    /// <summary>The ending a file has while it is being recorded.</summary>
    public const string InProgressEnding = ".recording";

    public const string FileEnding = ".ts";

    private const int MaxPart = 100;

    /// <summary>The path for a recording inside the recordings folder, never one that already exists (a number is added when needed).</summary>
    public static string PathFor(string recordingsFolder, LiveTvRecording recording, Func<string, bool>? exists = null)
    {
        exists ??= path => File.Exists(path) || Directory.Exists(path);
        var show = Clean(recording.Title);
        var label = recording is { SeasonNumber: { } season, EpisodeNumber: { } episode }
            ? $"S{season.ToString("00", CultureInfo.InvariantCulture)}E{episode.ToString("00", CultureInfo.InvariantCulture)}"
            : recording.ProgramStartsAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var name = $"{show} - {label}";
        if (!string.IsNullOrWhiteSpace(recording.Subtitle))
        {
            name += " - " + Clean(recording.Subtitle);
        }

        var folder = Path.Combine(recordingsFolder, show);
        var candidate = Path.Combine(folder, name + FileEnding);
        for (var number = 2; exists(candidate) || exists(candidate + InProgressEnding); number++)
        {
            candidate = Path.Combine(folder, $"{name} ({number.ToString(CultureInfo.InvariantCulture)}){FileEnding}");
        }

        return candidate + InProgressEnding;
    }

    /// <summary>The finished name: the in-progress ending taken off. A name that is already taken gets a number.</summary>
    public static string FinishedPath(string inProgressPath, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var target = inProgressPath.EndsWith(InProgressEnding, StringComparison.OrdinalIgnoreCase)
            ? inProgressPath[..^InProgressEnding.Length]
            : inProgressPath;
        var folder = Path.GetDirectoryName(target) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(target);
        var extension = Path.GetExtension(target);
        var candidate = target;
        for (var number = 2; exists(candidate); number++)
        {
            candidate = Path.Combine(folder, $"{stem} ({number.ToString(CultureInfo.InvariantCulture)}){extension}");
        }

        return candidate;
    }

    /// <summary>Takes out what a file name cannot hold and shortens it.</summary>
    internal static string Clean(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            builder.Append(Array.IndexOf(invalid, character) >= 0 || char.IsControl(character) ? ' ' : character);
        }

        var cleaned = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (cleaned.Length > MaxPart)
        {
            cleaned = cleaned[..MaxPart].TrimEnd('.', ' ');
        }

        return cleaned.Length == 0 ? "Recording" : cleaned;
    }
}
