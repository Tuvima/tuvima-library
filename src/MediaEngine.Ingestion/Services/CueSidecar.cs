using System.Text;
using MediaEngine.Domain.Models;

namespace MediaEngine.Ingestion.Services;

/// <summary>Capture one-file album tracks during inspection. Never open files named inside a sheet.</summary>
public static class CueSidecar
{
    private const long MaxSheetBytes = 1024 * 1024;

    private static readonly HashSet<string> OneFileAlbumExtensions = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".ape", ".wv" };

    public static bool Supports(string path) => OneFileAlbumExtensions.Contains(Path.GetExtension(path));

    public static async Task<MediaProbeResult> WithTracksAsync(string path, MediaProbeResult probe, CancellationToken ct)
    {
        if (!Supports(path) || probe.Chapters.Count > 0)
        {
            return probe;
        }

        CueSheet? sheet;
        try
        {
            sheet = await FindSheetAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return probe;
        }

        if (sheet is null)
        {
            return probe;
        }

        var tracks = sheet.Tracks.Where(track =>
            string.Equals(Path.GetFileName(track.FileName), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)).ToList();
        var duration = probe.Duration.TotalSeconds;
        if (tracks.Count < 2 || tracks.Zip(tracks.Skip(1)).Any(pair => pair.First.StartSeconds >= pair.Second.StartSeconds)
            || (duration > 0 && tracks[^1].StartSeconds >= duration))
        {
            return probe;
        }

        return probe with
        {
            Chapters = tracks.Select((track, index) => new MediaProbeChapter(
                index, track.Title, track.StartSeconds,
                index + 1 < tracks.Count ? tracks[index + 1].StartSeconds : duration > 0 ? duration : null)).ToArray(),
        };
    }

    /// <summary>The sheet that goes with an audio file: one with the same name, or any sheet in the folder that names the file.</summary>
    public static async Task<CueSheet?> FindSheetAsync(string audioPath, CancellationToken ct)
    {
        var folder = Path.GetDirectoryName(audioPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        var audioName = Path.GetFileName(audioPath);
        var sameName = new[] { Path.ChangeExtension(audioPath, ".cue"), audioPath + ".cue" };
        var others = Directory.EnumerateFiles(folder, "*.cue").Where(path => !sameName.Contains(path, StringComparer.OrdinalIgnoreCase));
        foreach (var path in sameName.Where(File.Exists).Concat(others))
        {
            ct.ThrowIfCancellationRequested();
            var text = await ReadTextAsync(path, ct).ConfigureAwait(false);
            if (text is not null && CueSheetParser.Parse(text) is { } sheet
                && sheet.Files.Any(file => string.Equals(Path.GetFileName(file), audioName, StringComparison.OrdinalIgnoreCase)))
            {
                return sheet;
            }
        }

        return null;
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null || info.Length > MaxSheetBytes)
            {
                return null;
            }

            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            try
            {
                // Strict UTF-8 first (with or without a byte order mark); older sheets are Latin-1.
                return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A sheet that cannot be read is the same as no sheet: the album simply stays one file.
            return null;
        }
    }
}
