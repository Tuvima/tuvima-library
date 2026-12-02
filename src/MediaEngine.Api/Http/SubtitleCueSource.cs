using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Api.Http;

/// <summary>
/// Reads the lines' times of the subtitles the Engine already holds for a file (spec player-conveniences D3): a text stream it has read out
/// of the video, or a subtitle it keeps for the file. Only reads; a subtitle that has not been read out of the video yet is not read here.
/// </summary>
public sealed class SubtitleCueSource(IMediaAssetRepository assets, ITextTrackRepository textTracks) : ISubtitleCueSource
{
    public async Task<IReadOnlyList<double>?> ReadStartsAsync(Guid assetId, string track, CancellationToken ct)
    {
        var path = await FindPathAsync(assetId, track.Trim(), ct).ConfigureAwait(false);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        var starts = SubtitleCueReader.ReadStarts(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
        return starts.Count == 0 ? null : starts;
    }

    private async Task<string?> FindPathAsync(Guid assetId, string track, CancellationToken ct)
    {
        if (track.StartsWith("s:", StringComparison.Ordinal))
        {
            if (!int.TryParse(track.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var stream))
            {
                return null;
            }

            var asset = await assets.FindByIdAsync(assetId, ct).ConfigureAwait(false);
            return asset is null || string.IsNullOrWhiteSpace(asset.FilePathRoot) ? null : EmbeddedSubtitleCache.TryGetReady(assetId, asset.FilePathRoot, stream);
        }

        var language = track.StartsWith("t:", StringComparison.Ordinal) ? track[2..] : track;
        var kept = await textTracks.GetPreferredAsync(assetId, TextTrackKind.Subtitles, language, ct).ConfigureAwait(false);
        return kept is null || string.IsNullOrWhiteSpace(kept.LocalPath) ? null : kept.LocalPath;
    }
}
