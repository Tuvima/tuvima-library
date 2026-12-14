using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Pipeline;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion;

/// <summary>
/// Headless <see cref="BackgroundService"/> that orchestrates the full file
/// ingestion pipeline.  Also implements <see cref="IIngestionEngine"/> so that
/// the host can start, stop, scan and pause it without the live watcher.
///
/// The work itself is done by the parts in <c>MediaEngine.Ingestion.Pipeline</c> (health pass WP20): the seven steps a file goes
/// through, the watching and scanning of folders, and the records kept about each file. This class starts them, stops them and
/// answers the <see cref="IIngestionEngine"/> calls.
///
/// ------------------------------------------------------------------
/// Pipeline (per accepted file — spec: Phase 7 – Lifecycle Automation)
/// ------------------------------------------------------------------
///
///  1. Settle/detect and handle terminal file events.
///  2. Hash/dedupe under the per-content-hash lock.
///  3. Process the media file and quarantine corrupt input.
///  4. Score/identify, persist claims, and register the asset.
///  5. Evaluate organization readiness without moving before retail matching.
///  6. Persist embedded artwork and perform only safe in-library write-back.
///  7. Create the durable identity job that begins retail-first enrichment.
///
/// Spec: Phase 7 – Interfaces § IIngestionEngine.
/// </summary>
public sealed class IngestionEngine : BackgroundService, IIngestionEngine
{
    private readonly IFileWatcher _watcher;
    private readonly DebounceQueue _debounce;
    private readonly IBackgroundWorker _worker;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly OnboardingActivationGate _onboardingGate;
    private readonly IReconciliationService _reconciliation;
    private readonly IngestionLifetime _lifetime;
    private readonly IngestionOperations _ops;
    private readonly WatchedFolderSet _folders;
    private readonly FolderScanner _scanner;
    private readonly IngestionEventIntake _eventIntake;
    private readonly IngestionCandidatePipeline _pipeline;
    private readonly AssetMetadataRereader _rereader;
    private readonly IRestoreImportGate _restoreImportGate;

    private readonly SemaphoreSlim _watcherRecoveryLock = new(1, 1);
    private int _disposeState;

    public IngestionEngine(
        IFileWatcher watcher,
        DebounceQueue debounce,
        IBackgroundWorker worker,
        ILogger<IngestionEngine> logger,
        OnboardingActivationGate onboardingGate,
        IReconciliationService reconciliation,
        IngestionLifetime lifetime,
        IngestionOperations ops,
        WatchedFolderSet folders,
        FolderScanner scanner,
        IngestionEventIntake eventIntake,
        IngestionCandidatePipeline pipeline,
        AssetMetadataRereader rereader,
        IRestoreImportGate restoreImportGate)
    {
        _restoreImportGate = restoreImportGate;
        _watcher = watcher;
        _debounce = debounce;
        _debounce.FileVanished += OnFileVanished;
        _worker = worker;
        _logger = logger;
        _onboardingGate = onboardingGate;
        _reconciliation = reconciliation;
        _lifetime = lifetime;
        _ops = ops;
        _folders = folders;
        _scanner = scanner;
        _eventIntake = eventIntake;
        _pipeline = pipeline;
        _rereader = rereader;
    }

