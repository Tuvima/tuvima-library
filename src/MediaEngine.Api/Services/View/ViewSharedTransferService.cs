using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Api.Services.LocalAssets.Intake;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.View;

namespace MediaEngine.Api.Services.View;

/// <summary>An exact copy of the photo is already in the Shared Library, so it is not added a second time (Photo and video filing spec D5).</summary>
public sealed class SharedAlreadyPresentException() : InvalidOperationException(ViewSharedTransferService.AlreadyInSharedMessage);

public sealed class ViewSharedTransferService(
    IDatabaseConnection database,
    ILocalAssetRepository assets,
    ViewStorageService storage,
    IViewPersonalSpaceRepository spaces,
    ISourceMutationPolicyGate gate,
    IFileWriteQueue? fileWrites = null,
    ILogger<ViewSharedTransferService>? logger = null,
    IConfigurationLoader? configuration = null)
{
    /// <summary>What a person is told when the Shared Library already holds an exact copy.</summary>
    public const string AlreadyInSharedMessage = "Already in the Shared Library.";

    /// <summary>What a person is told when the safety gate keeps a personal original in place after its Shared copy was made.</summary>
    public const string OriginalNotRemovedMessage = "The original couldn't be removed: ";

    private static readonly SemaphoreSlim TransferGate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// True when the Shared Library of this person's household already holds a file with exactly these contents and it is not in Trash.
    /// A household with no Shared Library yet holds nothing.
    /// </summary>
    public bool IsInSharedLibrary(Guid profileId, string contentHash, CancellationToken ct = default) =>
        FindInSharedLibrary(profileId, contentHash, ct) is { InTrash: false };

    /// <summary>The Shared Library item of this person's household with exactly these contents, or null.</summary>
    public LocalAssetPresence? FindInSharedLibrary(Guid profileId, string contentHash, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(contentHash))
        {
            return null;
        }

        using var connection = database.CreateConnection();
        var libraryId = ViewSharedTransferStoreRepository.QuerySharedLibraryOfProfile(connection, profileId, ct);
        return libraryId is { } shared ? assets.FindPrimaryContent("shared", shared, null, contentHash, ct) : null;
    }

    /// <param name="copyOnly">
    /// True when the person sending the item is not its owner (a household member sharing someone else's photo):
    /// the owner's original always stays in their own space, so the Shared Library gets a copy, never a move.
    /// </param>
    public ViewSharedTransferPreviewDto Preview(Guid itemId, string destinationKind, string? folderName,
        CancellationToken ct = default, bool copyOnly = false)
    {
        var item = assets.Find(itemId, ct) ?? throw new KeyNotFoundException("The View item was not found.");
        var files = GetFiles(itemId, ct);
        if (files.Count == 0)
        {
            throw new InvalidOperationException("The item has no available original files.");
        }

        var kind = NormalizeDestinationKind(destinationKind);
        if (kind == "folder")
        {
            _ = SanitizeFolderName(folderName);
        }

        var move = !copyOnly && files.All(file => string.Equals(file.StorageMode, "managed", StringComparison.Ordinal));
        using var connection = database.CreateConnection();
        var promoted = ViewSharedTransferStoreRepository.IsInSharedAssets(connection, itemId, ct);
        return new ViewSharedTransferPreviewDto(itemId, move ? "move" : "copy", files.Count,
            files.Sum(file => file.ByteSize), DestinationRoot(item, kind, folderName, ct), kind, move, promoted);
    }

    public async Task<ViewSharedTransferResultDto> ExecuteAsync(Guid itemId, Guid actorProfileId,
        string destinationKind, string? folderName, Guid? contributionItemId = null,
        CancellationToken ct = default, bool copyOnly = false, bool skipDuplicateCheck = false)
    {
        await TransferGate.WaitAsync(ct);
        try
        {
            var existing = GetExistingTransfer(itemId, ct);
            if (existing?.State == "completed" && IsSharedLibraryAsset(itemId, ct))
            {
                return ToResult(itemId, existing);
            }

            // An exact copy already in the Shared Library is refused before anything is copied (the household can see the Shared
            // Library, so saying so reveals nothing private). A transfer that already started is finished, never refused.
            if (!skipDuplicateCheck && existing is null && !IsSharedLibraryAsset(itemId, ct))
            {
                var candidate = assets.Find(itemId, ct);
                var candidateFiles = GetFiles(itemId, ct);
                var primary = candidateFiles.FirstOrDefault(file => string.Equals(file.Role, "primary", StringComparison.OrdinalIgnoreCase))
                    ?? candidateFiles.FirstOrDefault();
                if (candidate is not null && primary is not null
                    && IsInSharedLibrary(candidate.OwnerProfileId ?? actorProfileId, primary.ContentHash, ct))
                {
                    throw new SharedAlreadyPresentException();
                }
            }

            var preview = Preview(itemId, destinationKind, folderName, ct, copyOnly);

            var item = assets.Find(itemId, ct)!;
            var files = GetFiles(itemId, ct);
            var timelineRoot = Path.Combine(SharedRootFor(item.OwnerProfileId, ct), "Timeline");
            if (preview.AlreadyShared && existing?.State == "cleanup_pending")
            {
                return await FinishCleanupAsync(item, existing, ct);
            }

            var transferId = existing?.Id ?? Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var planned = ReuseOrPlanDestinations(existing, files, item, preview, transferId);
            var sourceManifest = JsonSerializer.Serialize(files.Select(file => new SourceManifestFile(
                file.FileId, file.FilePath, file.ContentHash, file.ByteSize, file.Role)), JsonOptions);
            var destinationManifest = SerializeDestinations(planned);
            await WriteAsync((connection, transaction) => ViewSharedTransferStoreRepository.UpsertPlannedTransfer(
                connection, transaction, transferId, itemId, contributionItemId, preview.Operation, sourceManifest,
                destinationManifest, now), ct);

            Guid? sharedItemToWrite = null;
            try
            {
                await SetStateAsync(itemId, "transferring", null, ct);
                foreach (var file in planned)
                {
                    await EnsureVerifiedDestinationAsync(file, transferId, ct);
                }

                // Publish Shared Library ownership only after every group member is verified at its final path.
                await WriteAsync((connection, transaction) =>
                {
                    // A contribution lands in its submitter's household library, created the first time it is needed.
                    var householdId = (item.OwnerProfileId is { } ownerId
                            ? ViewSharedTransferStoreRepository.QueryHouseholdOfProfile(connection, transaction, ownerId)
                            : null)
                        ?? ViewSharedTransferStoreRepository.QueryHouseholdOfProfile(connection, transaction, actorProfileId)
                        // A person with no household (only possible before any account exists) shares into the server's own.
                        ?? ViewSharedLibraryRepository.EnsureServerHousehold(connection, transaction);
                    var sharedLibraryId = ViewSharedLibraryRepository.EnsureLibraryId(connection, transaction, householdId);
                    var sourceKey = preview.DestinationKind == "timeline"
                        ? "shared:timeline"
                        : "shared:folder:" + SanitizeFolderName(folderName).ToLowerInvariant();
                    var sourceId = ViewSharedTransferStoreRepository.QuerySharedSourceId(
                        connection, transaction, sharedLibraryId, sourceKey);
                    if (sourceId is null)
                    {
                        sourceId = Guid.NewGuid();
                        ViewSharedTransferStoreRepository.InsertSharedSource(
                            connection, transaction, sourceId.Value, sharedLibraryId, sourceKey,
                            preview.DestinationKind == "timeline" ? "Timeline" : SanitizeFolderName(folderName),
                            Path.GetRelativePath(storage.GetRootPath(),
                                    preview.DestinationKind == "timeline"
                                        ? timelineRoot
                                        : preview.DestinationRoot)
                                .Replace(Path.DirectorySeparatorChar, '/'),
                            now);
                    }

                    var sharedItemId = ViewSharedTransferStoreRepository.QuerySharedItemOfOrigin(connection, transaction, itemId)
                        ?? Guid.NewGuid();
                    // Who the copy is recorded as added by: whoever contributed the item (the contribution item's original
                    // profile, else the contribution's submitter), never the administrator who accepted it. Without a
                    // contribution it is the owner of the item, else the person who moved it in.
                    sharedItemToWrite = sharedItemId;
                    var addedBy = (contributionItemId is { } contributionItem
                            ? ViewSharedTransferStoreRepository.QueryContributor(connection, transaction, contributionItem)
                            : null)
                        ?? item.OwnerProfileId
                        ?? actorProfileId;
                    ViewSharedTransferStoreRepository.CopyItemToShared(
                        connection, transaction, sharedItemId, sharedLibraryId, itemId, addedBy, now);
                    // The copy is found by its words, tags, correspondent, type and notes from the moment it exists.
                    LocalAssetRepository.RebuildSearchDocument(connection, transaction, sharedItemId);
                    foreach (var file in planned)
                    {
                        ViewSharedTransferStoreRepository.InsertSharedFileSource(
                            connection, transaction, file.FileId, sharedLibraryId, sourceId, file.Destination,
                            file.ModifiedAt, now);
                    }
                    ViewSharedTransferStoreRepository.InsertSharedAsset(
                        connection, transaction, itemId, sharedItemId, item.OwnerProfileId, preview.DestinationKind,
                        preview.DestinationKind == "folder" ? SanitizeFolderName(folderName) : null, actorProfileId, now);
                    ViewSharedTransferStoreRepository.UpdatePublishedTransfer(
                        connection, transaction, itemId, preview.Operation == "move" ? "cleanup_pending" : "completed",
                        destinationManifest, now, preview.Operation == "move" ? (DateTimeOffset?)null : now);
                }, ct);

                if (preview.Operation == "copy")
                {
                    await QueueProfileNameWriteAsync(sharedItemToWrite, ct);
                    return new ViewSharedTransferResultDto(itemId, "completed", "copy", planned.Count,
                        planned.Select(file => file.Destination).ToList(), false);
                }

                var finished = await FinishCleanupAsync(item, GetExistingTransfer(itemId, ct)!, ct);
                await QueueProfileNameWriteAsync(sharedItemToWrite, ct);
                return finished;
            }
            catch (Exception exception)
            {
                // Once Shared Library ownership is published, retain cleanup_pending so retry only removes
                // known source occurrences after re-verifying their Shared copies.
                var state = IsSharedLibraryAsset(itemId, CancellationToken.None) ? "cleanup_pending" : "failed";
                await SetStateAsync(itemId, state, exception.Message, CancellationToken.None);
                throw;
            }
        }
        finally { TransferGate.Release(); }
    }

    /// <summary>
    /// The new Shared row goes on the write list once the transfer has finished, so the adder's name is put into the Shared file on the
    /// next scheduled run (batched write-back D7). The Shared copy is always in a Managed folder. The transfer is already saved; a
    /// failure to queue never fails it.
    /// </summary>
    private async Task QueueProfileNameWriteAsync(Guid? sharedItemId, CancellationToken ct)
    {
        if (fileWrites is null || sharedItemId is not { } id)
        {
            return;
        }

        try
        {
            await fileWrites.EnqueueViewItemAsync(id, MediaFileWriteTriggers.ViewAddedBy, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "The profile name of Shared item {ItemId} could not be put on the file write list.", id);
        }
    }

    private async Task<ViewSharedTransferResultDto> FinishCleanupAsync(
        LocalAssetDto item, ViewExistingTransferRow existing, CancellationToken ct)
    {
        var destinations = ParseDestinations(existing.Manifest);
        if (destinations.Count == 0)
        {
            throw new InvalidOperationException("The Shared transfer has no recovery manifest.");
        }

        var updated = new List<DestinationManifestFile>(destinations.Count);
        string? refusal = null;
        foreach (var file in destinations)
        {
            ct.ThrowIfCancellationRequested();
            if (!await IsVerifiedAsync(file.Destination, file.ContentHash, file.ByteSize, ct))
            {
                throw new InvalidDataException("A Shared destination no longer matches its verified transfer record.");
            }

            var removed = file.SourceRemoved || !File.Exists(file.Source);
            if (!removed)
            {
                try
                {
                    // Revalidate immediately before deletion. Recovery never deletes a changed original.
                    if (!await IsVerifiedAsync(file.Source, file.ContentHash, file.ByteSize, ct))
                    {
                        throw new InvalidDataException("A personal original changed while Shared cleanup was pending.");
                    }

                    // The shared safety gate decides on top of the content check: it can only make this stricter.
                    var verdict = await EvaluateOriginalDeleteAsync(item, file.Source, ct);
                    if (verdict.Refusal is { } reason)
                    {
                        refusal ??= reason;
                    }
                    else
                    {
                        File.Delete(verdict.ResolvedPath!);
                        removed = !File.Exists(file.Source);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    removed = false;
                }
            }
            updated.Add(file with { SourceRemoved = removed });
        }

        var cleanupPending = updated.Any(file => !file.SourceRemoved);
        var manifest = SerializeDestinations(updated);
        var now = DateTimeOffset.UtcNow;
        await WriteAsync((connection, transaction) =>
        {
            foreach (var file in updated.Where(value => value.SourceRemoved))
            {
                ViewSharedTransferStoreRepository.DeleteFileSource(connection, transaction, file.FileId, item.LibraryId, file.Source);
            }
            ViewSharedTransferStoreRepository.UpdateCleanupTransfer(
                connection, transaction, item.Id, cleanupPending ? "cleanup_pending" : "completed", manifest,
                cleanupPending
                    ? refusal is null
                        ? "The Shared copy is safe, but one or more personal originals still need cleanup."
                        : OriginalNotRemovedMessage + refusal
                    : null,
                now, cleanupPending);
        }, ct);

        return new ViewSharedTransferResultDto(item.Id,
            cleanupPending ? "cleanup_pending" : "completed", existing.Operation,
            updated.Count, updated.Select(file => file.Destination).ToList(), cleanupPending);
    }

    /// <summary>
    /// Asks the shared source-file safety gate whether this personal original may be deleted, after its path has been followed through
    /// every link and shown to lie inside the owner's own profile folder (the same route Empty Trash takes). Returns the real path to
    /// delete, or the plain-English reason it must stay. The gate's own wording can carry technical detail, so it is only logged.
    /// </summary>
    private async Task<(string? ResolvedPath, string? Refusal)> EvaluateOriginalDeleteAsync(
        LocalAssetDto item, string path, CancellationToken ct)
    {
        var space = await spaces.GetByLibraryAsync(item.LibraryId, ct);
        if (space is null)
        {
            return (null, ViewTrashDeletionPlanner.SourceMissingReason);
        }

        Guid? sourceId;
        using (var connection = database.CreateConnection())
        {
            sourceId = ViewSharedTransferStoreRepository.QuerySourceOfFilePath(connection, item.LibraryId, path, ct);
        }

        var source = sourceId is { } id
            ? (await spaces.GetSourcesAsync(space.Id, ct)).FirstOrDefault(candidate => candidate.Id == id)
            : null;
        if (source is null)
        {
            return (null, ViewTrashDeletionPlanner.SourceMissingReason);
        }

        if (source.StorageMode == ViewSourceStorageMode.Linked)
        {
            return (null, ViewTrashDeletionPlanner.ReadOnlyReason);
        }

        string profileRoot;
        bool writable;
        try
        {
            profileRoot = storage.GetProfileRoot(space, requireWrite: false);
            writable = storage.IsStorageWritable();
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException
            or MediaEngine.Storage.Configuration.ConfigValidationException or ArgumentException)
        {
            logger?.LogWarning(exception, "View storage could not be resolved while cleaning up a Shared transfer original.");
            return (null, ViewTrashDeletionPlanner.StorageUnavailableReason);
        }

        if (!ViewStorageService.TryResolveContainedPath(profileRoot, path, out var resolved, out var containment))
        {
            return (null, containment);
        }

        var policy = ViewSourceMutationPolicyFactory.Create(space, source, resolved.Root, writable);
        var verdict = gate.Evaluate(new SourceMutationRequest
        {
            Source = policy,
            Mutation = SourceMutationKind.Delete,
            Path = resolved.Path,
        });
        if (!verdict.Allowed)
        {
            logger?.LogInformation("The source-file safety gate refused to let Shared cleanup delete a personal original: {Reason}", verdict.Reason);
            return (null, writable ? ViewTrashDeletionPlanner.NotAllowedReason : ViewTrashDeletionPlanner.StorageReadOnlyReason);
        }

        return (resolved.Path, null);
    }

    private IReadOnlyList<ViewTransferFileRow> GetFiles(Guid itemId, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return ViewSharedTransferStoreRepository.QueryTransferFiles(connection, itemId, ct).GroupBy(row => row.FileId)
            .Select(group => group.First()).ToList();
    }

    private ViewExistingTransferRow? GetExistingTransfer(Guid itemId, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return ViewSharedTransferStoreRepository.QueryExistingTransfer(connection, itemId, ct);
    }

    private bool IsSharedLibraryAsset(Guid itemId, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return ViewSharedTransferStoreRepository.IsInSharedAssets(connection, itemId, ct);
    }

    private static ViewSharedTransferResultDto ToResult(Guid itemId, ViewExistingTransferRow row)
    {
        var paths = ParseDestinations(row.Manifest).Select(value => value.Destination).ToList();
        return new ViewSharedTransferResultDto(itemId, row.State, row.Operation, paths.Count, paths,
            row.State == "cleanup_pending");
    }

    private IReadOnlyList<DestinationManifestFile> ReuseOrPlanDestinations(
        ViewExistingTransferRow? existing,
        IReadOnlyList<ViewTransferFileRow> files,
        LocalAssetDto item,
        ViewSharedTransferPreviewDto preview,
        Guid transferId)
    {
        var recovered = ParseDestinations(existing?.Manifest);
        if (recovered.Count == files.Count
            && recovered.All(value => files.Any(file => file.FileId == value.FileId))
            && recovered.All(value => ViewStorageService.Contains(storage.GetSharedRoot(), value.Destination)))
        {
            return recovered;
        }

        Directory.CreateDirectory(preview.DestinationRoot);
        var reserved = new HashSet<string>(PathComparer);
        var result = new List<DestinationManifestFile>(files.Count);
        foreach (var file in files)
        {
            // Files keep their own names in the Shared Library; a clash gets a short number.
            var name = Path.GetFileName(file.FilePath);
            var destination = UniqueDestination(preview.DestinationRoot, name, reserved);
            reserved.Add(destination);
            result.Add(new DestinationManifestFile(file.FileId, file.FilePath, destination,
                file.ContentHash, file.ByteSize, file.Role, file.ModifiedAt, false, transferId));
        }
        return result;
    }

    private async Task EnsureVerifiedDestinationAsync(
        DestinationManifestFile planned, Guid transferId, CancellationToken ct)
    {
        if (await IsVerifiedAsync(planned.Destination, planned.ContentHash, planned.ByteSize, ct))
        {
            return;
        }

        if (File.Exists(planned.Destination))
        {
            throw new IOException("A different file now occupies the reserved Shared destination.");
        }

        if (!await IsVerifiedAsync(planned.Source, planned.ContentHash, planned.ByteSize, ct))
        {
            throw new InvalidDataException("A source file changed after it was indexed. Reconcile before trying again.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(planned.Destination)!);
        var staging = planned.Destination + $".{transferId:N}.transferring";
        if (File.Exists(staging))
        {
            File.Delete(staging);
        }

        await CopyVerifiedAsync(planned, staging, ct);
        File.Move(staging, planned.Destination);
    }

    /// <summary>
    /// Where a household's shared files live on disk. The server's own household keeps the original Shared folder; every
    /// other household gets its own folder inside it, so one household's files are never indexed into another's library.
    /// </summary>
    private string SharedRootFor(Guid? ownerProfileId, CancellationToken ct)
    {
        if (ownerProfileId is not { } owner)
        {
            return storage.GetSharedRoot();
        }

        using var connection = database.CreateConnection();
        var household = ViewSharedTransferStoreRepository.QueryHouseholdOfProfile(connection, owner, ct);
        var server = ViewSharedTransferStoreRepository.QueryServerHousehold(connection, ct);
        return household is not { } householdId || householdId == server
            ? storage.GetSharedRoot()
            : Path.Combine(storage.GetSharedRoot(), "Households", householdId.ToString("N", CultureInfo.InvariantCulture));
    }

    private string DestinationRoot(LocalAssetDto item, string kind, string? folderName, CancellationToken ct)
    {
        var sharedRoot = SharedRootFor(item.OwnerProfileId, ct);
        if (kind == "folder")
        {
            return Path.Combine(sharedRoot, "Folders", SanitizeFolderName(folderName));
        }

        // The Shared timeline is laid out like a person's own library: by the day it was taken (Photo and video filing spec D2).
        var date = item.CapturedAt ?? item.CreatedAt;
        return Path.Combine(sharedRoot, "Timeline",
            ViewFilingLayout.FolderFor(configuration?.LoadPhotoFiling().LayoutPattern, date));
    }

    private static string NormalizeDestinationKind(string value) => value.Trim().ToLowerInvariant() switch
    {
        "timeline" => "timeline",
        "folder" => "folder",
        _ => throw new ArgumentException("Choose Timeline or a named Shared folder.", nameof(value)),
    };

    private static string SanitizeFolderName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A Shared folder name is required.", nameof(value));
        }

        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException("The Shared folder name is invalid.", nameof(value));
        }

        return name;
    }

    private static string UniqueDestination(string directory, string fileName, IReadOnlySet<string> reserved)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path) && !reserved.Contains(path))
        {
            return path;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var suffix = 2; ; suffix++)
        {
            path = Path.Combine(directory, $"{stem} ({suffix}){extension}");
            if (!File.Exists(path) && !reserved.Contains(path))
            {
                return path;
            }
        }
    }

    private static async Task CopyVerifiedAsync(DestinationManifestFile file, string staging, CancellationToken ct)
    {
        await using (var input = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await input.CopyToAsync(output, ct);
            }
        }

        if (!await IsVerifiedAsync(staging, file.ContentHash, file.ByteSize, ct))
        {
            File.Delete(staging);
            throw new InvalidDataException("The copied file did not pass content verification.");
        }
        File.SetLastWriteTimeUtc(staging, File.GetLastWriteTimeUtc(file.Source));
    }

    private static async Task<bool> IsVerifiedAsync(string path, string hash, long bytes, CancellationToken ct) =>
        File.Exists(path)
        && new FileInfo(path).Length == bytes
        && string.Equals(await HashAsync(path, ct), hash, StringComparison.OrdinalIgnoreCase);

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
    }

    private static IReadOnlyList<DestinationManifestFile> ParseDestinations(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try { return JsonSerializer.Deserialize<List<DestinationManifestFile>>(json, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string SerializeDestinations(IEnumerable<DestinationManifestFile> values) =>
        JsonSerializer.Serialize(values, JsonOptions);

    private Task SetStateAsync(Guid itemId, string state, string? error, CancellationToken ct) =>
        WriteAsync((connection, transaction) => ViewSharedTransferStoreRepository.UpdateTransferState(
            connection, transaction, itemId, state, error, DateTimeOffset.UtcNow), ct);

    private Task WriteAsync(Action<System.Data.IDbConnection, System.Data.IDbTransaction> action, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            action(connection, transaction);
            return true;
        }, ct);

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed record SourceManifestFile(
        Guid FileId, string FilePath, string ContentHash, long ByteSize, string Role);

    private sealed record DestinationManifestFile(
        Guid FileId,
        string Source,
        string Destination,
        string ContentHash,
        long ByteSize,
        string Role,
        DateTimeOffset ModifiedAt,
        bool SourceRemoved,
        Guid TransferId);
}
