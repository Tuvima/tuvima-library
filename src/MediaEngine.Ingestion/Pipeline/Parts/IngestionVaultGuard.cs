using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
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
using Microsoft.Extensions.Options;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Knows which files belong to a Vault library, so nothing about them is announced or logged.</summary>
public sealed class IngestionVaultGuard
{
    // Paths of files being processed from a Vault library right now; their ingestion events are never published.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _vaultCandidatePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly IVaultIngestionHook _vaultHook;

    public IngestionVaultGuard(
        ILibraryFolderResolver libraryFolderResolver,
        IVaultIngestionHook vaultHook)
    {
        _libraryFolderResolver = libraryFolderResolver;
        _vaultHook = vaultHook;
    }

    /// <summary>True when the entity is a file in a Vault library. Such a file never gets a review item (Videos spec D32).</summary>
    internal async Task<bool> IsVaultEntityAsync(Guid entityId, CancellationToken ct) =>
        _vaultHook is not null && await _vaultHook.IsVaultAssetAsync(entityId, ct).ConfigureAwait(false);

    /// <summary>True when the file belongs to a Vault library: while it is processed, and also when a failure is recorded after processing ended.</summary>
    internal async Task<bool> IsVaultPathAsync(IngestionCandidate candidate, CancellationToken ct)
    {
        if (_vaultHook is null)
        {
            return false;
        }

        if (_vaultCandidatePaths.ContainsKey(candidate.Path))
        {
            return true;
        }

        var library = candidate.Intake?.HasDestinationHint == true
            ? _libraryFolderResolver.ResolveById(candidate.Intake.DestinationLibraryId!)
            : _libraryFolderResolver.ResolveForPath(candidate.Path);
        return await _vaultHook.IsVaultLibraryAsync(library?.Id, ct).ConfigureAwait(false);
    }

    /// <summary>True when a file path (found by the folder watcher, before any intake exists for it) sits in a Vault library's folders.</summary>
    internal async Task<bool> IsVaultFilePathAsync(string path, CancellationToken ct)
    {
        if (_vaultHook is null)
        {
            return false;
        }

        if (_vaultCandidatePaths.ContainsKey(path))
        {
            return true;
        }

        return await _vaultHook.IsVaultLibraryAsync(_libraryFolderResolver.ResolveForPath(path)?.Id, ct).ConfigureAwait(false);
    }

    /// <summary>True for an ingestion event that names a file currently being processed from a Vault library.</summary>
    internal bool IsAboutVaultFile<TPayload>(TPayload payload) where TPayload : notnull =>
        !_vaultCandidatePaths.IsEmpty
        && payload switch
        {
            IngestionStartedEvent e => _vaultCandidatePaths.ContainsKey(e.FilePath),
            IngestionCompletedEvent e => _vaultCandidatePaths.ContainsKey(e.FilePath),
            IngestionFailedEvent e => _vaultCandidatePaths.ContainsKey(e.FilePath),
            IngestionItemProgressEvent e => _vaultCandidatePaths.ContainsKey(e.FilePath),
            _ => false,
        };

    /// <summary>A file from a Vault library is being processed.</summary>
    internal void MarkCandidate(string path) => _vaultCandidatePaths[path] = 0;

    /// <summary>The file is no longer being processed.</summary>
    internal void UnmarkCandidate(string path) => _vaultCandidatePaths.TryRemove(path, out _);
}
