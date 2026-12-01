using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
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

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>The folders the engine watches: what the saved library settings ask for, which of them are being watched now, and how the watchers are brought in line.</summary>
public sealed class WatchedFolderSet
{
    /// <summary>What the engine wants watched for one folder.</summary>
    private readonly record struct WatchFolderSpec(bool IncludeSubdirectories, bool MayCreateIfMissing);

    // One rebuild at a time: the folders the engine currently watches, keyed by full path, with their sub-folder setting.
    // Every start/stop (including the late import-folder watch) happens under this lock, so rapid saves cannot race.
    private readonly object _watchedFoldersLock = new();
    private readonly Dictionary<string, bool> _watchedFolders = new(StringComparer.OrdinalIgnoreCase);
    private IDisposable? _folderChangeSubscription; // swapped with Interlocked only

    // The folder list and import folder the engine watches and scans. Starts as the same object as _options and is replaced
    // (never mutated) when the libraries configuration is saved; every other setting stays as read at startup.
    private volatile IngestionOptions _folderOptions;
    private Func<IReadOnlyList<IngestionScanTarget>, CancellationToken, Task>? _scanNewFolders;
    private readonly IFileWatcher _watcher;
    private readonly IImportFolderService _importFolders;
    private readonly IOptionsMonitor<IngestionOptions> _optionsMonitor;
    private readonly IngestionOptions _options;
    private readonly IngestionIntakeState _state;
    private readonly IngestionLifetime _lifetime;
    private readonly ILogger<IngestionEngine> _logger;

    public WatchedFolderSet(
        IFileWatcher watcher,
        IImportFolderService importFolders,
        IOptionsMonitor<IngestionOptions> optionsMonitor,
        IOptions<IngestionOptions> options,
        IngestionIntakeState state,
        IngestionLifetime lifetime,
        ILogger<IngestionEngine> logger)
    {
        _watcher = watcher;
        _importFolders = importFolders;
        _optionsMonitor = optionsMonitor;
        _options = options.Value;
        _state = state;
        _lifetime = lifetime;
        _logger = logger;
        _folderOptions = _options;
    }

    internal void SubscribeToFolderChanges(Func<IReadOnlyList<IngestionScanTarget>, CancellationToken, Task> scanNewFolders)
    {
        _scanNewFolders = scanNewFolders;
        if (_lifetime.IsStopping)
        {
            return;
        }

        // Subscribe first, then read the current value: a save made before this point (for example while the engine waited
        // for first-run setup to finish) is picked up here, and one made after it arrives through the listener.
        var subscription = _optionsMonitor.OnChange(OnLibraryOptionsChanged);
        if (Interlocked.CompareExchange(ref _folderChangeSubscription, subscription, null) is not null)
        {
            subscription?.Dispose();
            return;
        }

        if (_lifetime.IsStopping)
        {
            UnsubscribeFromFolderChanges();
            return;
        }

        try
        {
            _folderOptions = _optionsMonitor.CurrentValue;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OptionsValidationException)
        {
            // The saved folder settings cannot be turned into options (for example two folders overlap): keep the folders the
            // engine started with until a valid save arrives.
            _logger.LogWarning(ex,
                "The saved library folders could not be read - the watched folders stay as they were until the next valid save");
        }
    }

    /// <summary>Lock-free on purpose: a rebuild may be inside a slow file-system call and shutdown must never wait for it.</summary>
    internal void UnsubscribeFromFolderChanges()
        => Interlocked.Exchange(ref _folderChangeSubscription, null)?.Dispose();

    /// <summary>Runs on the thread that saved the settings: swap in the new options and hand the real work to an owned task.</summary>
    internal void OnLibraryOptionsChanged(IngestionOptions updated, string? name)
    {
        if (_lifetime.IsStopping)
        {
            return;
        }

        _folderOptions = updated;
        _lifetime.TrackBackgroundTask(ApplyChangedFoldersAsync(), "library folder change");
    }

