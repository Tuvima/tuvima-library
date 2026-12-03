using System.IO.Compression;
using System.Text.Json;
using MediaEngine.Storage.Backup;

namespace MediaEngine.Application.Backups;

/// <summary>What the start-up step did with a restore that was waiting to be imported.</summary>
public enum PendingRestoreImportOutcome
{
    /// <summary>No restore was waiting.</summary>
    NothingPending,

    /// <summary>The backup was imported.</summary>
    Imported,

    /// <summary>The import failed; the Engine carries on with the fresh data store.</summary>
    Failed,
}

/// <summary>
/// After <see cref="DatabaseBackupService.ApplyPendingRestore"/> has put the old data store aside, the Engine starts on a fresh one. This
/// reads the staged backup file and puts it into that store (<see cref="BackupRestoreRepository.Import"/>): settings straight back, a
/// person's own state into the waiting area. On success the staged folder and the marker are removed. On failure the marker is renamed so
/// the import is not tried again on every start, and the log names where the previous data store was put aside (never its contents).
/// </summary>
public sealed class PendingRestoreImportService : IPendingRestoreImportService
{
    private readonly BackupRestoreRepository _restore;
    private readonly IBackupPortableValueCodec _codec;
    private readonly string _configDirectory;
    private readonly TimeProvider _clock;
    private readonly ILogger<PendingRestoreImportService> _logger;
    private readonly Action<string> _removeStagedFolder;
    private readonly ICloudRestoredServerKey _serverKey;

    /// <param name="serverKey">Where the server's key goes when the restored backup carries one (a Tuvima Cloud backup, spec tuvima-cloud-backup D5).</param>

    private readonly RestoreImportGate _gate;

    /// <param name="gate">The gate the first scan waits on (spec D24); it is opened when this step ends, however it ends.</param>
    /// <param name="removeStagedFolder">A test seam: removes the staged folder after a committed import. Defaults to deleting it.</param>
    public PendingRestoreImportService(
        BackupRestoreRepository restore,
        IBackupPortableValueCodec codec,
        string configDirectory,
        TimeProvider clock,
        ILogger<PendingRestoreImportService> logger,
        ICloudRestoredServerKey serverKey,
        RestoreImportGate gate,
        Action<string>? removeStagedFolder = null)
    {
        ArgumentNullException.ThrowIfNull(gate);
        _gate = gate;
        _removeStagedFolder = removeStagedFolder ?? (folder => Directory.Delete(folder, recursive: true));
        _serverKey = serverKey;
        _restore = restore;
        _codec = codec;
        _configDirectory = Path.GetFullPath(configDirectory);
        _clock = clock;
        _logger = logger;
    }

    /// <inheritdoc/>
    public PendingRestoreImportOutcome ImportIfPending(CancellationToken ct = default)
    {
        try
        {
            return Import(ct);
        }
        finally
        {
            // Imported, failed, nothing waiting or stopped: the scan that waited for this step may now begin. A failed import carries on
            // with the fresh data store, exactly as before, so it must never hold the Library back.
            _gate.Open();
        }
    }

