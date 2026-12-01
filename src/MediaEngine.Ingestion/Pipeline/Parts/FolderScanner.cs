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

/// <summary>Looks through the watched folders for files to ingest: the scan at start-up and on request, the periodic sweep, and the Import folder.</summary>
public sealed class FolderScanner
{
    private readonly DebounceQueue _debounce;
    private readonly IngestionScanFilter _filter;
    private readonly IImportFolderService _importFolders;
    private readonly IImportFolderFiler _importFiler;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly IMediaAssetRepository _assetRepo;
    private readonly ConcurrencyGuard _concurrencyGuard;
    private readonly IngestionOperations _ops;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly WatchedFolderSet _folders;
    private readonly IngestionIntakeState _state;
    private readonly IngestionEventIntake _eventIntake;
    private readonly IngestionLifetime _lifetime;

    public FolderScanner(
        DebounceQueue debounce,
        IngestionScanFilter filter,
        IImportFolderService importFolders,
        IImportFolderFiler importFiler,
        IOptions<IngestionOptions> options,
        ILogger<IngestionEngine> logger,
        IMediaAssetRepository assetRepo,
        ConcurrencyGuard concurrencyGuard,
        IngestionOperations ops,
        IngestionFileMaintenance fileMaintenance,
        WatchedFolderSet folders,
        IngestionIntakeState state,
        IngestionEventIntake eventIntake,
        IngestionLifetime lifetime)
    {
        _debounce = debounce;
        _filter = filter;
        _importFolders = importFolders;
        _importFiler = importFiler;
        _options = options.Value;
        _logger = logger;
        _assetRepo = assetRepo;
        _concurrencyGuard = concurrencyGuard;
        _ops = ops;
        _fileMaintenance = fileMaintenance;
        _folders = folders;
        _state = state;
        _eventIntake = eventIntake;
        _lifetime = lifetime;
    }

