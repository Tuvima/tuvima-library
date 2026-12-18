using System.Diagnostics;
using System.Text.Json;
using MediaEngine.Application.Enrichment;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Pipeline;
using MediaEngine.Storage.Services;

namespace MediaEngine.Application.Pipeline;

/// <summary>
/// Background service that periodically scans all Normal-status assets and
/// verifies their files still exist on disk. Missing files are logged and
/// now-empty media folders are cleaned up.
///
/// Also performs three folder-maintenance passes:
/// <list type="bullet">
///   <item><b>Empty folder pruning:</b> Walks the Library Root bottom-up and
///     deletes any empty directory while leaving category roots intact.</item>
///   <item><b>Orphaned people cleanup:</b> Scans canonical .data/assets/people
///     folders and removes folders whose person record is gone or no longer linked.</item>
///   <item><b>Stale sidecar cleanup:</b> Removes stray category-root metadata sidecars.</item>
/// </list>
///
/// Also exposes <see cref="ReconcileAsync"/> for manual trigger via API.
///
/// Follows the same loop pattern as <see cref="ActivityPruningService"/>.
/// </summary>
public sealed partial class LibraryReconciliationService : BackgroundService, IReconciliationService
{
    private readonly IMediaAssetRepository _assetRepo;
    private readonly IMetadataClaimRepository _claimRepo;
    private readonly ICanonicalValueRepository _canonicalRepo;
    private readonly ISystemActivityRepository _activityRepo;
    private readonly IPersonRepository _personRepo;
    private readonly IReviewQueueRepository _reviewRepo;
    private readonly ICollectionRepository _collectionRepo;
    private readonly IEventPublisher _publisher;
    private readonly WorkHierarchyMaintenanceService _hierarchyMaintenance;
    private readonly IWorkIdentityReconciliationService _workIdentityReconciliation;
    private readonly CollectionBackfillService _collectionBackfill;
    private readonly IConfigurationLoader _configLoader;
    private readonly AssetPathService _assetPaths;
    private readonly IDatabaseConnection _db;
    private readonly ILibraryFolderResolver _libraryFolderResolver;
    private readonly MediaEngine.Ingestion.Contracts.IImportFolderService _importFolders;
    private readonly MediaEngine.Ingestion.Services.ImportFilingJournal _importJournal;
    private readonly ScheduledTaskRunner _runner;
    private readonly MediaEngine.Ingestion.Services.AssetMissingFileGuard _missingFileGuard;
    private readonly ILogger<LibraryReconciliationService> _logger;

    /// <summary>Tuvima's own working folder under the library root (staging, caches, images, database).</summary>
    private const string DataFolderName = ".data";

    public LibraryReconciliationService(
        IMediaAssetRepository assetRepo,
        IMetadataClaimRepository claimRepo,
        ICanonicalValueRepository canonicalRepo,
        ISystemActivityRepository activityRepo,
        IPersonRepository personRepo,
        IReviewQueueRepository reviewRepo,
        ICollectionRepository collectionRepo,
        IEventPublisher publisher,
        WorkHierarchyMaintenanceService hierarchyMaintenance,
        IWorkIdentityReconciliationService workIdentityReconciliation,
        CollectionBackfillService collectionBackfill,
        IConfigurationLoader configLoader,
        AssetPathService assetPaths,
        IDatabaseConnection db,
        ILibraryFolderResolver libraryFolderResolver,
        ScheduledTaskRunner runner,
        ILogger<LibraryReconciliationService> logger,
        MediaEngine.Ingestion.Contracts.IImportFolderService importFolders,
        MediaEngine.Ingestion.Services.ImportFilingJournal importJournal,
        IFileMoveInProgress moveInProgress)
    {
        _missingFileGuard = new MediaEngine.Ingestion.Services.AssetMissingFileGuard(
            libraryFolderResolver, importFolders, importJournal, moveInProgress);
        _runner = runner;
        _importFolders = importFolders;
        _importJournal = importJournal;
        _assetRepo = assetRepo;
        _claimRepo = claimRepo;
        _canonicalRepo = canonicalRepo;
        _activityRepo = activityRepo;
        _personRepo = personRepo;
        _reviewRepo = reviewRepo;
        _collectionRepo = collectionRepo;
        _publisher = publisher;
        _hierarchyMaintenance = hierarchyMaintenance;
        _workIdentityReconciliation = workIdentityReconciliation;
        _collectionBackfill = collectionBackfill;
        _configLoader = configLoader;
        _assetPaths = assetPaths;
        _db = db;
        _libraryFolderResolver = libraryFolderResolver;
        _logger = logger;
    }

