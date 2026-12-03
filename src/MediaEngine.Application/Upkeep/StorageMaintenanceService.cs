using System.Text.Json;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Upkeep;

namespace MediaEngine.Application.Upkeep;

public sealed class StorageMaintenanceService : IStorageMaintenanceService
{
    private readonly IDatabaseConnection _db;
    private readonly IConfigurationLoader _configLoader;
    private readonly UISettingsCacheRepository _uiSettingsCache;
    private readonly ISystemActivityRepository _activityRepository;
    private readonly ILogger<StorageMaintenanceService> _logger;

    public StorageMaintenanceService(
        IDatabaseConnection db,
        IConfigurationLoader configLoader,
        UISettingsCacheRepository uiSettingsCache,
        ISystemActivityRepository activityRepository,
        ILogger<StorageMaintenanceService> logger)
    {
        _db = db;
        _configLoader = configLoader;
        _uiSettingsCache = uiSettingsCache;
        _activityRepository = activityRepository;
        _logger = logger;
    }

    public async Task<StorageMaintenanceResult> RunAsync(
        StorageMaintenanceRequest request,
        CancellationToken ct = default)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var settings = _configLoader.LoadMaintenance().StorageMaintenance;
        var searchMaxAgeDays = request.SearchCacheMaxAgeDays ?? settings.SearchCacheMaxAgeDays;
        var imageRetentionDays = request.ImageCacheRetentionDays ?? settings.ImageCacheRetentionDays;
        var claimBatchSize = request.ClaimCompactionBatchSize ?? settings.ClaimCompactionBatchSize;
        var steps = new List<StorageMaintenanceStepResult>();

        await _db.AcquireWriteLockAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow.ToString("O");
            steps.Add(PurgeExpiredCache(
                "Provider response cache",
                conn => StorageMaintenanceRepository.CountExpiredProviderResponses(conn, now),
                conn => StorageMaintenanceRepository.DeleteExpiredProviderResponses(conn, now),
                request.DryRun));