    internal async Task ScanExistingFilesAsync(IReadOnlyList<IngestionScanTarget> targets, CancellationToken ct = default)
    {
        var scanTargets = targets
            .Where(target => !string.IsNullOrWhiteSpace(target.Path))
            .Select(target => new IngestionScanTarget(ScanFileRules.NormalizeDirectoryPath(target.Path), target.IncludeSubdirectories))
            .Where(target => Directory.Exists(target.Path))
            .GroupBy(target => target.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => new IngestionScanTarget(
                group.Key,
                group.Any(target => target.IncludeSubdirectories)))
            .ToList();

        if (scanTargets.Count == 0)
        {
            return;
        }

        var movingPaths = await _fileMaintenance.LoadMovePathsAsync(ct).ConfigureAwait(false);
        var newEvents = new List<FileEvent>();
        var resumedEvents = new List<FileEvent>();
        var acceptedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var excluded = 0;
        var heldForSource = 0;
        var resumed = 0;

        foreach (var target in scanTargets)
        {
            var searchOption = target.IncludeSubdirectories
                ? SearchOption.AllDirectories
                : SearchOption.TopDirectoryOnly;

            try
            {
                foreach (var filePath in Directory.EnumerateFiles(target.Path, "*.*", searchOption))
                {
                    ct.ThrowIfCancellationRequested();

                    // Skip files inside the .data directory - staging, images, and database
                    // live here and must not be re-ingested automatically.
                    if (_filter.ShouldIgnoreScanFile(filePath))
                    {
                        continue;
                    }

                    // A file that stayed on disk when its title was deleted from the library is not added back by a scan.
                    if (await _filter.IsExcludedAsync(filePath, ct).ConfigureAwait(false))
                    {
                        excluded++;
                        continue;
                    }

                    // A Movies, TV or Comics file waits until a source that can identify it works (Plugins screens v4 D38).
                    if (_filter.IsHeld(filePath))
                    {
                        heldForSource++;
                        continue;
                    }

                    // Seed the polling fingerprint cache during the initial scan so the
                    // fallback sweep does not immediately reconsider settled files.
                    var normalizedPath = Path.GetFullPath(filePath);

                    // A file Library is moving right now is not a new file; the move brings its record up to date.
                    if (movingPaths.Contains(normalizedPath))
                    {
                        skipped++;
                        continue;
                    }

                    _state.TrackPollFingerprint(normalizedPath, IngestionIntakeState.GetPollFingerprint(filePath));

                    if (!acceptedPaths.Add(normalizedPath))
                    {
                        skipped++;
                        continue;
                    }

                    // One shared decision (see IntakeDecider): this version of the file is done or is Library's own write-back (skip),
                    // earlier work on it was left unfinished (resume), or it is new or changed since it was last read (take).
                    var decision = await _ops.DecideIntakeAsync(normalizedPath, ct).ConfigureAwait(false);
                    if (decision.Action == IntakeAction.Skip)
                    {
                        skipped++;
                        continue;
                    }

                    if (decision.Action == IntakeAction.Resume && decision.Operation is { } trackedOperation)
                    {
                        await _ops.RequeueTrackedIngestionOperationAsync(trackedOperation, ct).ConfigureAwait(false);
                        resumedEvents.Add(new FileEvent
                        {
                            Path = normalizedPath,
                            EventType = FileEventType.Created,
                            OccurredAt = DateTimeOffset.UtcNow,
                        });
                        resumed++;
                        continue;
                    }

                    newEvents.Add(new FileEvent
                    {
                        Path = normalizedPath,
                        EventType = FileEventType.Created,
                        OccurredAt = DateTimeOffset.UtcNow,
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Initial scan of watch directory failed after {Count} accepted file(s): {Dir}",
                    newEvents.Count + resumedEvents.Count, target.Path);
            }
        }

        if (excluded > 0)
        {
            _logger.LogInformation(
                "Initial scan: left {Excluded} excluded file(s) alone across {TargetCount} scan target(s)",
                excluded, scanTargets.Count);
        }

        if (heldForSource > 0)
        {
            _logger.LogInformation(
                "Initial scan: {Held} file(s) are waiting for a source that can identify them; a later sweep adds them once one works",
                heldForSource);
        }

        if (skipped > 0)
        {
            _logger.LogInformation(
                "Initial scan: skipped {Skipped} already-known or duplicate file(s) across {TargetCount} scan target(s)",
                skipped, scanTargets.Count);
        }

        if (newEvents.Count == 0 && resumedEvents.Count == 0)
        {
            _concurrencyGuard.Cleanup();
            return;
        }

        _logger.LogInformation(
            "Initial scan: enqueued {NewCount} new file(s) and resumed {ResumedCount} tracked file(s) across {TargetCount} scan target(s)",
            newEvents.Count,
            resumed,
            scanTargets.Count);

        foreach (var evt in newEvents.Concat(resumedEvents))
        {
            await _ops.EnsureIngestionOperationAsync(evt, MediaOperationStage.Discovered, ct).ConfigureAwait(false);
            _debounce.Enqueue(evt);
        }
        _concurrencyGuard.Cleanup();
    }

    /// <summary>
    /// Periodically sweeps the Watch Folder for files that the
    /// <see cref="System.IO.FileSystemWatcher"/> may have missed.
    /// Synthesises <c>Created</c> events into the debounce queue;
    /// the normal hash-based duplicate check prevents double-processing.
    /// </summary>
    internal async Task PollWatchDirectoryAsync(CancellationToken ct)
    {
        if (_options.PollIntervalSeconds <= 0)
        {
            return;
        }

        var interval = TimeSpan.FromSeconds(_options.PollIntervalSeconds);
        _logger.LogInformation(
            "Polling fallback active: sweeping {Count} watch folder(s) every {Seconds}s",
            _folders.GetConfiguredScanTargets().Count,
            _options.PollIntervalSeconds);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }

            await SweepImportFolderAsync(ct).ConfigureAwait(false);

            var scanTargets = _folders.GetConfiguredScanTargets()
                .Where(target => Directory.Exists(target.Path))
                .ToList();

            if (scanTargets.Count == 0)
            {
                continue;
            }

            var seenPollPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var movingPaths = await _fileMaintenance.LoadMovePathsAsync(ct).ConfigureAwait(false);

            var rawKnownPaths = await _assetRepo.GetAllFilePathsAsync(ct).ConfigureAwait(false);
            var knownPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var trackedPath in rawKnownPaths)
            {
                try
                {
                    knownPaths.Add(Path.GetFullPath(trackedPath));
                }
                catch
                {
                    // Ignore malformed stored paths and continue the sweep.
                }
            }

            foreach (var target in scanTargets)
            {
                try
                {
                    var watchDirectory = target.Path;
                    var searchOption = target.IncludeSubdirectories
                        ? SearchOption.AllDirectories
                        : SearchOption.TopDirectoryOnly;
                    int inspected = 0;
                    int changed = 0;
                    int queued = 0;
                    int unchanged = 0;
                    int ignored = 0;
                    int missing = 0;

                    foreach (var filePath in Directory.EnumerateFiles(watchDirectory, "*.*", searchOption))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            break;
                        }

                        if (_filter.ShouldIgnoreScanFile(filePath))
                        {
                            ignored++;
                            continue;
                        }

                        // Counted with the ignored files: it is left alone on purpose.
                        if (await _filter.IsExcludedAsync(filePath, ct).ConfigureAwait(false))
                        {
                            ignored++;
                            continue;
                        }

                        // Held files are looked at again on the next sweep, so they are added by themselves once a source works.
                        if (_filter.IsHeld(filePath))
                        {
                            ignored++;
                            continue;
                        }

                        inspected++;

                        var normalizedPath = Path.GetFullPath(filePath);
                        seenPollPaths.Add(normalizedPath);
                        if (movingPaths.Contains(normalizedPath))
                        {
                            // Library is moving this file; the move brings its record up to date.
                            ignored++;
                            continue;
                        }

                        var fingerprint = IngestionIntakeState.GetPollFingerprint(filePath);
                        var trackedInDb = knownPaths.Contains(normalizedPath);
                        var hasPreviousFingerprint = _state.TryGetPollFingerprint(normalizedPath, out var previousFingerprint);
                        var fingerprintChanged = hasPreviousFingerprint && previousFingerprint != fingerprint;

                        if (fingerprintChanged)
                        {
                            changed++;
                        }

                        if (!trackedInDb)
                        {
                            missing++;
                        }

                        if (hasPreviousFingerprint && !fingerprintChanged && trackedInDb)
                        {
                            unchanged++;
                            continue;
                        }

                        var pollEvt = new FileEvent
                        {
                            Path = normalizedPath,
                            EventType = FileEventType.Created,
                            OccurredAt = DateTimeOffset.UtcNow,
                        };

                        if (_eventIntake.BufferFswEvent(pollEvt))
                        {
                            _state.TrackPollFingerprint(normalizedPath, fingerprint);
                            queued++;
                        }
                        else
                        {
                            ignored++;
                        }
                    }

                    _logger.LogInformation(
                        "Poll sweep: inspected {Inspected}, changed {Changed}, queued {Queued}, unchanged {Unchanged}, ignored {Ignored}, missing {Missing} in {Dir}",
                        inspected,
                        changed,
                        queued,
                        unchanged,
                        ignored,
                        missing,
                        watchDirectory);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Poll sweep failed for {Dir}", target.Path);
                }
            }

            _state.PrunePollFingerprints(seenPollPaths);
            _concurrencyGuard.Cleanup();
        }
    }

    // =========================================================================
    // Re-organize already-ingested files still sitting in the Watch Folder
    // =========================================================================

    /// <summary>
    /// The periodic look at the import folder: starts watching it if it was set after startup, and files anything that was
    /// waiting for a managed folder, a drive to come back or a review to be resolved.
    /// </summary>
    internal async Task SweepImportFolderAsync(CancellationToken ct)
    {
        if (_importFolders.GetImportPath() is not { } importPath || !Directory.Exists(importPath))
        {
            return;
        }

        _importFolders.EnsureSubfolders();
        _folders.EnsureImportFolderWatched(importPath);

        try
        {
            await _importFiler.FilePendingAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Filing the files waiting in the import folder failed - will try again on the next pass");
        }
    }

    internal async Task RefreshImportFolderCoreAsync(string importPath, CancellationToken ct)
    {
        try
        {
            // The folder may have been set after startup: make sure it is watched, then look at what is already in it.
            _importFolders.EnsureSubfolders();
            _folders.EnsureImportFolderWatched(importPath);
            await ScanExistingFilesAsync([new IngestionScanTarget(importPath)], ct).ConfigureAwait(false);

            await _importFiler.FilePendingAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Checking the import folder failed - it will be checked again on the next pass");
        }
    }

    internal async Task RecoverInterruptedImportFilingsAsync(CancellationToken ct)
    {
        try
        {
            await _importFiler.RecoverInterruptedFilingsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Finishing interrupted import filings failed - they will be retried on the next start");
        }
    }

    /// <summary>Starts the periodic sweep as owned background work, when it is switched on.</summary>
    internal void StartPolling(CancellationToken lifetimeToken)
    {
        if (_options.PollIntervalSeconds > 0)
        {
            _lifetime.TrackBackgroundTask(PollWatchDirectoryAsync(lifetimeToken), "watch-folder polling");
        }
    }

    /// <summary>Makes the Import folder's per-type folders, when one is set.</summary>
    internal void EnsureImportSubfolders() => _importFolders.EnsureSubfolders();

    /// <summary>Looks at the Import folder again (it may have been set after start-up) as owned background work.</summary>
    internal Task RefreshImportFolderAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var importPath = _importFolders.GetImportPath();
        if (string.IsNullOrWhiteSpace(importPath) || !Directory.Exists(importPath))
        {
            return Task.CompletedTask;
        }

        // The look at the folder can take a while for a big folder, so it runs as owned background work.
        _lifetime.TrackBackgroundTask(RefreshImportFolderCoreAsync(importPath, _lifetime.Token), "import-folder refresh");
        return Task.CompletedTask;
    }
}
