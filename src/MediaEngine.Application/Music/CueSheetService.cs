using System.Text;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>One track a CUE sheet shows for a one-file album.</summary>
public sealed record CueTrackItem(int Number, string Title, string Artist, double StartSeconds, double? DurationSeconds);

/// <summary>The tracks a CUE sheet lists beside one big audio file.</summary>
public sealed record CueTracksResult(Guid WorkId, Guid AssetId, string? AlbumTitle, int? Year, IReadOnlyList<CueTrackItem> Tracks);

/// <summary>
/// Finds and reads the CUE sheet beside a one-file album (spec music-similar-songs-and-radio D7: FLAC, APE or WV). The audio file and the sheet
/// are only read, never changed. Splitting the album into separate library songs and playing them gaplessly is the ingestion and player
/// side of the spec and builds on this reading.
/// </summary>
public sealed class CueSheetService(SongFactsReadRepository facts)
{
    private const long MaxSheetBytes = 1024 * 1024;

    private static readonly HashSet<string> OneFileAlbumExtensions = new(StringComparer.OrdinalIgnoreCase) { ".flac", ".ape", ".wv" };

    /// <summary>Null when the song is not one the caller may see, its file has no CUE sheet, or the sheet lists no usable track.</summary>
    public async Task<CueTracksResult?> ReadAsync(Guid workId, IReadOnlySet<Guid>? allowedWorkIds, CancellationToken ct)
    {
        if (allowedWorkIds is not null && !allowedWorkIds.Contains(workId))
        {
            return null;
        }

        var song = (await facts.GetAsync([workId], ct).ConfigureAwait(false)).FirstOrDefault();
        if (song?.AssetId is not { } assetId)
        {
            return null;
        }

        var audioPath = await facts.GetAssetFilePathAsync(assetId, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(audioPath) || !OneFileAlbumExtensions.Contains(Path.GetExtension(audioPath)))
        {
            return null;
        }

        var sheet = await FindSheetAsync(audioPath, ct).ConfigureAwait(false);
        if (sheet is null)
        {
            return null;
        }

        var audioName = Path.GetFileName(audioPath);
        var tracks = sheet.Tracks
            .Where(track => string.Equals(Path.GetFileName(track.FileName), audioName, StringComparison.OrdinalIgnoreCase))
            .Select(track => new CueTrackItem(
                track.Number,
                track.Title,
                ArtistCreditParser.FormatDisplay(ArtistCreditParser.Parse(track.Performer)),
                Math.Round(track.StartSeconds, 3),
                track.DurationSeconds is { } duration ? Math.Round(duration, 3) : null))
            .ToList();
        return tracks.Count == 0 ? null : new CueTracksResult(workId, assetId, sheet.AlbumTitle, sheet.Year, tracks);
    }

    /// <summary>The sheet that goes with an audio file: one with the same name, or any sheet in the folder that names the file.</summary>
    internal static async Task<CueSheet?> FindSheetAsync(string audioPath, CancellationToken ct)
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
            if (new FileInfo(path).Length > MaxSheetBytes)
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
