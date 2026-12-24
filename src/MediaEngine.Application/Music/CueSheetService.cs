using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Services;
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
        if (string.IsNullOrWhiteSpace(audioPath) || !CueSidecar.Supports(audioPath))
        {
            return null;
        }

        var sheet = await CueSidecar.FindSheetAsync(audioPath, ct).ConfigureAwait(false);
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
                track.StartSeconds,
                track.DurationSeconds))
            .ToList();
        return tracks.Count == 0 ? null : new CueTracksResult(workId, assetId, sheet.AlbumTitle, sheet.Year, tracks);
    }
}