    internal async Task ApplyChangedFoldersAsync()
    {
        try
        {
            // Leave the thread that saved the settings straight away; the rebuild runs on the thread pool.
            await Task.Yield();

            var newlyWatched = ReconcileWatchedFolders(startup: false);
            if (newlyWatched.Count > 0 && !_lifetime.IsStopping)
            {
                // Same known-path pre-filter as the startup scan, so files already ingested are not queued again.
                await _scanNewFolders!(newlyWatched, _lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsStopping)
        {
            // The engine is stopping; the rest of the change is not needed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Applying the changed library folders failed - the watched folders stay as they were until the next change");
        }
    }

    /// <summary>
    /// Brings the watchers in line with the folders the current options ask for: stops removed folders, restarts folders
    /// whose sub-folder setting changed, starts new ones. Returns the folders that were just started, which need an
    /// initial scan. Safe to call repeatedly and from several threads; a call that finds nothing to change does nothing.
    /// </summary>
    internal IReadOnlyList<IngestionScanTarget> ReconcileWatchedFolders(bool startup)
    {
        var started = new List<IngestionScanTarget>();

        lock (_watchedFoldersLock)
        {
            if (_lifetime.IsStopping)
            {
                return started;
            }

            var desired = BuildDesiredWatchFolders();

            foreach (var (path, includeSubdirectories) in _watchedFolders.ToList())
            {
                if (desired.TryGetValue(path, out var spec) && spec.IncludeSubdirectories == includeSubdirectories)
                {
                    continue;
                }

                StopWatching(path, forgetPollState: !desired.ContainsKey(path));
            }

            foreach (var (path, spec) in desired)
            {
                if (_watchedFolders.ContainsKey(path))
                {
                    continue;
                }

                if (TryStartWatching(path, spec.IncludeSubdirectories, spec.MayCreateIfMissing)
                    && Directory.Exists(path))
                {
                    started.Add(new IngestionScanTarget(path, spec.IncludeSubdirectories));
                }
            }

            if (startup)
            {
                if (desired.Count == 0)
                {
                    _logger.LogInformation(
                        "IngestionEngine: No WatchDirectory configured. " +
                        "Set a Watch Folder in Settings to begin file ingestion.");
                }

                // Mark the watcher as "running" so that a folder added later is watched immediately.
                // Safe to call with zero directories — Start() is a no-op on an empty list.
                _watcher.Start();
            }
        }

        return started;
    }

    private Dictionary<string, WatchFolderSpec> BuildDesiredWatchFolders()
    {
        var desired = new Dictionary<string, WatchFolderSpec>(StringComparer.OrdinalIgnoreCase);
        var folderOptions = _folderOptions;
        var importPath = _importFolders.GetImportPath() ?? folderOptions.ImportFolderPath;

        foreach (var target in GetConfiguredScanTargets(folderOptions))
        {
            string path;
            try
            {
                path = ScanFileRules.NormalizeDirectoryPath(target.Path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                _logger.LogWarning(ex, "Ignoring a library folder whose path is not valid: {Path}", target.Path);
                continue;
            }

            // Only a Tuvima-managed writable folder (or the Import folder) may be created when it is missing; a read-only
            // or as-is folder that is not there (an offline drive, a mistyped path) is left alone and not watched.
            var mayCreate = IsSamePath(path, importPath)
                || folderOptions.LibraryFolders.Any(library => library.Sources.Any(source =>
                    source.AllowsFileMutation && IsSamePath(path, source.Path)));

            desired[path] = new WatchFolderSpec(target.IncludeSubdirectories, mayCreate);
        }

        return desired;
    }

    internal static bool IsSamePath(string normalizedPath, string? other)
    {
        if (string.IsNullOrWhiteSpace(other))
        {
            return false;
        }

        try
        {
            return string.Equals(normalizedPath, ScanFileRules.NormalizeDirectoryPath(other), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // A path that cannot be normalised cannot be the same folder; the caller already skips invalid targets.
            _ = ex;
            return false;
        }
    }

    /// <summary>Starts watching one folder. Must be called under <see cref="_watchedFoldersLock"/>.</summary>
    internal bool TryStartWatching(string path, bool includeSubdirectories, bool mayCreateIfMissing)
    {
        try
        {
            // A watcher for this folder that this code did not start: keep it when it already matches, otherwise start it again.
            var existing = _watcher.GetIncludeSubdirectories(path);
            if (existing is not null)
            {
                if (existing == includeSubdirectories)
                {
                    _watchedFolders[path] = existing.Value;
                    return false;
                }

                _watcher.RemoveDirectory(path);
            }

            if (!mayCreateIfMissing && !Directory.Exists(path))
            {
                _logger.LogWarning(
                    "IngestionEngine: Watch directory does not exist: {Path}. " +
                    "Check the drive is connected or update the path in Settings.",
                    path);
                return false;
            }

            _watcher.AddDirectory(path, includeSubdirectories);
            _watchedFolders[path] = includeSubdirectories;
            _logger.LogInformation(
                "Watching: {Path} (recursive={Recursive})",
                path,
                includeSubdirectories);
            return true;
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning(
                ex,
                "IngestionEngine: Watch directory does not exist or cannot be watched: {Path}. " +
                "Create the directory or update the path in Settings.",
                path);
            return false;
        }
        catch (ObjectDisposedException ex)
        {
            // The watcher was disposed while the engine is shutting down; there is nothing left to start.
            _logger.LogDebug(ex, "File watcher already disposed; not watching {Path}", path);
            return false;
        }
    }

    /// <summary>Stops watching one folder. Must be called under <see cref="_watchedFoldersLock"/>.</summary>
    internal void StopWatching(string path, bool forgetPollState)
    {
        try
        {
            _watcher.RemoveDirectory(path);
        }
        catch (ObjectDisposedException ex)
        {
            // The watcher was disposed while the engine is shutting down; the folder is already unwatched.
            _logger.LogDebug(ex, "File watcher already disposed; {Path} is already unwatched", path);
        }

        _watchedFolders.Remove(path);
        _logger.LogInformation("Stopped watching: {Path}", path);

        if (forgetPollState)
        {
            _state.ForgetPollFingerprintsUnder(path);
        }
    }

    internal IReadOnlyList<IngestionScanTarget> GetConfiguredScanTargets(IngestionOptions? folderOptions = null) =>
        (folderOptions ?? _folderOptions).LibraryFolders
            .Where(library => string.Equals(library.Kind, LibraryKinds.Catalogued, StringComparison.OrdinalIgnoreCase))
            // A folder that was merged into another one is no longer scanned: its files are catalogued as the copies in the target.
            .SelectMany(library => library.Sources.Where(source => !source.IsMergedAway && source.ScanEnabled).Select(source =>
                new IngestionScanTarget(source.Path, source.IncludeSubdirectories)))
            .Concat(GetImportScanTargets(folderOptions))
            .Where(target => !string.IsNullOrWhiteSpace(target.Path))
            .GroupBy(target => target.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => new IngestionScanTarget(
                group.Key,
                group.Any(target => target.IncludeSubdirectories)))
            .ToList();

    /// <summary>The import folder as configured now (so one set after startup is included), or nothing when none is set.</summary>
    internal IEnumerable<IngestionScanTarget> GetImportScanTargets(IngestionOptions? folderOptions = null)
    {
        var path = _importFolders.GetImportPath() ?? (folderOptions ?? _folderOptions).ImportFolderPath;
        return string.IsNullOrWhiteSpace(path) ? [] : [new IngestionScanTarget(path)];
    }

    internal void EnsureImportFolderWatched(string importPath)
    {
        try
        {
            var normalized = ScanFileRules.NormalizeDirectoryPath(importPath);
            lock (_watchedFoldersLock)
            {
                // Watched already (by startup or a folder-settings change): nothing to do. Otherwise start it with the
                // same tracking as every other folder, so a later settings change stops or keeps it correctly.
                if (!_watchedFolders.ContainsKey(normalized))
                {
                    TryStartWatching(normalized, includeSubdirectories: true, mayCreateIfMissing: true);
                }
            }
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not start watching the import folder {Path}", importPath);
        }
    }

    internal string? ResolveContainingWatchDirectory(string filePath)
    {
        var normalizedFile = Path.GetFullPath(filePath).Replace('\\', '/').TrimEnd('/');

        return _folderOptions.EffectiveWatchDirectories
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .OrderByDescending(path => path.Length)
            .FirstOrDefault(path =>
            {
                var normalizedRoot = Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
                return normalizedFile.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                    || normalizedFile.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase);
            });
    }
}
