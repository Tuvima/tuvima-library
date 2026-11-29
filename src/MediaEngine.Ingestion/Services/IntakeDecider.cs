using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Services;

/// <summary>What intake does with a file it was told about.</summary>
public enum IntakeAction
{
    /// <summary>Nothing is known about this version of the file: read it.</summary>
    Take,

    /// <summary>Work on this file was left unfinished: carry on with it.</summary>
    Resume,

    /// <summary>This version of the file is already done, or it is Library's own write-back: leave it alone.</summary>
    Skip,
}

/// <summary>The decision, and the unfinished operation to carry on with when it is <see cref="IntakeAction.Resume"/>.</summary>
public sealed record IntakeDecision(IntakeAction Action, MediaOperation? Operation);

/// <summary>
/// The one decision every way in uses: the start-up scan, live folder events, the polling sweep and Scan now (spec "Safe
/// intake and recovery" D6). A finished job only stops Library repeating work for the same version of the file (same
/// place, size and changed-time). A different version is read again. An older unfinished job for the place is resumed.
/// Library's own write-back is not a change: the hash cache records the file's new fingerprint, and a file whose current
/// fingerprint maps to the hash its record already holds is left alone.
/// </summary>
public sealed class IntakeDecider
{
    private readonly IMediaOperationRepository? _operations;
    private readonly IMediaAssetRepository _assets;
    private readonly IFileHashCacheRepository? _hashCache;
    private readonly ILogger _logger;

    public IntakeDecider(
        IMediaOperationRepository? operations,
        IMediaAssetRepository assets,
        IFileHashCacheRepository? hashCache,
        ILogger logger)
    {
        _operations = operations;
        _assets = assets;
        _hashCache = hashCache;
        _logger = logger;
    }

    /// <summary>True for a job that has ended, one way or another.</summary>
    public static bool IsTerminal(MediaOperation operation) =>
        operation.Status is MediaOperationStatus.Succeeded
            or MediaOperationStatus.NoResult
            or MediaOperationStatus.MissingConfirmed
            or MediaOperationStatus.NotApplicable
            or MediaOperationStatus.Blocked
            or MediaOperationStatus.FailedTerminal
            or MediaOperationStatus.DeadLettered
            or MediaOperationStatus.Cancelled
            or MediaOperationStatus.Skipped;

    /// <summary>The key of one version of a file: its place, size and changed-time. Capitals count where the storage tells them apart.</summary>
    public static string BuildKey(string path) => BuildKey(path, lowerCase: OperatingSystem.IsWindows());

    /// <summary>The key older versions of Library wrote (always lower case), still recognised so no finished job is forgotten.</summary>
    public static string BuildLegacyKey(string path) => BuildKey(path, lowerCase: true);

    private static string BuildKey(string path, bool lowerCase)
    {
        var normalized = Path.GetFullPath(path).Replace('\\', '/').Trim();
        if (lowerCase)
        {
            normalized = normalized.ToLowerInvariant();
        }

        try
        {
            var info = new FileInfo(path);
            var length = info.Exists ? info.Length : 0;
            var lastWrite = info.Exists ? info.LastWriteTimeUtc.Ticks : 0;
            return $"ingestion:file:{normalized}:{length}:{lastWrite}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _ = ex;
            return $"ingestion:file:{normalized}:0:0";
        }
    }

    public async Task<IntakeDecision> DecideAsync(string path, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(path);
        if (_operations is not null)
        {
            try
            {
                var sameVersion = await _operations.GetByIdempotencyKeyAsync(BuildKey(path), ct).ConfigureAwait(false);
                if (sameVersion is null && !OperatingSystem.IsWindows())
                {
                    sameVersion = await _operations.GetByIdempotencyKeyAsync(BuildLegacyKey(path), ct).ConfigureAwait(false);
                }

                if (sameVersion is not null)
                {
                    return IsTerminal(sameVersion)
                        ? new IntakeDecision(IntakeAction.Skip, sameVersion)
                        : new IntakeDecision(IntakeAction.Resume, sameVersion);
                }

                // An older version's unfinished work is carried on; its finished work says nothing about this version.
                var unfinished = await _operations.GetActiveBySourcePathAsync(fullPath, ct).ConfigureAwait(false);
                if (unfinished is not null)
                {
                    return new IntakeDecision(IntakeAction.Resume, unfinished);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Durable ingestion operation lookup failed for {Path}", path);
            }
        }

        return await IsOwnWriteBackAsync(fullPath, ct).ConfigureAwait(false)
            ? new IntakeDecision(IntakeAction.Skip, null)
            : new IntakeDecision(IntakeAction.Take, null);
    }

    /// <summary>
    /// A tracked file whose current size and changed-time map to the hash its record holds is one Library itself last wrote or
    /// already read; it is not a change.
    /// </summary>
    private async Task<bool> IsOwnWriteBackAsync(string fullPath, CancellationToken ct)
    {
        if (_hashCache is null || !File.Exists(fullPath))
        {
            return false;
        }

        try
        {
            var asset = await _assets.FindByPathRootAsync(fullPath, ct).ConfigureAwait(false);
            if (asset is null)
            {
                return false;
            }

            var info = new FileInfo(fullPath);
            var cached = await _hashCache.TryGetAsync(
                fullPath, info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), ct).ConfigureAwait(false);
            return !string.IsNullOrWhiteSpace(cached)
                && string.Equals(cached, asset.ContentHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not check whether {Path} is Library's own write-back; reading it", fullPath);
            return false;
        }
    }
}
