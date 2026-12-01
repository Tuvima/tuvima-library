using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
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

/// <summary>Takes one file through the seven steps, and records a failure that escapes them.</summary>
public sealed class IngestionCandidatePipeline
{
    private readonly IReadOnlyList<IIngestionStage> _ingestionStages;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly IImportFolderService _importFolders;
    private readonly ImportFolderRouting _importRouting;
    private readonly IVaultIngestionHook _vaultHook;
    private readonly IngestionVaultGuard _vaultGuard;
    private readonly IItemExtrasScanner _extrasScanner;
    private readonly IngestionOperations _ops;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly ConcurrencyGuard _concurrencyGuard;
    private readonly IngestionIntakeState _state;

    public IngestionCandidatePipeline(
        ILogger<IngestionEngine> logger,
        ILibraryFolderResolver libraryFolderResolver,
        IImportFolderService importFolders,
        ImportFolderRouting importRouting,
        IVaultIngestionHook vaultHook,
        IngestionVaultGuard vaultGuard,
        IItemExtrasScanner extrasScanner,
        IngestionOperations ops,
        IngestionFileMaintenance fileMaintenance,
        ConcurrencyGuard concurrencyGuard,
        IngestionIntakeState state,
        IngestionStages stages)
    {
        _logger = logger;
        _libraryFolderResolver = libraryFolderResolver;
        _importFolders = importFolders;
        _importRouting = importRouting;
        _vaultHook = vaultHook;
        _vaultGuard = vaultGuard;
        _extrasScanner = extrasScanner;
        _ops = ops;
        _fileMaintenance = fileMaintenance;
        _concurrencyGuard = concurrencyGuard;
        _state = state;
        _ingestionStages =
        [
            new DelegateIngestionStage("settle/detect", stages.Settle.RunSettleAndDetectStageAsync),
            new DelegateIngestionStage("hash/dedupe", stages.HashDedupe.RunHashAndDedupeStageAsync),
            new DelegateIngestionStage("process", stages.Process.RunProcessStageAsync),
            new DelegateIngestionStage("score/identify", stages.ScoreIdentify.RunScoreAndIdentifyStageAsync),
            new DelegateIngestionStage("organize", stages.Organize.RunOrganizeStageAsync),
            new DelegateIngestionStage("write-back", stages.WriteBack.RunWriteBackStageAsync),
            new DelegateIngestionStage("identity-job creation", stages.IdentityJob.RunIdentityJobStageAsync),
        ];
    }

    internal async Task ProcessCandidateAsync(IngestionCandidate candidate, CancellationToken ct)
    {
        try
        {
            await ProcessCandidateCoreAsync(candidate, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await _ops.RecordUnhandledCandidateFailureAsync(candidate, ex, ct).ConfigureAwait(false);
        }
        finally
        {
            _state.ReleaseActivePath(candidate.Path);
            _concurrencyGuard.Cleanup();
        }
    }

    internal async Task ProcessCandidateCoreAsync(IngestionCandidate candidate, CancellationToken ct)
    {
        // A file being moved by Library is the move lane's to look after: it is never marked missing, and its new place is never
        // taken for a new file.
        if (await _fileMaintenance.IsMoveInProgressAsync(candidate.Path, candidate.OldPath, ct).ConfigureAwait(false))
        {
            _logger.LogInformation(
                "Ignored {EventType} for \"{FileName}\": Library is moving it and will bring its record up to date.",
                candidate.EventType, Path.GetFileName(candidate.Path));
            return;
        }

        var context = new IngestionPipelineContext(candidate);
        context.Library = candidate.Intake?.HasDestinationHint == true
            ? _libraryFolderResolver.ResolveById(candidate.Intake.DestinationLibraryId!)
            : _libraryFolderResolver.ResolveForPath(candidate.Path);

        // A file in one of the Import folder's per-type folders belongs to that type's library from the start.
        if (context.Library is null && _importFolders.ResolveTypePrior(candidate.Path) is { } importType)
        {
            context.Library = await _importRouting.ResolveImportLibraryAsync(importType, ct).ConfigureAwait(false);
        }

        if (candidate.Intake?.HasDestinationHint == true && context.Library is null)
        {
            throw new InvalidOperationException(
                $"Direct intake destination library '{candidate.Intake.DestinationLibraryId}' is not configured.");
        }

        // A file in a Vault library announces nothing while it is processed (Videos spec D17, D32).
        context.IsVault = _vaultHook is not null
            && await _vaultHook.IsVaultLibraryAsync(context.Library?.Id, ct).ConfigureAwait(false);
        if (context.IsVault)
        {
            _vaultGuard.MarkCandidate(candidate.Path);
        }

        // Everything logged while a Vault file is processed carries a marker the log writers drop (Videos spec D17, D33), so a log
        // call that names the file (even by its bare name) in any stage never reaches the console or the technical log.
        using var vaultLogScope = context.IsVault
            ? _logger.BeginScope(new Dictionary<string, object> { [VaultLocationGuard.LogScopeProperty] = true })
            : null;

        // A document, picture or clip beside a title's own files is an Extra of that title (Extras spec D5): it is stored by the
        // Extras scan, never enters the episode pipeline, and never goes to Needs Review.
        if (!context.IsVault)
        {
            if (candidate.EventType == FileEventType.Deleted)
            {
                _extrasScanner.NoteFile(candidate.Path);
            }
            else if (await _extrasScanner.ClaimsFileAsync(candidate.Path, context.Library, ct).ConfigureAwait(false))
            {
                _logger.LogInformation("\"{FileName}\" is an Extra of its title; it is kept with the title, not ingested", Path.GetFileName(candidate.Path));
                // The file was noticed (and a work row opened) before this check, and nothing after it runs, so close the
                // row here; otherwise it stays "queued, discovered" forever and the activity strip never says done.
                var extraOperation = await _ops.EnsureIngestionOperationAsync(candidate, MediaOperationStage.Queued, ct).ConfigureAwait(false);
                await _ops.CompleteOperationAsync(extraOperation, "Kept with its title as an Extra.", ct).ConfigureAwait(false);
                return;
            }
        }

        try
        {
            foreach (var stage in _ingestionStages)
            {
                await stage.ExecuteAsync(context, ct).ConfigureAwait(false);
                if (context.IsComplete)
                {
                    return;
                }
            }
        }
        finally
        {
            _vaultGuard.UnmarkCandidate(candidate.Path);
            if (context.HashLock is not null && context.Hash is not null)
            {
                context.HashLock.Release();
                _concurrencyGuard.ReleaseHashLock(context.Hash.Hex);
            }
        }
    }
}