    // ── IReconciliationService ────────────────────────────────────────────

    /// <inheritdoc />
    async Task<ReconciliationSummary> IReconciliationService.ReconcileAsync(CancellationToken ct)
    {
        var result = await ReconcileAsync(ct).ConfigureAwait(false);
        return new ReconciliationSummary(result.TotalScanned, result.MissingCount, result.ElapsedMs);
    }

    // ── BackgroundService ─────────────────────────────────────────────────

    /// <summary>Cron expression for the reconciliation schedule. Default: 5 AM daily.</summary>
    private const string DefaultSchedule = "0 5 * * *";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("LibraryReconciliationService started — schedule: {Schedule}", DefaultSchedule);

        // The IngestionEngine already runs reconciliation at startup (Step 2),
        // so this background loop waits the full interval before its first run
        // to avoid a duplicate reconciliation within seconds of boot.

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var maintenance = _configLoader.LoadMaintenance();
                var intervalHours = maintenance.ReconciliationIntervalHours;

                if (intervalHours > 0)
                {
                    var schedule = maintenance.Schedules.GetValueOrDefault("library_reconciliation", DefaultSchedule);
                    if (string.IsNullOrWhiteSpace(schedule))
                    {
                        schedule = DefaultSchedule;
                    }

                    var nextRun = CronScheduler.NextRunAt(schedule, TimeSpan.FromHours(24));
                    await CronScheduler.WaitUntilAsync(nextRun, stoppingToken);
                    await _runner.RunAsync(ScheduledTaskKeys.LibraryReconciliation, async ct =>
                    {
                        var result = await ReconcileAsync(ct);
                        return TaskRunResult.Succeeded(
                            result.TotalScanned, $"Checked {result.TotalScanned} files; {result.MissingCount} missing.");
                    }, stoppingToken);
                }
                else
                {
                    // Disabled — check again in 1 hour in case config changes.
                    await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Library reconciliation failed; will retry next cycle");
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
        }
    }

    /// <summary>
    /// Scans all Normal-status assets, verifies files exist on disk,
    /// and cleans up any orphans found.
    /// </summary>
    public async Task<ReconciliationResult> ReconcileAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var startedAt = DateTimeOffset.UtcNow;
        var allAssets = await _assetRepo.ListByStatusAsync(AssetStatus.Normal, ct);
        // A Vault file is never counted, listed or logged here (Videos spec D17, D32). Its missing-file cleanup runs quietly below.
        var vaultAssetIds = ReadVaultAssetIds();
        IReadOnlyList<MediaAsset> assets = vaultAssetIds.Count == 0
            ? allAssets
            : allAssets.Where(asset => !vaultAssetIds.Contains(asset.Id)).ToList();
        var libraries = _configLoader.LoadLibraries();
        var sources = new CleanupSources(libraries, assets, _importFolders);
        foreach (var group in allAssets.Where(asset => vaultAssetIds.Contains(asset.Id))
                     .GroupBy(asset => asset.LibraryId, StringComparer.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(group.Key))
            {
                await RemoveMissingVaultFilesQuietlyAsync(group.ToList(), libraries, group.Key, ct).ConfigureAwait(false);
            }
        }

        int missingCount = 0;
        HashSet<string>? arrivals = null;

        // Collect missing-file details for the completion summary.
        var missingFiles = new List<object>();

        foreach (var asset in assets)
        {
            ct.ThrowIfCancellationRequested();

            if (File.Exists(asset.FilePathRoot) || !await sources.AllowsRemovalAsync(asset, ct).ConfigureAwait(false))
            {
                continue;
            }

            // One shared rule (also used by intake): a file is only missing for real when its folder and drive can be reached
            // and no move or filing of it is under way. Otherwise the record keeps its identity and history.
            var (fileState, deferReason) = await _missingFileGuard.JudgeAsync(asset, ct).ConfigureAwait(false);
            if (fileState != MediaEngine.Ingestion.Services.AssetFileState.Gone)
            {
                _logger.LogWarning(
                    "Reconciliation deferred missing-file cleanup for asset {Id}: {Reason}", asset.Id, deferReason);
                continue;
            }

            _logger.LogInformation(
                "Reconciliation: file missing for asset {Id} at {Path}",
                asset.Id, asset.FilePathRoot);

            // Discovery follows reconciliation at startup. Leave the original row available for
            // DuplicateFileHandler to reconnect, including when a source could not be inspected.
            arrivals ??= await FindArrivalHashesAsync(allAssets, libraries, ct).ConfigureAwait(false);
            if (arrivals is null)
            {
                _logger.LogWarning("Missing-file cleanup deferred because the source inventory was incomplete.");
                break;
            }

            if (arrivals.Contains(asset.ContentHash) || !await StillMissingAsync(asset, sources, ct).ConfigureAwait(false))
            {
                continue;
            }

            // Absence of one asset does not establish ownership of any neighbouring sidecar.
            // Delete DB records only.
            await _claimRepo.DeleteByEntityAsync(asset.Id, ct);
            await _canonicalRepo.DeleteByEntityAsync(asset.Id, ct);
            await _assetRepo.DeleteAsync(asset.Id, ct);
            // Dismiss any pending review queue items for this entity so they
            // no longer appear in the Needs Review tab after the file is gone.
            await _reviewRepo.DismissAllByEntityAsync(asset.Id, ct);

            // Collect details for the completion summary (no separate per-file entry needed).
            missingFiles.Add(new
            {
                entity_id = asset.Id.ToString(),
                filename = Path.GetFileName(asset.FilePathRoot),
                action = "Records and artifacts deleted",
            });

            // Still log a per-file entry so the entity ID is recorded in the activity log
            // (used by the Dashboard to hide the reprocess button for deleted assets).
            await _activityRepo.LogAsync(new SystemActivityEntry
            {
                ActionType = SystemActionType.ReconciliationMissing,
                EntityId = asset.Id,
                EntityType = "MediaAsset",
                Detail = $"Missing file detected: {Path.GetFileName(asset.FilePathRoot)}",
            }, ct);

            missingCount++;
        }

        // ── Database hierarchy pruning ────────────────────────────────────────
        // After deleting MediaAssets, remove any Editions / Works / Collections that
        // are now empty so they stop appearing on the home page.
        var collectionBackfill = await _collectionBackfill.RunAutomaticAsync(ct).ConfigureAwait(false);
        if (collectionBackfill.ProcessedCount > 0)
        {
            _logger.LogInformation(
                "Reconciliation: collection backfill processed {Processed}/{Candidates} candidate work(s), assigned {Assigned}, created {Created}, skipped {Skipped}, failed {Failed}",
                collectionBackfill.ProcessedCount,
                collectionBackfill.CandidateCount,
                collectionBackfill.AssignedCount,
                collectionBackfill.CreatedCollectionCount,
                collectionBackfill.SkippedCount,
                collectionBackfill.FailedCount);
        }

        int hierarchyPruned = 0;
        if (missingCount > 0)
        {
            hierarchyPruned = await _collectionRepo.PruneOrphanedHierarchyAsync(ct);
            hierarchyPruned += await _hierarchyMaintenance.CleanupEmptyParentsAsync(ct);
            if (hierarchyPruned > 0)
            {
                _logger.LogInformation(
                    "Reconciliation: pruned {Count} orphaned hierarchy records (editions/works/collections)",
                    hierarchyPruned);
            }
        }

        var duplicateReadWorksMerged = await _workIdentityReconciliation
            .MergeDuplicateReadWorksByQidAsync(ct)
            .ConfigureAwait(false);
        var audiobookAuthorsAligned = await _workIdentityReconciliation
            .AlignAudiobookAuthorsWithBooksByQidAsync(ct)
            .ConfigureAwait(false);

        // ── Folder Maintenance Passes ───────────────────────────────────────

        var core = _configLoader.LoadCore();
        int foldersCleanedCount = 0;
        int orphanPeopleCount = 0;
        int staleSidecarsCount = 0;

        if (!string.IsNullOrWhiteSpace(core.LibraryRoot) && Directory.Exists(core.LibraryRoot))
        {
            // Pass 1: Empty folder pruning (bottom-up).
            var libraryRoots = ConfiguredLibraryRoots(_configLoader.LoadLibraries());
            foldersCleanedCount = PruneEmptyFolders(core.LibraryRoot, libraryRoots, _logger, ct);

            // Pass 2: Orphaned people cleanup.
            orphanPeopleCount = await CleanOrphanedPeopleAsync(core.LibraryRoot, ct);

            // Pass 3: Stale category-root sidecar cleanup.
            // Removes library.xml files that were incorrectly written directly inside a
            // category folder (e.g., Books/library.xml) by AutoOrganizeService when a
            // shallow organization template caused collectionFolder to resolve to the category root.
            staleSidecarsCount = CleanStaleRootSidecars(core.LibraryRoot);
        }

        sw.Stop();

        // Log a single consolidated FolderCleaned entry when any folder maintenance pass
        // cleaned up at least one item. Sub-items in ChangesJson let the Dashboard
        // show detail without flooding the timeline with separate entries per pass.
        int totalFolderOps = foldersCleanedCount + orphanPeopleCount + staleSidecarsCount;
        if (totalFolderOps > 0)
        {
            var subItems = new List<object>();
            if (foldersCleanedCount > 0)
            {
                subItems.Add(new { label = "Empty folders pruned", count = foldersCleanedCount });
            }

            if (orphanPeopleCount > 0)
            {
                subItems.Add(new { label = "Orphaned people folders removed", count = orphanPeopleCount });
            }

            if (staleSidecarsCount > 0)
            {
                subItems.Add(new { label = "Stale root sidecars cleaned", count = staleSidecarsCount });
            }

            await _activityRepo.LogAsync(new SystemActivityEntry
            {
                ActionType = SystemActionType.FolderCleaned,
                EntityType = "System",
                Detail = $"Cleaned {totalFolderOps} folder(s)",
                ChangesJson = JsonSerializer.Serialize(new { items = subItems }),
            }, ct);
        }

        // Log completion with full details so the Dashboard can show a single grouped entry.
        await _activityRepo.LogAsync(new SystemActivityEntry
        {
            ActionType = SystemActionType.ReconciliationCompleted,
            EntityType = "System",
            Detail = $"Reconciliation complete — scanned {assets.Count}, {missingCount} missing, {audiobookAuthorsAligned} audiobook author identities aligned, {hierarchyPruned} hierarchy rows pruned, {foldersCleanedCount} empty folders cleaned, {orphanPeopleCount} orphan people removed, {staleSidecarsCount} stale root sidecars cleaned",
            ChangesJson = JsonSerializer.Serialize(new
            {
                total_scanned = assets.Count,
                missing_count = missingCount,
                hierarchy_pruned = hierarchyPruned,
                duplicate_read_works_merged = duplicateReadWorksMerged,
                audiobook_authors_aligned = audiobookAuthorsAligned,
                folders_cleaned = foldersCleanedCount,
                orphan_people = orphanPeopleCount,
                stale_root_sidecars = staleSidecarsCount,
                elapsed_ms = sw.ElapsedMilliseconds,
                started_at = startedAt.ToString("O"),
                missing_files = missingFiles,
            }),
        }, ct);

        // Broadcast a library-changed event so Dashboard circuits that are already
        // open invalidate their collection cache and refresh the home page.
        if (missingCount > 0
            || duplicateReadWorksMerged > 0
            || audiobookAuthorsAligned > 0
            || collectionBackfill.AssignedCount > 0)
        {
            try
            {
                var eventName = missingCount > 0 || duplicateReadWorksMerged > 0
                    ? SignalREvents.MediaRemoved
                    : SignalREvents.MediaAdded;

                await _publisher.PublishAsync(
                    eventName,
                    new ReconciliationLibraryChangedEvent(
                        "reconciliation",
                        missingCount,
                        duplicateReadWorksMerged,
                        collectionBackfill.AssignedCount),
                    ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to publish MediaRemoved SignalR event after reconciliation");
            }
        }

        _logger.LogInformation(
            "Reconciliation complete: {Total} scanned, {Missing} missing, {CollectionBackfillAssigned} collection assignments repaired, {HierarchyPruned} hierarchy rows pruned, " +
            "{DuplicateReadWorksMerged} duplicate read works merged, {AudiobookAuthorsAligned} audiobook author identities aligned, {FoldersCleaned} empty folders, {OrphanPeople} orphan people, " +
            "{StaleSidecars} stale root sidecars, {Elapsed}ms",
            assets.Count, missingCount, collectionBackfill.AssignedCount, hierarchyPruned, duplicateReadWorksMerged, audiobookAuthorsAligned, foldersCleanedCount,
            orphanPeopleCount, staleSidecarsCount, sw.ElapsedMilliseconds);

        return new ReconciliationResult(
            assets.Count,
            missingCount,
            sw.ElapsedMilliseconds,
            duplicateReadWorksMerged,
            audiobookAuthorsAligned);
    }

    private HashSet<Guid> ReadVaultAssetIds()
    {
        using var connection = _db.CreateConnection();
        return LibraryReconciliationReadRepository.QueryVaultAssetIds(connection);
    }

    /// <summary>
    /// A Vault file whose source has gone is forgotten without a word: no log line, no activity entry, no count and no event,
    /// so nothing about it reaches an administrator without an unlocked Vault mode session.
    /// </summary>
    private async Task RemoveMissingVaultFilesQuietlyAsync(
        IReadOnlyList<MediaAsset> vaultAssets, LibrariesConfiguration libraries, string vaultId, CancellationToken ct)
    {
        var sources = new CleanupSources(libraries, vaultAssets, _importFolders, vaultId);
        HashSet<string>? arrivals = null;
        foreach (var asset in vaultAssets)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(asset.FilePathRoot) || !await sources.AllowsRemovalAsync(asset, ct).ConfigureAwait(false))
            {
                continue;
            }

            // Keep each Vault's arrivals private. A rename must not cost the original row before discovery.
            arrivals ??= await FindArrivalHashesAsync(vaultAssets, libraries, ct, vaultId).ConfigureAwait(false);
            if (arrivals is null)
            {
                return;
            }

            if (arrivals.Contains(asset.ContentHash) || !await StillMissingAsync(asset, sources, ct).ConfigureAwait(false))
            {
                continue;
            }

            await _claimRepo.DeleteByEntityAsync(asset.Id, ct).ConfigureAwait(false);
            await _canonicalRepo.DeleteByEntityAsync(asset.Id, ct).ConfigureAwait(false);
            await _assetRepo.DeleteAsync(asset.Id, ct).ConfigureAwait(false);
            await _reviewRepo.DismissAllByEntityAsync(asset.Id, ct).ConfigureAwait(false);
        }
    }

    // Discovery or a move may have reclaimed the row while the source was being checked.
    private async Task<bool> StillMissingAsync(MediaAsset asset, CleanupSources sources, CancellationToken ct)
    {
        var current = await _assetRepo.FindByIdAsync(asset.Id, ct).ConfigureAwait(false);
        return current is not null && current.Status == AssetStatus.Normal && current.LibraryId == asset.LibraryId &&
            current.FilePathRoot == asset.FilePathRoot && current.ContentHash == asset.ContentHash &&
            (await _missingFileGuard.JudgeAsync(current, ct).ConfigureAwait(false)).State ==
                MediaEngine.Ingestion.Services.AssetFileState.Gone &&
            await sources.AllowsRemovalAsync(current, ct).ConfigureAwait(false);
    }

    // An unmounted share can expose an empty directory, unrelated files or the same names on a
    // different disk. Before cleanup, require a surviving catalogue fingerprint in that source.
    // A source with no survivors (including an intentional last deletion) waits for a later pass.
    // This check is for removal only. Intake can still reconnect a moved file by hash.
    private sealed class CleanupSources(
        LibrariesConfiguration libraries, IEnumerable<MediaAsset> known, IImportFolderService imports, string? vaultId = null)
    {
        private sealed record Survivor(string Path, long Size, DateTime Modified);

        private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        private readonly ILookup<string, (LibraryFolderConfig Library, LibrarySourceConfig Source)> _roots = libraries.Libraries
            .SelectMany(library => library.CataloguedSources.Select(source => (Library: library, Source: source)))
            .ToLookup(entry => NormalizeFolderPath(entry.Source.Path), PathComparer);
        private ILookup<string?, MediaAsset>? _byRoot;
        private readonly Dictionary<string, Survivor?> _checked = new(PathComparer);

        // Include paused sources, which the live intake resolver intentionally skips.
        private string? RootOf(string path)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            while (!string.IsNullOrEmpty(folder) && !_roots.Contains(folder))
            {
                folder = Path.GetDirectoryName(folder);
            }

            return folder;
        }

        public async Task<bool> AllowsRemovalAsync(MediaAsset asset, CancellationToken ct)
        {
            var root = RootOf(asset.FilePathRoot);
            if (string.IsNullOrEmpty(root))
            {
                // An unavailable configuration must not turn library-owned records into loose files.
                return vaultId is null && (string.IsNullOrWhiteSpace(asset.LibraryId) || imports.IsInImportFolder(asset.FilePathRoot));
            }

            var entries = _roots[root];
            if (entries.Count() != 1)
            {
                return false;
            }

            var (library, source) = entries.Single();
            if (!source.ScanEnabled || library.Kind != LibraryKinds.Catalogued || library.IsVault != (vaultId is not null) ||
                (!string.IsNullOrWhiteSpace(asset.LibraryId) && !string.Equals(asset.LibraryId, library.Id, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            try
            {
                if (!_checked.TryGetValue(root, out var survivor))
                {
                    survivor = await FindSurvivorAsync(root, ct).ConfigureAwait(false);
                    _checked[root] = survivor;
                }

                if (survivor is null)
                {
                    return false;
                }

                // A share can disappear while the arrival inventory is running.
                var file = new FileInfo(survivor.Path);
                return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    file.Length == survivor.Size && file.LastWriteTimeUtc == survivor.Modified;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Do not log a potentially private path.
                _checked[root] = null;
                return false;
            }
        }

        private async Task<Survivor?> FindSurvivorAsync(string root, CancellationToken ct)
        {
            if (!IsConfiguredSourceAvailable(root))
            {
                return null;
            }

            // Group only on the first missing file. Limit the extra I/O to one quick fingerprint
            // per affected root per pass. A replaced or unreadable sample defers cleanup too.
            _byRoot ??= known.ToLookup(asset => RootOf(asset.FilePathRoot), PathComparer);
            foreach (var asset in _byRoot[root])
            {
                ct.ThrowIfCancellationRequested();
                var file = new FileInfo(asset.FilePathRoot);
                if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }

                var sample = new Survivor(file.FullName, file.Length, file.LastWriteTimeUtc);
                var hash = await new MediaEngine.Ingestion.AssetHasher().ComputeAsync(file.FullName, ct).ConfigureAwait(false);
                return string.Equals(hash.Hex, asset.ContentHash, StringComparison.OrdinalIgnoreCase) ? sample : null;
            }

            return null;
        }
    }

    internal static bool IsConfiguredSourceAvailable(string sourcePath) =>
        MediaEngine.Ingestion.Services.AssetMissingFileGuard.IsSourceAvailable(sourcePath);

    // ── Pass 1: Empty Folder Pruning ────────────────────────────────────────

    /// <summary>
    /// Walks the Library Root tree bottom-up and deletes any empty directory (no files, no subdirectories).
    /// Skips the library root itself and every configured library folder (<paramref name="libraryRoots"/>,
    /// e.g. Books, Movies, TV), and never looks inside Tuvima's own <c>.data</c> working folder: caches there
    /// (such as <c>.data/variants/hls</c>) are created empty on purpose and other services expect them to stay.
    /// </summary>
    internal static int PruneEmptyFolders(
        string libraryRoot, IReadOnlySet<string> libraryRoots, ILogger logger, CancellationToken ct)
    {
        int cleaned = 0;

        // Bottom-up: process deepest directories first by sorting by depth descending.
        var allDirs = Directory.EnumerateDirectories(libraryRoot)
            .Where(dir => !string.Equals(Path.GetFileName(dir), DataFolderName, StringComparison.OrdinalIgnoreCase))
            .SelectMany(dir => Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories).Prepend(dir))
            .OrderByDescending(d => d.Count(c => c is '\\' or '/'))
            .ToList();

        foreach (var dir in allDirs)
        {
            ct.ThrowIfCancellationRequested();

            // A library's own folder stays even when empty; start-up would only create it again.
            if (libraryRoots.Contains(NormalizeFolderPath(dir)))
            {
                continue;
            }

            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                    cleaned++;
                    logger.LogDebug("Pruned empty folder: {Path}", dir);
                }
            }
            catch (IOException ex)
            {
                logger.LogDebug(ex, "Could not prune folder: {Path}", dir);
            }
        }

        // Individual pass logging removed — the orchestrator logs a single
        // consolidated FolderCleaned entry after all passes complete.

        return cleaned;
    }

    /// <summary>
    /// The folders of every configured library source in <c>config/libraries.json</c> — the same list start-up
    /// creates — so the empty-folder pass protects exactly the library folders that exist today.
    /// </summary>
    internal static IReadOnlySet<string> ConfiguredLibraryRoots(LibrariesConfiguration libraries) =>
        libraries.Libraries
            .SelectMany(library => library.Sources)
            .Select(source => source.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(NormalizeFolderPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string NormalizeFolderPath(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    // ── Pass 2: Orphaned People Cleanup ─────────────────────────────────────

    /// <summary>
    /// Scans canonical .data/assets/people subfolders. Folder names are person IDs;
    /// folders without matching people, or people with no durable graph references,
    /// are deleted. Group members and other relationship-only people are retained.
    /// </summary>
    private async Task<int> CleanOrphanedPeopleAsync(string libraryRoot, CancellationToken ct)
    {
        _ = libraryRoot;
        int cleaned = 0;

        if (!Directory.Exists(_assetPaths.PeopleRoot))
        {
            return 0;
        }

        foreach (var subDir in Directory.GetDirectories(_assetPaths.PeopleRoot))
        {
            ct.ThrowIfCancellationRequested();

            var folderName = Path.GetFileName(subDir);
            if (!Guid.TryParse(folderName, out var personId))
            {
                continue;
            }

            var person = await _personRepo.FindByIdAsync(personId, ct);
            if (person is null)
            {
                SafeDeleteDirectory(subDir);
                cleaned++;
                _logger.LogDebug("Removed orphan person asset folder (no DB record): {Path}", subDir);
                continue;
            }

            var referenceCount = await _personRepo.CountGraphReferencesAsync(person.Id, ct);
            if (referenceCount == 0)
            {
                await _personRepo.DeleteAsync(person.Id, ct);
                SafeDeleteDirectory(subDir);
                cleaned++;
                _logger.LogDebug("Removed orphan person asset folder (no graph references): {Name}", person.Name);
            }
        }

        return cleaned;
    }

    // ── Pass 4: Stale Category-Root Sidecar Cleanup ─────────────────────────

    /// <summary>
    /// Deletes <c>library.xml</c> files found directly inside category root folders
    /// (e.g., <c>{LibraryRoot}/Books/library.xml</c>).
    ///
    /// These stray collection sidecars are created by <c>AutoOrganizeService</c> when a
    /// shallow organization template (such as <c>{Category}/{Author}/{Title}{Ext}</c>)
    /// causes <c>GetDirectoryName(editionFolder)</c> to resolve to the category root
    /// rather than a dedicated collection subfolder.  The guard added to AutoOrganizeService
    /// prevents new strays from being created; this pass cleans up any that exist from
    /// prior runs.
    ///
    /// Only examines direct children of <see cref="LibraryRoot"/> that are non-hidden
    /// directories (i.e., actual category folders).
    /// </summary>
    private int CleanStaleRootSidecars(string libraryRoot)
    {
        int cleaned = 0;

        try
        {
            foreach (var categoryDir in Directory.EnumerateDirectories(libraryRoot))
            {
                var folderName = Path.GetFileName(categoryDir);
                // Skip hidden folders owned by the engine.
                if (string.IsNullOrEmpty(folderName) || folderName.StartsWith(".", StringComparison.Ordinal))
                {
                    continue;
                }

                var staleXml = Path.Combine(categoryDir, "library.xml");
                if (_libraryFolderResolver.ResolveSourceForPath(staleXml) is not null || !File.Exists(staleXml))
                {
                    continue;
                }

                SafeDeleteFile(staleXml);
                cleaned++;
                _logger.LogInformation(
                    "Removed stale category-root sidecar: {Path}", staleXml);
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Error during stale root sidecar cleanup");
        }

        return cleaned;
    }

    // ── Shared Helpers ──────────────────────────────────────────────────────

    private async Task<HashSet<string>?> FindArrivalHashesAsync(
        IReadOnlyList<MediaAsset> known, LibrariesConfiguration configuration, CancellationToken ct, string? vaultId = null)
    {
        var libraries = configuration.Libraries;
        var privateIds = libraries.Where(library => library.IsVault).Select(library => library.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = libraries
            .Where(library => library.Kind == LibraryKinds.Catalogued && (vaultId is null
                ? !library.IsVault
                : library.IsVault && string.Equals(library.Id, vaultId, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(library => library.ScannableSources)
            .Select(source => (source.Path, source.IncludeSubdirectories))
            .ToList();
        if (vaultId is null && _importFolders.GetImportPath() is { Length: > 0 } import)
        {
            sources.Add((import, true));
        }

        var seen = known.Select(asset => Path.GetFullPath(asset.FilePathRoot))
            .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasher = new MediaEngine.Ingestion.AssetHasher();
        try
        {
            foreach (var (root, recursive) in sources)
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = recursive,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };
                foreach (var path in Directory.EnumerateFiles(root, "*", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!seen.Add(Path.GetFullPath(path)) || _importFolders.IsViewSectionPath(path) ||
                        vaultId is null && privateIds.Count > 0 && _libraryFolderResolver.ResolveForPath(path) is { } folder && privateIds.Contains(folder.Id) ||
                        MediaEngine.Ingestion.Pipeline.IngestionScanFilter.IgnoresPath(path))
                    {
                        continue;
                    }

                    if (vaultId is not null && !string.Equals(_libraryFolderResolver.ResolveForPath(path)?.Id, vaultId, StringComparison.OrdinalIgnoreCase))
                    {
                        // Never read a candidate outside this Vault or interpret an incomplete inventory as a deletion.
                        return null;
                    }

                    var before = new FileInfo(path);
                    var size = before.Length;
                    var stamp = before.LastWriteTimeUtc;
                    hashes.Add((await hasher.ComputeAsync(path, ct).ConfigureAwait(false)).Hex);
                    before.Refresh();
                    if (!before.Exists || size != before.Length || stamp != before.LastWriteTimeUtc)
                    {
                        return null;
                    }
                }
            }
            return hashes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The error may name a private path. The caller reports the incomplete inventory.
            return null;
        }
    }

    private void SafeDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Best-effort reconciliation cleanup could not delete file {Path}", path);
        }
    }

    private void TryDeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Best-effort reconciliation cleanup could not delete empty directory {Path}", path);
        }
    }

    private void SafeDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Best-effort reconciliation cleanup could not delete directory {Path}", path);
        }
    }

}

/// <summary>
/// Result of a library reconciliation scan.
/// </summary>
public sealed record ReconciliationResult(
    int TotalScanned,
    int MissingCount,
    long ElapsedMs,
    int DuplicateReadWorksMerged,
    int AudiobookAuthorsAligned);
