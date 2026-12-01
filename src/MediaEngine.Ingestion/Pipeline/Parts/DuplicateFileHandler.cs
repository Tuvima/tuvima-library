using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Decides what happens to a file whose content is already in the library: a copy elsewhere, a file that moved, or one whose original is gone.</summary>
public sealed class DuplicateFileHandler
{
    private readonly IDuplicateResolver _duplicateResolver;
    private readonly IMediaAssetRepository _assetRepo;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IngestionOptions _options;
    private readonly ISourceMutationPolicyGate _sourceMutationPolicyGate;
    private readonly IIngestionLogRepository _ingestionLog;
    private readonly IImportFolderService _importFolders;
    private readonly ImportFolderRouting _importRouting;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly IngestionOperations _ops;
    private readonly IngestionIntakeState _state;

    public DuplicateFileHandler(
        IDuplicateResolver duplicateResolver,
        IMediaAssetRepository assetRepo,
        ILibraryFolderResolver libraryFolderResolver,
        ILogger<IngestionEngine> logger,
        IOptions<IngestionOptions> options,
        ISourceMutationPolicyGate sourceMutationPolicyGate,
        IIngestionLogRepository ingestionLog,
        IImportFolderService importFolders,
        ImportFolderRouting importRouting,
        IngestionFileMaintenance fileMaintenance,
        IngestionOperations ops,
        IngestionIntakeState state)
    {
        _duplicateResolver = duplicateResolver;
        _assetRepo = assetRepo;
        _libraryFolderResolver = libraryFolderResolver;
        _logger = logger;
        _options = options.Value;
        _sourceMutationPolicyGate = sourceMutationPolicyGate;
        _ingestionLog = ingestionLog;
        _importFolders = importFolders;
        _importRouting = importRouting;
        _fileMaintenance = fileMaintenance;
        _ops = ops;
        _state = state;
    }

    /// <summary>
    /// Asks the duplicate rule about a hashed file. When the record it matches lost its file from a reachable place, the record
    /// follows the file to its new place first (spec D3) and the file is then treated as the Library's own file seen again.
    /// </summary>
    internal async Task<DuplicateResolution> ResolveDuplicateAsync(IngestionCandidate candidate, string hash, CancellationToken ct)
    {
        var duplicate = await _duplicateResolver.ResolveAsync(candidate, hash, ct).ConfigureAwait(false);
        if (duplicate is { Kind: DuplicateResolutionKind.MovedExisting, ExistingAsset: { } moved })
        {
            await FollowMovedFileAsync(moved, candidate, ct).ConfigureAwait(false);
        }

        return duplicate;
    }

    /// <summary>
    /// The record's file is not where it was and its drive or folder cannot be reached (or a move is under way), so nothing is
    /// known: the record stays exactly as it is and this arrival waits to be looked at again (spec D4). True when it waits.
    /// </summary>
    internal async Task<bool> WaitForUnreachableOriginalAsync(
        DuplicateResolution duplicate, IngestionCandidate candidate, MediaOperation? operation, CancellationToken ct)
    {
        if (duplicate.Kind != DuplicateResolutionKind.ExistingUnreachable || duplicate.ExistingAsset is not { } existing)
        {
            return false;
        }

        _logger.LogWarning(
            "Intake of {Path} is waiting: it looks like {ExistingPath}, which cannot be checked right now ({Reason})",
            candidate.Path, existing.FilePathRoot, duplicate.Reason);
        await _ops.MarkInterruptedOperationAsync(operation, "Waiting for the drive that holds the original to come back.", ct).ConfigureAwait(false);
        _state.SetAsidePath(candidate.Path);
        return true;
    }

