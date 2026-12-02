using MediaEngine.Ingestion.Videos;

namespace MediaEngine.Ingestion.Contracts;

/// <summary>
/// The seam where the scanner hands over a copy of a film it found beside the film (<c>Dune (2021) - Mobile.mp4</c>). The scan
/// and the watcher never identify such a file; a later work packet (mobile versions spec WP8, the version record) attaches the copy
/// to its film here. Nothing in this seam writes to a library folder.
/// </summary>
public interface IVideoVersionFileObserver
{
    /// <summary>
    /// A version copy was passed by a scan, a sweep or the watcher. It is called every time the file is passed (a folder is scanned
    /// again on every sweep) and also when the copy has just been deleted, so an observer must be idempotent, must check that the file
    /// still exists, must be quick, and must not throw.
    /// </summary>
    void VideoVersionFileSeen(VideoVersionFile version);
}

/// <summary>The default observer: copies are recognised and left out of identification, and nothing else happens yet.</summary>
public sealed class NoVideoVersionFileObserver : IVideoVersionFileObserver
{
    public void VideoVersionFileSeen(VideoVersionFile version)
    {
    }
}
