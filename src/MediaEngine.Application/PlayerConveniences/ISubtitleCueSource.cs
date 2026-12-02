namespace MediaEngine.Application.PlayerConveniences;

/// <summary>
/// Reads when each line of one of a file's subtitles appears, for automatic sync (spec player-conveniences D3). The Engine implements it
/// over the subtitle files it keeps and the text it has read out of the video; nothing is written.
/// </summary>
public interface ISubtitleCueSource
{
    /// <summary>
    /// The seconds the lines of the named subtitle appear. <paramref name="track"/> is a track key (<c>s:3</c> for a stream inside the file,
    /// <c>t:en</c> for a subtitle the Engine keeps) or a bare language. Null when that subtitle cannot be read.
    /// </summary>
    Task<IReadOnlyList<double>?> ReadStartsAsync(Guid assetId, string track, CancellationToken ct);
}