    private PendingRestoreImportOutcome Import(CancellationToken ct)
    {
        var markerPath = Path.Combine(_configDirectory, RestoreMarkers.ImportFileName);
        if (!File.Exists(markerPath))
        {
            return PendingRestoreImportOutcome.NothingPending;
        }

        // Everything up to and including the import's commit: a failure here is a failed import.
        PendingRestoreImport? marker = null;
        BackupRestoreResult? result;
        try
        {
            marker = JsonSerializer.Deserialize<PendingRestoreImport>(File.ReadAllText(markerPath))
                ?? throw new InvalidDataException("The restore marker is empty.");

            // The import is one transaction under the restore's own id. When that id is already recorded, an earlier start committed
            // it and stopped before cleaning up, so it is not imported twice.
            result = marker.RestoreId != Guid.Empty && _restore.HasRestore(marker.RestoreId)
                ? null
                : ImportStaged(marker, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The kind of error only: the reason can name a title or a profile, which a log never does.
            _logger.LogError(
                "Restore import failed ({Type}). Your previous Library data was put aside at {PreRestoreCopy}; the Engine started on a fresh Library. {StagedCopy}",
                ex.GetType().Name,
                marker is null ? "(unknown: the restore marker could not be read)" : marker.PreRestoreCopy ?? "(there was none)",
                marker is { FromCloud: true } ? "The staged copy of the backup was removed; open it again from Tuvima Cloud." : "The staged backup was kept.");
            KeepMarkerAsFailed(markerPath);
            if (marker is { FromCloud: true })
            {
                RemoveStagedCopy(marker);
            }

            return PendingRestoreImportOutcome.Failed;
        }

        // The import is committed. A backup opened from Tuvima Cloud also carries the server's key: it is put in place now, and only when this start did the
        // import (an import that committed before an earlier stop must not bring the old key back after it was rotated). A file that merely holds such an
        // entry, without having been opened from Tuvima Cloud here, is never trusted for a key.
        if (result is not null && marker.FromCloud)
        {
            InstallServerKey(marker.StagedArchive);
        }

        // Clearing up is its own step: failing to remove the staged copy does not undo the restore.
        CleanUp(marker, markerPath);
        if (result is null)
        {
            _logger.LogInformation("Restore was already imported before the last stop; nothing was imported again.");
        }
        else
        {
            _logger.LogInformation(
                "Restore imported: {Applied} settings and rows put back, {Waiting} items waiting for their titles, {Dropped} rows left out, {Portable} protected values sealed again.",
                result.AppliedRows,
                result.WaitingRows,
                result.RowsDropped,
                result.PortableValuesRestored);
        }

        return PendingRestoreImportOutcome.Imported;
    }

    private BackupRestoreResult ImportStaged(PendingRestoreImport marker, CancellationToken ct)
    {
        if (!File.Exists(marker.StagedArchive))
        {
            throw new FileNotFoundException("The staged backup file is missing.");
        }

        using var archive = ZipFile.OpenRead(marker.StagedArchive);
        var export = BackupArchiveFormat.ReadBackupFile(archive);
        var createdAt = RestoreArchiveValidator.ReadCreatedAt(archive);
        return _restore.Import(export, marker.BackupFileName, createdAt, _codec, _clock.GetUtcNow(), ct, marker.RestoreId == Guid.Empty ? null : marker.RestoreId);
    }

    /// <summary>
    /// Puts the server key a Tuvima Cloud backup carries (<see cref="TuvimaCloudBackupService.ServerKeyEntryName"/>) in place, which also queues its rotation
    /// (CB-WP4). A key that cannot be kept never undoes the restore: the server then has to be linked again, as after any restore without keys.
    /// </summary>
    private void InstallServerKey(string stagedArchive)
    {
        byte[]? key = null;
        try
        {
            using var archive = ZipFile.OpenRead(stagedArchive);
            var entry = archive.GetEntry(TuvimaCloudBackupService.ServerKeyEntryName);
            if (entry is null)
            {
                return;
            }

            if (entry.Length is 0 or > MaxServerKeyBytes)
            {
                _logger.LogWarning("The restored backup's server key is not a usable size; the server has to be linked again.");
                return;
            }

            key = new byte[(int)entry.Length];
            using (var stream = entry.Open())
            {
                stream.ReadExactly(key);
            }

            _serverKey.InstallRestoredKey(key);
            _logger.LogInformation("The server's Tuvima ID key from the backup was put in place; it is replaced by a new one as soon as Tuvima ID can be asked.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            // The restore stands; only the key is missing. The kind of error only, never anything from the key.
            _logger.LogError("The server's Tuvima ID key from the backup could not be put in place ({Type}); the server has to be linked again.", ex.GetType().Name);
        }
        finally
        {
            if (key is not null)
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    private const int MaxServerKeyBytes = 4096;

    /// <summary>Removes the staged copy of a cloud restore whose import failed: it holds the server's key in plain, and the backup is still in Tuvima Cloud.</summary>
    private void RemoveStagedCopy(PendingRestoreImport marker)
    {
        var stagingDirectory = Path.GetDirectoryName(Path.GetFullPath(marker.StagedArchive));
        try
        {
            RemoveStagingFolder(marker, stagingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                "The staged copy of the cloud backup could not be removed at {StagedPath} ({Type}). It holds the server's key: delete it by hand.",
                stagingDirectory ?? marker.StagedArchive,
                ex.GetType().Name);
        }
    }

    private void RemoveStagingFolder(PendingRestoreImport marker, string? stagingDirectory)
    {
        // Only a staging folder this feature made is removed.
        if (stagingDirectory is not null
            && string.Equals(Path.GetFileName(marker.StagedArchive), RestoreMarkers.StagedArchiveFileName, StringComparison.Ordinal)
            && Path.GetFileName(stagingDirectory).StartsWith("pending-", StringComparison.Ordinal)
            && Directory.Exists(stagingDirectory))
        {
            _removeStagedFolder(stagingDirectory);
        }
    }

    private void CleanUp(PendingRestoreImport marker, string markerPath)
    {
        var stagingDirectory = Path.GetDirectoryName(Path.GetFullPath(marker.StagedArchive));
        try
        {
            File.Delete(markerPath);
            RemoveStagingFolder(marker, stagingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                "Restore finished; couldn't remove the staged copy at {StagedPath} ({Type}). It is safe to delete.",
                stagingDirectory ?? marker.StagedArchive,
                ex.GetType().Name);
        }
    }

    private void KeepMarkerAsFailed(string markerPath)
    {
        if (!File.Exists(markerPath))
        {
            return;
        }

        var failedPath = Path.Combine(_configDirectory, RestoreMarkers.ImportFailedFileName);
        try
        {
            File.Move(markerPath, failedPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Without the rename the import would be tried again on every start; say so, since that is the thing to fix.
            _logger.LogError("The restore marker could not be renamed ({Type}); the import may be tried again at the next start.", ex.GetType().Name);
        }
    }
}
