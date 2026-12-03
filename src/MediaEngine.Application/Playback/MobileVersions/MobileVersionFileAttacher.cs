using System.Collections.Concurrent;
using System.Threading.Channels;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Videos;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Attaches a copy found beside a film to that film's version record (spec D15, A8, WP8). The scanner and the watcher hand over every
/// <c>Title (Year) - Mobile.mp4</c> they pass and never import it as a film; this is what makes use of it, so a rebuilt data store or a restored
/// backup finds the copies already there instead of converting every film again.
/// <list type="bullet">
/// <item>A copy that is as long as its film (within a few seconds) becomes the film's ready version.</item>
/// <item>A copy that is not (a different cut, a half-written file) leaves the version waiting, and the conversion work makes it afresh.</item>
/// <item>A copy that has been deleted from a version that said it was ready puts that version back to waiting.</item>
/// <item>Nothing is attached in a Read-only folder, and nothing is ever written here.</item>
/// </list>
/// The scanner calls this on every sweep and must not wait, so the seam only queues the path; a background reader does the checking.
/// </summary>
public sealed class MobileVersionFileAttacher(
    MediaVersionRepository versions,
    IFFmpegService ffmpeg,
    MobileVersionFolderPolicy policy,
    TimeProvider clock,
    ILogger<MobileVersionFileAttacher> logger) : BackgroundService, IVideoVersionFileObserver
{
    private readonly Channel<VideoVersionFile> _seen = Channel.CreateBounded<VideoVersionFile>(
        new BoundedChannelOptions(2048) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    // A copy is looked at again only when the file changed, or after a while: a folder is passed on every sweep.
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, long Length, DateTime Written)> _checked = new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromMinutes(30);

    public void VideoVersionFileSeen(VideoVersionFile version)
    {
        ArgumentNullException.ThrowIfNull(version);
        _seen.Writer.TryWrite(version);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var version in _seen.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await AttachAsync(version, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "A copy found beside a film could not be checked: {Path}", version.Path);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }

    /// <summary>Checks one copy against its film and records the result. Returns true when the copy is now the film's ready version.</summary>
    public async Task<bool> AttachAsync(VideoVersionFile version, CancellationToken ct)
    {
        var label = version.Label.Equals("High", StringComparison.OrdinalIgnoreCase) ? VersionLabel.High : VersionLabel.Mobile;
        var wire = label == VersionLabel.High ? MediaVersionLabels.High : MediaVersionLabels.Mobile;

        var film = await versions.FindFilmFileByPathAsync(version.BaseFilePath, ct).ConfigureAwait(false);
        if (film is null || !policy.IsManaged(film.FilePath))
        {
            return false;
        }

        // Only the exact copy Library makes (<film name> - Mobile.mp4 or - High.mp4, beside the film) is ever attached, so a person's own file with a
        // similar name (a .mkv, another folder) is never taken over and later deleted by Remove or clean-up.
        if (!MobileVersionFileRemover.IsLibraryCopy(film.FilePath, version.Path, label))
        {
            logger.LogInformation("The file {Path} is not named like a copy Library makes for its film; it is left alone", version.Path);
            return false;
        }

        var existing = await versions.GetAsync(film.AssetId, wire, ct).ConfigureAwait(false);
        if (existing is { State: MediaVersionStates.Removed or MediaVersionStates.Preparing })
        {
            return false;
        }

        if (!File.Exists(version.Path))
        {
            // A copy that was ready and is gone is made again.
            if (existing is { State: MediaVersionStates.Ready } && PathsEqual(existing.Path, version.Path))
            {
                await versions.SetStateAsync(film.AssetId, wire, MediaVersionStates.Waiting, 0, null, ct).ConfigureAwait(false);
                logger.LogInformation("The {Label} copy {Path} is gone; it will be made again", wire, version.Path);
            }

            _checked.TryRemove(version.Path, out _);
            return false;
        }

        var info = new FileInfo(version.Path);
        if (existing is { State: MediaVersionStates.Ready } && PathsEqual(existing.Path, version.Path)
            && _checked.TryGetValue(version.Path, out var last) && last.Length == info.Length && last.Written == info.LastWriteTimeUtc
            && clock.GetUtcNow() - last.At < LookAgainAfter)
        {
            return true;
        }

        var filmFacts = await ffmpeg.ProbeAsync(film.FilePath, ct).ConfigureAwait(false);
        var copyFacts = await ffmpeg.ProbeAsync(version.Path, ct).ConfigureAwait(false);
        _checked[version.Path] = (clock.GetUtcNow(), info.Length, info.LastWriteTimeUtc);

        if (filmFacts is null || copyFacts is null || !MobileVersionCopyCheck.Matches(filmFacts.Duration, copyFacts.Duration))
        {
            // Not this film's copy as it stands: it is made again (the conversion replaces it in one step). Nothing is deleted here.
            if (existing is null or { State: MediaVersionStates.Ready or MediaVersionStates.Failed })
            {
                await versions.UpsertAsync(
                    (existing ?? NewRow(film.AssetId, wire)) with
                    {
                        State = MediaVersionStates.Waiting,
                        Path = null,
                        SizeBytes = 0,
                        ProgressPct = 0,
                        RetryCount = 0,
                        LastError = null,
                    }, ct).ConfigureAwait(false);
            }

            logger.LogInformation("The copy {Path} does not match its film; it will be made again", version.Path);
            return false;
        }

        var contents = MobileVersionCopyCheck.DescribeExisting(label, copyFacts);
        if (existing is null)
        {
            await versions.AddIfMissingAsync(NewRow(film.AssetId, wire), ct).ConfigureAwait(false);
        }

        await versions.MarkReadyAsync(
            film.AssetId, wire, version.Path, info.Length, contents.Picture, contents.Audio, contents.Subtitles, contents.AudioLanguage, ct).ConfigureAwait(false);
        logger.LogInformation("The existing {Label} copy {Path} was attached to its film", wire, version.Path);
        return true;
    }

    private MediaVersionRow NewRow(Guid assetId, string label) => new(
        Guid.NewGuid(), assetId, label, MediaVersionStates.Waiting, null, 0, 0, null, null, null, null, clock.GetUtcNow(), null, null, false, false, null, null, 0);

    private static bool PathsEqual(string? left, string right) =>
        left is not null && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
}