    // =========================================================================
    // BackgroundService
    // =========================================================================

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_onboardingGate.IsComplete)
        {
            _logger.LogInformation("Ingestion is waiting for first-run setup to complete");
            await _onboardingGate.WaitAsync(stoppingToken).ConfigureAwait(false);
        }

        // A restored backup is imported before anything is reconciled, scanned or identified (backup and restore spec D24). The Engine's
        // start-up opens this gate when its import step ends, however it ends; with nothing to restore that is before the host starts.
        await WaitForRestoreImportAsync(stoppingToken).ConfigureAwait(false);

        var lifetimeToken = _lifetime.StartRun(stoppingToken);

        // Always wire the event handler so a schema-3 library configuration refresh
        // works even if no directory was configured at startup.
        _watcher.FileDetected += _eventIntake.OnFileDetected;
        _watcher.WatcherError += OnWatcherError;

        // -- Step 1: Log server start (no paths — just the fact) ----------
        _logger.LogInformation("IngestionEngine started");
        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.ServerStarted,
            EntityType = "Server",
            Detail = "Server started",
        }, stoppingToken).ConfigureAwait(false);

        // -- Step 1b: finish any import filing that was cut short, so its file is not treated as missing
        await _scanner.RecoverInterruptedImportFilingsAsync(stoppingToken).ConfigureAwait(false);

        // -- Step 2: Reconcile BEFORE scanning ----------------------------
        // Clean orphaned DB records so the initial scan sees files as fresh
        // rather than producing false "duplicate skipped" entries.
        try
        {
            _logger.LogInformation("Running startup reconciliation...");
            var result = await _reconciliation.ReconcileAsync(stoppingToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Startup reconciliation complete: {Total} scanned, {Missing} missing",
                result.TotalScanned, result.MissingCount);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Startup reconciliation failed — continuing with scan");
        }

        // -- Step 3: Start watching + initial scan ------------------------
        // The import folder, when one is set, gets its per-type folders (never the folder itself, so an offline drive stays offline).
        _scanner.EnsureImportSubfolders();

        // From here on a saved change to the library folders starts or stops watching straight away.
        _folders.SubscribeToFolderChanges(_scanner.ScanExistingFilesAsync);
        var startupScanTargets = _folders.ReconcileWatchedFolders(startup: true);

        // Initial scan: FileSystemWatcher only detects NEW filesystem events — files
        // that are already present in the Watch Folder at startup are invisible to it.
        // Synthesise "Created" events for every existing file so the pipeline processes
        // them through the normal debounce ? hash ? duplicate-check ? process flow.
        // After reconciliation, orphaned records are cleaned, so files in the
        // watch folder are treated as genuinely new — no false duplicate skips.
        // Start the reader before a scan can fill the bounded probe and worker queues.
        var consuming = ConsumeAsync(stoppingToken);
        await _scanner.ScanExistingFilesAsync(startupScanTargets, lifetimeToken).ConfigureAwait(false);

        // Start the polling fallback in the background.
        // FileSystemWatcher can miss events on certain configurations — the poller
        // periodically sweeps the Watch Folder and synthesises Created events for
        // files that the debounce queue hasn't seen yet.
        _scanner.StartPolling(lifetimeToken);

        await consuming.ConfigureAwait(false);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        // Consume candidates until the service is stopped.
        // If no watcher is active yet, this loop simply waits — new events will
        // flow once the user sets a Watch Folder via the Settings page.
        await foreach (var candidate in _debounce.Reader.ReadAllAsync(stoppingToken)
                           .ConfigureAwait(false))
        {
            // Enqueue each candidate as an independent pipeline task.
            await _worker.EnqueueAsync(
                candidate,
                (c, ct) => ProcessCandidateAsync(c, ct),
                stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task WaitForRestoreImportAsync(CancellationToken ct)
    {
        if (_restoreImportGate.IsOpen)
        {
            return;
        }

        _logger.LogInformation("Ingestion is waiting for the restored backup to finish importing");
        await _restoreImportGate.WaitUntilOpenAsync(ct).ConfigureAwait(false);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _lifetime.Cancel();
        _folders.UnsubscribeFromFolderChanges();
        _watcher.FileDetected -= _eventIntake.OnFileDetected;
        _watcher.WatcherError -= OnWatcherError;
        _watcher.Stop();
        await _eventIntake.FlushFswBufferAsync(cancellationToken).ConfigureAwait(false);
        _debounce.Complete();
        await _worker.DrainAsync(cancellationToken).ConfigureAwait(false);

        await _ops.SafeActivityLogAsync(new Domain.Entities.SystemActivityEntry
        {
            ActionType = Domain.Constants.SystemActionType.ServerStopped,
            EntityType = "Server",
            Detail = "Ingestion engine stopped.",
        }, cancellationToken).ConfigureAwait(false);

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await _lifetime.DrainOwnedTasksAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("IngestionEngine stopped.");
    }

    // =========================================================================
    // IIngestionEngine — explicit interface (Start/StopAsync are the public API)
    // =========================================================================

    /// <inheritdoc/>
    void IIngestionEngine.Start()
    {
        if (!_restoreImportGate.IsOpen)
        {
            // The scan this call would start waits for the restore import (spec D24); the engine's own start-up scan does the same.
            _lifetime.TrackBackgroundTask(StartAfterRestoreImportAsync(), "explicit-start after restore import");
            return;
        }

        // BackgroundService is started by the host; this satisfies the interface
        // for callers that hold an IIngestionEngine reference.
        _watcher.Start();

        // Re-scan the watch directory for files that were already present before
        // the watcher started.  This covers the post-wipe restart scenario where
        // files are seeded into the watch folder and then the engine is restarted.
        var startupScanTargets = _folders.GetConfiguredScanTargets()
            .Where(target => Directory.Exists(target.Path))
            .ToList();
        _lifetime.TrackBackgroundTask(
            _scanner.ScanExistingFilesAsync(startupScanTargets, _lifetime.Token),
            "explicit-start initial scan");
    }

    private async Task StartAfterRestoreImportAsync()
    {
        await WaitForRestoreImportAsync(_lifetime.Token).ConfigureAwait(false);
        ((IIngestionEngine)this).Start();
    }

    /// <inheritdoc/>
    async Task IIngestionEngine.StopAsync(CancellationToken ct)
        => await StopAsync(ct).ConfigureAwait(false);

    /// <inheritdoc/>
    async Task IIngestionEngine.ScanDirectory(string directory, bool includeSubdirectories, CancellationToken ct)
    {
        await WaitForRestoreImportAsync(ct).ConfigureAwait(false);
        await _scanner.ScanExistingFilesAsync([new IngestionScanTarget(directory, includeSubdirectories)], ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    async Task IIngestionEngine.ScanDirectories(IReadOnlyList<IngestionScanTarget> targets, CancellationToken ct)
    {
        await WaitForRestoreImportAsync(ct).ConfigureAwait(false);
        await _scanner.ScanExistingFilesAsync(targets, ct).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    async Task IIngestionEngine.PauseWatcherAsync(CancellationToken ct)
    {
        // Stop the FSW so no new OS events are delivered while the wipe runs.
        _watcher.Stop();

        // Flush what is buffered, then clear the dedup sets so that
        // files written after the wipe are not silently dropped as duplicates.
        // The debounce channel and its consumer loop are deliberately left alive.
        await _eventIntake.PauseAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("IngestionEngine: FSW paused (watcher stopped, event buffer cleared).");
    }

    /// <inheritdoc/>
    Task IIngestionEngine.ResumeWatcherAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // Clear dedup state so files that were seen before the wipe (and whose
        // paths are now back on disk after re-seeding) can be enqueued again.
        _eventIntake.ForgetSeenPaths();

        // Restart the FSW — new OS events will flow into BufferFswEvent again.
        _watcher.Start();

        _logger.LogInformation("IngestionEngine: FSW resumed (watcher restarted, dedup state cleared).");
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    Task IIngestionEngine.RefreshImportFolderAsync(CancellationToken ct) => _scanner.RefreshImportFolderAsync(ct);

    /// <inheritdoc/>
    public Task EnqueueIntakeAsync(IntakeFileRequest request, CancellationToken ct = default) =>
        _eventIntake.EnqueueIntakeAsync(request, ct);

    /// <inheritdoc/>
    public Task<FileMetadataRereadResult> RereadAssetMetadataAsync(Guid assetId, CancellationToken ct = default) =>
        _rereader.RereadAssetMetadataAsync(assetId, ct);

    // =========================================================================
    // Hand-offs to the parts
    // =========================================================================

    private Task ProcessCandidateAsync(IngestionCandidate candidate, CancellationToken ct) =>
        _pipeline.ProcessCandidateAsync(candidate, ct);

    /// <summary>
    /// The debounce queue dropped a noticed file because it is no longer there. Nothing else will ever finish the job
    /// that was opened when the file was first noticed, so close it here.
    /// </summary>
    private void OnFileVanished(FileEvent evt)
    {
        if (_lifetime.Token.IsCancellationRequested)
        {
            return;
        }

        _lifetime.TrackBackgroundTask(
            _ops.CloseVanishedFileOperationAsync(IngestionCandidate.FromEvent(evt), _lifetime.Token),
            "vanished-file intake close-out");
    }

    private void OnWatcherError(object? sender, FileWatcherErrorEvent evt)
    {
        if (!_lifetime.Token.IsCancellationRequested)
        {
            _lifetime.TrackBackgroundTask(
                RecoverWatcherAfterErrorAsync(evt, _lifetime.Token),
                $"watcher recovery ({evt.Kind})");
        }
    }

    private async Task RecoverWatcherAfterErrorAsync(FileWatcherErrorEvent evt, CancellationToken ct)
    {
        if (!await _watcherRecoveryLock.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            _logger.LogWarning(
                "File watcher reported {Kind}: {Message}. Restarting watcher and running a targeted rescan.",
                evt.Kind,
                evt.Message);

            var scanTargets = _watcher.WatchedPaths
                .Where(Directory.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => _folders.GetConfiguredScanTargets().FirstOrDefault(target =>
                    string.Equals(target.Path, path, StringComparison.OrdinalIgnoreCase))
                    ?? new IngestionScanTarget(path, IncludeSubdirectories: false))
                .ToList();

            try
            {
                _watcher.Stop();
                _watcher.Start();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "File watcher restart failed after {Kind}", evt.Kind);
            }

            if (scanTargets.Count > 0)
            {
                await _scanner.ScanExistingFilesAsync(scanTargets, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "File watcher recovery failed after {Kind}", evt.Kind);
        }
        finally
        {
            _watcherRecoveryLock.Release();
        }
    }

    public override void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        _lifetime.MarkDisposed();
        _lifetime.Cancel();
        _folders.UnsubscribeFromFolderChanges();
        _watcher.FileDetected -= _eventIntake.OnFileDetected;
        _watcher.WatcherError -= OnWatcherError;
        _debounce.FileVanished -= OnFileVanished;
        _eventIntake.StopTimer();

        base.Dispose();
        _lifetime.DisposeSignals();
    }
}
