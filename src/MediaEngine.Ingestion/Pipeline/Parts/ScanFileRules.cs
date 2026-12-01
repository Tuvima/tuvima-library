using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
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

    internal static bool IsIgnoredScanFile(string filePath)
    {
        if (filePath.Contains(Path.DirectorySeparatorChar + ".data" + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)
            || filePath.Contains('/' + ".data" + '/', StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsTransientInputPath(filePath)
            || NonMediaExtensions.Contains(Path.GetExtension(filePath));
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
