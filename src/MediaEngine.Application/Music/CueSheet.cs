using System.Globalization;

namespace MediaEngine.Application.Music;

/// <summary>One track of a CUE sheet: where it starts in the audio file, and where it ends (null for the last track of a file, which runs to the end).</summary>
public sealed record CueTrack(int Number, string Title, string? Performer, string FileName, double StartSeconds, double? EndSeconds)
{
    public double? DurationSeconds => EndSeconds is { } end ? Math.Max(0, end - StartSeconds) : null;
}

/// <summary>A parsed CUE sheet (spec music-similar-songs-and-radio D7). The audio file is never touched; the sheet only says where each track starts.</summary>
public sealed record CueSheet(string? AlbumTitle, string? AlbumPerformer, string? Genre, int? Year, IReadOnlyList<string> Files, IReadOnlyList<CueTrack> Tracks);

/// <summary>Reads the text of a CUE sheet.</summary>
public static class CueSheetParser
{
    private const double FramesPerSecond = 75d;

    /// <summary>The sheet in <paramref name="text"/>, or null when it has no track with a start time.</summary>
    public static CueSheet? Parse(string text)
    {
        string? albumTitle = null, albumPerformer = null, genre = null;
        int? year = null;
        var files = new List<string>();
        var tracks = new List<PendingTrack>();
        string? currentFile = null;
        PendingTrack? current = null;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0)
            {
                continue;
            }

            var (command, rest) = SplitCommand(line);
            switch (command.ToUpperInvariant())
            {
                case "REM":
                    {
                        var (field, value) = SplitCommand(rest);
                        if (current is null && field.Equals("GENRE", StringComparison.OrdinalIgnoreCase))
                        {
                            genre = Unquote(value);
                        }
                        else if (current is null && field.Equals("DATE", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(Unquote(value).AsSpan(0, Math.Min(4, Unquote(value).Length)), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                        {
                            year = parsed;
                        }

                        break;
                    }

                case "FILE":
                    currentFile = FileName(rest);
                    if (!files.Contains(currentFile, StringComparer.OrdinalIgnoreCase))
                    {
                        files.Add(currentFile);
                    }

                    current = null;
                    break;

                case "TRACK":
                    var number = int.TryParse(rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : tracks.Count + 1;
                    current = new PendingTrack { Number = number, File = currentFile ?? string.Empty };
                    tracks.Add(current);
                    break;

                case "TITLE":
                    if (current is null)
                    {
                        albumTitle = Unquote(rest);
                    }
                    else
                    {
                        current.Title = Unquote(rest);
                    }

                    break;

                case "PERFORMER":
                    if (current is null)
                    {
                        albumPerformer = Unquote(rest);
                    }
                    else
                    {
                        current.Performer = Unquote(rest);
                    }

                    break;

                case "INDEX" when current is not null:
                    {
                        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length == 2 && parts[0] == "01" && TryParseTime(parts[1], out var seconds))
                        {
                            current.Start = seconds;
                        }

                        break;
                    }
            }
        }

        var ready = tracks.Where(track => track.Start is not null && track.File.Length > 0).ToList();
        if (ready.Count == 0)
        {
            return null;
        }

        var result = new List<CueTrack>(ready.Count);
        for (var i = 0; i < ready.Count; i++)
        {
            var track = ready[i];
            // A track ends where the next track of the same file starts; the last track of a file runs to the end of it.
            var next = ready.Skip(i + 1).FirstOrDefault(candidate => string.Equals(candidate.File, track.File, StringComparison.OrdinalIgnoreCase));
            var end = next?.Start is { } nextStart && nextStart > track.Start ? nextStart : (double?)null;
            result.Add(new CueTrack(track.Number, track.Title ?? $"Track {track.Number}", track.Performer ?? albumPerformer, track.File, track.Start!.Value, end));
        }

        return new CueSheet(albumTitle, albumPerformer, genre, year, files, result);
    }

    internal static bool TryParseTime(string text, out double seconds)
    {
        seconds = 0;
        var parts = text.Split(':');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var secs)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var frames)
            || secs > 59 || frames > 74)
        {
            return false;
        }

        seconds = minutes * 60d + secs + frames / FramesPerSecond;
        return true;
    }

    private static (string Command, string Remainder) SplitCommand(string line)
    {
        var space = line.IndexOf(' ');
        return space < 0 ? (line, string.Empty) : (line[..space], line[(space + 1)..].Trim());
    }

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"' ? trimmed[1..^1] : trimmed;
    }

    // FILE "name with spaces.flac" WAVE  or  FILE name.flac WAVE
    private static string FileName(string rest)
    {
        var trimmed = rest.Trim();
        if (trimmed.StartsWith('"'))
        {
            var close = trimmed.IndexOf('"', 1);
            return close > 0 ? trimmed[1..close] : trimmed.Trim('"');
        }

        var space = trimmed.LastIndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }

    private sealed class PendingTrack
    {
        public int Number { get; init; }
        public string File { get; init; } = string.Empty;
        public string? Title { get; set; }
        public string? Performer { get; set; }
        public double? Start { get; set; }
    }
}
