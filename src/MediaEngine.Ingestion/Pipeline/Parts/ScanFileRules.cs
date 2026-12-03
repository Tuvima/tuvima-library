using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Videos;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The rules for which files a scan and the watcher leave alone, and how a folder path is written.</summary>
internal static class ScanFileRules
{
    /// <summary>
    /// True when the file is one that stayed on disk when its title was deleted from the library, so it must not be ingested again.
    /// A check that fails is logged and answers true: the file is left alone for this pass, so a deleted title cannot come back because the
    /// check could not run. Untracked files are looked at again on every pass, so a genuinely new file is only delayed.
    /// </summary>
    internal static async Task<bool> IsExcludedScanFileAsync(
        IExcludedSourceFileFilter? excludedFileFilter, ILogger logger, string filePath, CancellationToken ct)
    {
        if (excludedFileFilter is null)
        {
            return false;
        }

        try
        {
            return await excludedFileFilter.ShouldSkipAsync(filePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check {FileName} against the excluded files; skipping it this pass", Path.GetFileName(filePath));
            return true;
        }
    }

    internal static bool IsIgnoredScanFile(string filePath) => IgnoresScanFile(filePath, out _);

    /// <summary>
    /// <see cref="IsIgnoredScanFile(string)"/>, also reporting the version copy when the file is one (<c>Dune (2021) - Mobile.mp4</c> beside
    /// <c>Dune (2021).mkv</c>): a copy is never ingested as a film of its own.
    /// </summary>
    internal static bool IgnoresScanFile(string filePath, out VideoVersionFile? version)
    {
        version = null;
        if (filePath.Contains(Path.DirectorySeparatorChar + ".data" + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)
            || filePath.Contains('/' + ".data" + '/', StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsTransientInputPath(filePath)
            || NonMediaExtensions.Contains(Path.GetExtension(filePath)))
        {
            return true;
        }

        if (VideoVersionFileRecogniser.TryRecognise(filePath, out var recognised))
        {
            version = recognised;
            return true;
        }

        return false;
    }

    internal static bool IsTransientInputPath(string filePath)
    {
        var name = Path.GetFileName(filePath);
        return name.StartsWith(".fuse_hidden", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(".nfs", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("~$", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)
            // The Library's own short-lived backup while it writes tags into a file; it is never media to add.
            || name.EndsWith(BackedUpMetadataTagger.BackupSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The full path without a trailing separator. A root (<c>D:\</c> or <c>/</c>) keeps its separator, because trimming it
    /// would give a drive-relative or empty path.
    /// </summary>
    internal static string NormalizeDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    // =========================================================================
    // Polling fallback — safety net when FSW misses events
    // =========================================================================
}