    /// <summary>
    /// The file a record points at was found in another place: the record is pointed at it, and at the library that place
    /// belongs to. Its match, edits, locks, artwork and history stay as they are (spec D3).
    /// </summary>
    internal async Task FollowMovedFileAsync(MediaAsset existing, IngestionCandidate candidate, CancellationToken ct)
    {
        var previous = existing.FilePathRoot;
        await _assetRepo.UpdateFilePathAsync(existing.Id, candidate.Path, ct).ConfigureAwait(false);
        existing.FilePathRoot = candidate.Path;
        if (_libraryFolderResolver.ResolveSourceForPath(candidate.Path) is { } resolved
            && !string.Equals(existing.LibraryId, resolved.Library.Id, StringComparison.OrdinalIgnoreCase))
        {
            await _assetRepo.SetLibraryIdAsync(existing.Id, resolved.Library.Id, ct).ConfigureAwait(false);
        }

        _logger.LogInformation(
            "Asset {Id} follows its file to {NewPath} (it was at {OldPath}); its match and edits are kept",
            existing.Id, candidate.Path, previous);
        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.PathUpdated,
            EntityId = existing.Id,
            EntityType = "MediaAsset",
            Detail = $"File moved: {Path.GetFileName(previous)} is now at {candidate.Path}",
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A different source file with the same content as one already in the library: it is logged, and (when the source and duplicate
    /// rules allow it) the duplicate is removed. It is never moved into the library.
    /// </summary>
    internal async Task HandleTrueDuplicateAsync(
        IngestionCandidate candidate,
        MediaAsset existing,
        HashResult hash,
        Guid logEntryId,
        MediaOperation? durableOperation,
        CancellationToken ct)
    {
        // True duplicate: a different source file has the same content hash
        // and the original is still on disk. Log it, delete the duplicate
        // from the watch folder, and return — do NOT move it into the library.
        _logger.LogInformation(
            "True duplicate detected: {CandidatePath} has same hash as existing {ExistingPath} — deleting duplicate from watch folder",
            candidate.Path, existing.FilePathRoot);

        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.DuplicateSkipped,
            EntityId = existing.Id,
            EntityType = "MediaAsset",
            Detail = $"Duplicate skipped: {Path.GetFileName(candidate.Path)} (identical to {Path.GetFileName(existing.FilePathRoot)})",
        }, ct).ConfigureAwait(false);

        try
        {
            await _ingestionLog.UpdateStatusAsync(
                logEntryId,
                "duplicate",
                contentHash: hash.Hex,
                mediaAssetId: existing.Id,
                errorDetail: $"Duplicate of existing file: {existing.FilePathRoot}",
                ct: ct).ConfigureAwait(false);
            await _ops.PublishItemProgressAsync(
                candidate,
                logEntryId,
                "duplicate",
                100,
                true,
                ct,
                existing.Id).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ingestion duplicate log update failed - continuing");
        }

        var retryImportCopyLater = false;
        try
        {
            if (_importFolders.IsInImportFolder(candidate.Path))
            {
                // The Import folder follows the same global duplicate rule, and only its own copy is ever removed.
                retryImportCopyLater = !await _importRouting.HandleImportDuplicateAsync(candidate, existing, hash.Hex, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                var resolvedSource = _libraryFolderResolver.ResolveSourceForPath(candidate.Path);
                // Never remove a duplicate unless the copy that stays is really there, and never from a folder that is
                // being merged into another one (its originals are the merge's to keep or remove, not this rule's).
                var deleteAllowed = resolvedSource is not null
                    && resolvedSource.Source.MergeState == MediaEngine.Domain.Configuration.LibrarySourceMergeStates.None
                    && File.Exists(existing.FilePathRoot)
                    && !string.Equals(Path.GetFullPath(candidate.Path), Path.GetFullPath(existing.FilePathRoot), StringComparison.OrdinalIgnoreCase)
                    && !MediaEngine.Ingestion.Organise.FileIdentity.AreSameFile(candidate.Path, existing.FilePathRoot)
                    && MediaEngine.Domain.Configuration.LibraryDuplicatePolicies.DeletesIncomingDuplicate(resolvedSource.Library.ResolveDuplicatePolicy(resolvedSource.Source, _options.DuplicatePolicy))
                    && _sourceMutationPolicyGate.Evaluate(new SourceMutationRequest
                    {
                        Source = FileSourceMutationPolicyFactory.Create(
                            resolvedSource.Library,
                            resolvedSource.Source,
                            allowDelete: true),
                        Mutation = SourceMutationKind.Delete,
                        Path = candidate.Path,
                    }).Allowed;

                // The copy that stays is read again right now; the stored fingerprint alone never authorizes a delete.
                if (deleteAllowed
                    && !await _fileMaintenance.KeptCopyStillMatchesAsync(candidate.Path, existing.FilePathRoot, hash.Hex, ct).ConfigureAwait(false))
                {
                    deleteAllowed = false;
                    _logger.LogWarning(
                        "Exact duplicate {Path} was kept: the copy at {Kept} could not be confirmed as identical",
                        candidate.Path, existing.FilePathRoot);
                }

                if (deleteAllowed && File.Exists(candidate.Path))
                {
                    File.Delete(candidate.Path);
                }

                if (!deleteAllowed)
                {
                    _logger.LogInformation(
                        "Exact duplicate was indexed without deleting {Path}; its source policy or the copy that stays does not authorize deletion",
                        candidate.Path);
                }

                await _fileMaintenance.DeleteHashCacheEntryAsync(candidate.Path, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Could not delete duplicate file {Path}", candidate.Path);
        }

        await _ops.AttachOperationAssetAsync(durableOperation, existing.Id, ct).ConfigureAwait(false);
        if (retryImportCopyLater)
        {
            // Kept under Keep both but not filed yet (its destination isn't ready): the next pass tries again.
            await _ops.MarkInterruptedOperationAsync(
                durableOperation,
                "Waiting for the destination folder before filing this copy.",
                ct).ConfigureAwait(false);
        }
        else
        {
            await _ops.CompleteOperationAsync(durableOperation, "duplicate", ct).ConfigureAwait(false);
        }
    }
}