            var searchCutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, searchMaxAgeDays)).ToString("O");
            steps.Add(PurgeExpiredCache(
                "Search result cache",
                conn => StorageMaintenanceRepository.CountStaleSearchResults(conn, searchCutoff),
                conn => StorageMaintenanceRepository.DeleteStaleSearchResults(conn, searchCutoff),
                request.DryRun));

            steps.Add(CleanImageCache(
                Math.Max(1, imageRetentionDays),
                request.DryRun,
                ct));

            steps.Add(CompactDuplicateClaims(
                Math.Max(1, claimBatchSize),
                request.DryRun));
        }
        finally
        {
            _db.ReleaseWriteLock();
        }

        // Runs AFTER the write lock is released: the rebuild goes through
        // ExecuteWriteAsync, which acquires the same non-reentrant
        // write lock itself — calling it inside the locked region above
        // would deadlock.
        steps.Add(await RebuildUiSettingsCacheAsync(request.DryRun, ct).ConfigureAwait(false));

        var result = new StorageMaintenanceResult(
            startedAt,
            DateTimeOffset.UtcNow,
            request.DryRun,
            steps);

        if (!request.DryRun)
        {
            await _activityRepository.LogAsync(new SystemActivityEntry
            {
                ActionType = SystemActionType.AutoPurge,
                EntityType = "Storage",
                Detail = $"Storage maintenance completed; {result.TotalAffectedRows} row/file action(s) applied.",
                ChangesJson = JsonSerializer.Serialize(new
                {
                    dry_run = false,
                    total_affected = result.TotalAffectedRows,
                    steps = result.Steps.Select(step => new
                    {
                        name = step.Name,
                        affected = step.AffectedRows,
                    }),
                }),
            }, ct).ConfigureAwait(false);
        }

        return result;
    }

    private StorageMaintenanceStepResult PurgeExpiredCache(
        string label,
        Func<System.Data.IDbConnection, int> count,
        Action<System.Data.IDbConnection> delete,
        bool dryRun)
    {
        using var conn = _db.CreateConnection();
        var expired = count(conn);
        if (!dryRun && expired > 0)
        {
            delete(conn);
        }

        return new StorageMaintenanceStepResult(
            label,
            expired,
            dryRun ? "expired rows counted" : "expired rows purged");
    }

    private StorageMaintenanceStepResult CleanImageCache(
        int retentionDays,
        bool dryRun,
        CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-retentionDays).ToString("O");
        var rows = StorageMaintenanceRepository.QueryExpiredImageCacheRows(conn, cutoff);

        if (rows.Count == 0)
        {
            return new StorageMaintenanceStepResult("Image cache", 0, "no expired non-user rows");
        }

        var referencedPaths = LoadReferencedImagePaths(conn);
        var safeRoot = ResolveSafeAssetRoot();
        var affected = 0;

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();

            var normalizedPath = NormalizePath(row.FilePath);
            var fileExists = normalizedPath is not null && File.Exists(normalizedPath);
            var referenced = normalizedPath is not null && referencedPaths.Contains(normalizedPath);
            var shouldDelete = !referenced || !fileExists;

            if (!shouldDelete)
            {
                continue;
            }

            affected++;
            if (dryRun)
            {
                continue;
            }

            StorageMaintenanceRepository.DeleteImageCacheRow(conn, row.ContentHash);

            if (fileExists && IsUnderSafeRoot(normalizedPath!, safeRoot))
            {
                try
                {
                    File.Delete(normalizedPath!);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Storage maintenance could not delete cached image {Path}", normalizedPath);
                }
            }
        }

        return new StorageMaintenanceStepResult(
            "Image cache",
            affected,
            dryRun
                ? "expired orphan/missing rows counted"
                : "expired orphan/missing rows purged; safe generated files deleted");
    }

    private StorageMaintenanceStepResult CompactDuplicateClaims(int batchSize, bool dryRun)
    {
        using var conn = _db.CreateConnection();
        var count = CompactDuplicateClaims(conn, batchSize, dryRun);

        return new StorageMaintenanceStepResult(
            "Metadata claim compaction",
            count,
            dryRun ? "exact duplicate non-user-locked claims counted" : "exact duplicate non-user-locked claims compacted");
    }

    /// <summary>
    /// Removes exact duplicate claims left by repeated observations. Only copies from an older observation, or
    /// superseded copies, are removed: every claim of the newest observation stays, even one that repeats a value
    /// inside that observation. Scoring reads one observation's claims in their stored order (the first credit wins a
    /// tie, a name's companion ids follow it), so removing a copy from inside it would let the time this pass happens
    /// to run decide what the Library shows.
    /// </summary>
    internal static int CompactDuplicateClaims(System.Data.IDbConnection conn, int batchSize, bool dryRun)
    {
        var limit = Math.Max(1, batchSize);
        var count = StorageMaintenanceRepository.CountDuplicateClaims(conn, limit);
        if (!dryRun && count > 0)
        {
            StorageMaintenanceRepository.DeleteDuplicateClaims(conn, limit);
        }

        return count;
    }

    private async Task<StorageMaintenanceStepResult> RebuildUiSettingsCacheAsync(bool dryRun, CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        var before = StorageMaintenanceRepository.CountUiSettingsCacheRows(conn);
        if (!dryRun)
        {
            await _uiSettingsCache.RebuildFromFilesAsync(_configLoader, ct).ConfigureAwait(false);
        }

        return new StorageMaintenanceStepResult(
            "UI settings cache",
            before,
            dryRun ? "current cached scopes counted" : "cache rebuilt from config files");
    }

    private HashSet<string> LoadReferencedImagePaths(System.Data.IDbConnection conn)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in StorageMaintenanceRepository.QueryReferencedImagePaths(conn))
        {
            var normalized = NormalizePath(path);
            if (normalized is not null)
            {
                paths.Add(normalized);
            }
        }

        return paths;
    }

    private string? ResolveSafeAssetRoot()
    {
        try
        {
            var libraryRoot = _configLoader.LoadCore().LibraryRoot;
            return string.IsNullOrWhiteSpace(libraryRoot)
                ? null
                : NormalizePath(new AssetPathService(libraryRoot).AssetsRoot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Storage maintenance could not resolve library asset root; cached files will not be deleted");
            return null;
        }
    }

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsUnderSafeRoot(string path, string? safeRoot)
    {
        if (string.IsNullOrWhiteSpace(safeRoot))
        {
            return false;
        }

        var root = Path.GetFullPath(safeRoot);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }

        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
