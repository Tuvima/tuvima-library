using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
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

/// <summary>What the pipeline decides for files from the Import folder and for videos: which library they belong to, where their folder starts, and what happens to an import copy that duplicates a file.</summary>
public sealed class ImportFolderRouting
{
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly IImportFolderService _importFolders;
    private readonly IImportFolderFiler _importFiler;
    private readonly ISourceMutationPolicyGate _sourceMutationPolicyGate;
    private readonly IVaultIngestionHook _vaultHook;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly IngestionOperations _ops;
    private readonly ILogger<IngestionEngine> _logger;

    public ImportFolderRouting(
        ILibraryFolderResolver libraryFolderResolver,
        IImportFolderService importFolders,
        IImportFolderFiler importFiler,
        ISourceMutationPolicyGate sourceMutationPolicyGate,
        IVaultIngestionHook vaultHook,
        IngestionFileMaintenance fileMaintenance,
        IngestionOperations ops,
        ILogger<IngestionEngine> logger)
    {
        _libraryFolderResolver = libraryFolderResolver;
        _importFolders = importFolders;
        _importFiler = importFiler;
        _sourceMutationPolicyGate = sourceMutationPolicyGate;
        _vaultHook = vaultHook;
        _fileMaintenance = fileMaintenance;
        _ops = ops;
        _logger = logger;
    }

    /// <summary>
    /// The folder an audiobook's author and title are read from: the library source it lives in, or for a file in the
    /// Import folder's Audiobooks folder, that folder.
    /// </summary>
    /// <summary>The library folder a Videos file sits in (its series and sections are read from there), or null for any other file.</summary>
    internal string? ResolveVideosRoot(LibraryFolderEntry? library, string path)
    {
        if (library?.MediaTypes.Contains(MediaType.Videos) == true
            && _libraryFolderResolver.ResolveSourcePath(path) is { } source)
        {
            return source;
        }

        return _importFolders.ResolveTypePrior(path) == MediaType.Videos
            ? _importFolders.ResolveTypeFolder(path)
            : null;
    }

    internal string? ResolveAudiobookHintRoot(LibraryFolderEntry? library, string path)
    {
        if (library?.MediaTypes.Contains(MediaType.Audiobooks) == true
            && _libraryFolderResolver.ResolveSourcePath(path) is { } source)
        {
            return source;
        }

        return _importFolders.ResolveTypePrior(path) == MediaType.Audiobooks
            ? _importFolders.ResolveTypeFolder(path)
            : null;
    }

    /// <summary>
    /// Applies the global duplicate rule to an exact copy that arrived in the Import folder. Under Keep one copy the import
    /// copy is removed (the copy already held is never touched). Under Keep both the import copy is filed beside the held
    /// copy with a unique name. Returns <see langword="false"/> when the copy is kept but couldn't be filed yet.
    /// </summary>
    internal async Task<bool> HandleImportDuplicateAsync(
        IngestionCandidate candidate,
        MediaAsset existing,
        string contentHash,
        CancellationToken ct)
    {
        var importFolders = _importFolders;
        if (MediaEngine.Domain.Configuration.LibraryDuplicatePolicies.DeletesIncomingDuplicate(importFolders.ResolveDuplicatePolicy(existing.FilePathRoot)))
        {
            var policy = importFolders.CreateImportPolicy(allowDelete: true);
            var deleteAllowed = policy is not null
                && _sourceMutationPolicyGate.Evaluate(new SourceMutationRequest
                {
                    Source = policy,
                    Mutation = SourceMutationKind.Delete,
                    Path = candidate.Path,
                }).Allowed;

            // The copy already held must still be there and still match, read fresh, before the import copy is removed.
            if (deleteAllowed
                && !await _fileMaintenance.KeptCopyStillMatchesAsync(candidate.Path, existing.FilePathRoot, contentHash, ct).ConfigureAwait(false))
            {
                deleteAllowed = false;
                _logger.LogWarning(
                    "Exact duplicate {Path} was kept: the copy at {Kept} could not be confirmed as identical",
                    candidate.Path, existing.FilePathRoot);
            }

            if (deleteAllowed)
            {
                // A locked file is retried, and if it still can't be removed the operation stays open so the next pass tries again.
                if (!await TryDeleteImportCopyAsync(candidate.Path, ct).ConfigureAwait(false))
                {
                    return false;
                }

                importFolders.RemoveEmptyFolders(Path.GetDirectoryName(candidate.Path) ?? string.Empty);
            }
            else
            {
                _logger.LogInformation(
                    "Exact duplicate was indexed without deleting {Path}; the import folder's policy or the copy already held does not authorize deletion",
                    candidate.Path);
            }

            await _fileMaintenance.DeleteHashCacheEntryAsync(candidate.Path, ct).ConfigureAwait(false);
            return true;
        }

        var filedTo = await _importFiler.FileDuplicateCopyAsync(candidate.Path, existing.Id, contentHash, ct).ConfigureAwait(false);
        if (filedTo is null)
        {
            return false;
        }

        // A file is indexed once, so the kept copy is not a second library item; the history says where it went.
        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.DuplicateSkipped,
            EntityId = existing.Id,
            EntityType = "MediaAsset",
            Detail = $"Duplicate kept under Keep both: {Path.GetFileName(candidate.Path)} filed as {Path.GetFileName(filedTo)}",
        }, ct).ConfigureAwait(false);
        return true;
    }

    internal async Task<bool> TryDeleteImportCopyAsync(string path, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Could not remove the import copy {Path} on attempt {Attempt}", path, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), ct).ConfigureAwait(false);
            }
        }

        _logger.LogWarning("The import copy {Path} is locked; it will be removed on a later pass", path);
        return false;
    }

    /// <summary>
    /// The library a file dropped in the Import folder belongs to by its type. A Vault library is also a Videos library, but a file that
    /// was not placed in its folder is never attributed to it: the first library of the type that is not a Vault library is used.
    /// </summary>
    internal async Task<LibraryFolderEntry?> ResolveImportLibraryAsync(MediaType mediaType, CancellationToken ct)
    {
        foreach (var library in _importFolders.ResolveLibrariesForType(mediaType))
        {
            if (_vaultHook is null || !await _vaultHook.IsVaultLibraryAsync(library.Id, ct).ConfigureAwait(false))
            {
                return library;
            }
        }

        return null;
    }
}
