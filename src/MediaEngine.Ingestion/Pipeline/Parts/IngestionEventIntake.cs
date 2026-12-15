using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Takes in what the file watcher reports: it collects short bursts, then settles each file independently.</summary>
public sealed class IngestionEventIntake
{
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly IItemExtrasScanner _extrasScanner;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionEngine> _logger;
    private readonly DebounceQueue _debounce;
    private readonly IngestionScanFilter _filter;
    private readonly IngestionOperations _ops;
    private readonly IngestionFileMaintenance _fileMaintenance;
    private readonly IngestionIntakeState _state;
    private readonly IngestionLifetime _lifetime;
    private readonly ILibraryFolderResolver _libraryFolderResolver;

    public IngestionEventIntake(
        IItemExtrasScanner extrasScanner,
        IOptions<IngestionOptions> options,
        ILogger<IngestionEngine> logger,
        DebounceQueue debounce,
        IngestionScanFilter filter,
        IngestionOperations ops,
        IngestionFileMaintenance fileMaintenance,
        IngestionIntakeState state,
        IngestionLifetime lifetime,
        ILibraryFolderResolver libraryFolderResolver)
    {
        _extrasScanner = extrasScanner;
        _options = options.Value;
        _logger = logger;
        _debounce = debounce;
        _filter = filter;
        _ops = ops;
        _fileMaintenance = fileMaintenance;
        _state = state;
        _lifetime = lifetime;
        _libraryFolderResolver = libraryFolderResolver;
    }

    /// <summary>
    /// Adds an FSW/poll-sourced file event to the collection buffer.
    /// The first event sets the flush deadline. Per-path settling still protects active copies.
    /// </summary>
    internal bool BufferFswEvent(FileEvent evt)
    {
        var extension = Path.GetExtension(evt.Path);
        if (string.IsNullOrWhiteSpace(extension) || _filter.ShouldIgnoreScanFile(evt.Path))
        {
            // A picture or a text file is never ingested, but one that appears in or leaves a title's folder changes its Extras.
            if (!string.IsNullOrWhiteSpace(extension))
            {
                _extrasScanner.NoteFile(evt.Path);
            }

            return false;
        }

        var normalizedPath = Path.GetFullPath(evt.Path);
        if (Directory.Exists(normalizedPath))
        {
            return false;
        }

        if (evt.EventType != FileEventType.Deleted
            && !File.Exists(normalizedPath))
        {
            return false;
        }

        var normalizedEvent = new FileEvent
        {
            Path = normalizedPath,
            OldPath = evt.OldPath,
            EventType = evt.EventType,
            OccurredAt = evt.OccurredAt,
            Intake = evt.Intake,
        };

        if (!_state.TryTrackQueuedPath(normalizedPath))
        {
            return false;
        }

        lock (_state.FswBufferLock)
        {
            _state.FswBuffer.Add(normalizedEvent);

            _state.FswFlushTimer ??= new Timer(
                static state => ((IngestionEventIntake)state!).QueueFswBufferFlush(),
                this,
                _options.FswQuietPeriod,
                Timeout.InfiniteTimeSpan);

            return true;
        }
    }

    /// <summary>
    /// Called when the collection interval expires. Flushes every buffered event into the
    /// debounce queue for processing.
    /// </summary>
    internal void QueueFswBufferFlush()
    {
        if (!_lifetime.Token.IsCancellationRequested)
        {
            _lifetime.TrackBackgroundTask(
                FlushFswBufferAsync(_lifetime.Token),
                "file-watcher buffer flush");
        }
    }

    internal async Task FlushFswBufferAsync(CancellationToken ct = default)
    {
        await _flushGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await FlushFswBufferCoreAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Watcher flush interrupted. Pending events will be retried.");
        }
        finally
        {
            _flushGate.Release();
        }
    }

    internal async Task FlushFswBufferCoreAsync(CancellationToken ct = default)
    {
        List<FileEvent> snapshot;
        lock (_state.FswBufferLock)
        {
            if (_state.FswBuffer.Count == 0)
            {
                return;
            }

            snapshot = [.. _state.FswBuffer];
            _state.FswBuffer.Clear();
            _state.FswFlushTimer?.Dispose();
            _state.FswFlushTimer = null;
        }

        var pending = snapshot.ToHashSet();
        try
        {
            await DispatchAsync(snapshot, pending, ct).ConfigureAwait(false);
        }
        catch
        {
            foreach (var entry in pending)
            {
                _state.SetAsidePath(entry.Path);
                if (!_lifetime.IsStopping)
                {
                    BufferFswEvent(entry);
                }
            }
            throw;
        }
    }

    private async Task DispatchAsync(List<FileEvent> snapshot, HashSet<FileEvent> pending, CancellationToken ct)
    {
        var movingPaths = await _fileMaintenance.LoadMovePathsAsync(ct).ConfigureAwait(false);
        foreach (var evt in snapshot)
        {
            var normalizedPath = Path.GetFullPath(evt.Path);
            var extension = Path.GetExtension(normalizedPath);
            if (string.IsNullOrWhiteSpace(extension) || _filter.ShouldIgnoreScanFile(normalizedPath))
            {
                pending.Remove(evt);
                _state.ReleaseActivePath(evt.Path);
                continue;
            }

            // The old or new place of a file Library is moving: the move lane owns it, so it is neither missing nor new.
            if (movingPaths.Contains(normalizedPath)
                || (!string.IsNullOrWhiteSpace(evt.OldPath) && movingPaths.Contains(Path.GetFullPath(evt.OldPath))))
            {
                pending.Remove(evt);
                _state.ReleaseActivePath(evt.Path);
                continue;
            }

            if (evt.EventType != FileEventType.Deleted
                && !File.Exists(normalizedPath))
            {
                pending.Remove(evt);
                _state.SetAsidePath(evt.Path);
                continue;
            }

            // The folder watcher reports a file put back or changed in a source folder; one that was deleted from the library stays out.
            if (evt.EventType != FileEventType.Deleted
                && await _filter.IsExcludedAsync(normalizedPath, ct).ConfigureAwait(false))
            {
                pending.Remove(evt);
                _state.ReleaseActivePath(evt.Path);
                continue;
            }

            // A file added while no source can identify it is left until a later sweep finds a source working.
            if (evt.EventType != FileEventType.Deleted && _filter.IsHeld(normalizedPath))
            {
                pending.Remove(evt);
                _state.SetAsidePath(evt.Path);
                continue;
            }

            var decision = await _ops.DecideIntakeAsync(evt.Path, ct).ConfigureAwait(false);
            if (decision.Action == IntakeAction.Skip)
            {
                pending.Remove(evt);
                _state.ReleaseActivePath(evt.Path);
                continue;
            }

            if (decision.Action == IntakeAction.Resume && decision.Operation is { } tracked)
            {
                await _ops.RequeueTrackedIngestionOperationAsync(tracked, ct).ConfigureAwait(false);
            }

            // The job is opened before the file goes to the debounce queue, so a file that vanishes while it settles
            // always finds its job there to close.
            await _ops.EnsureIngestionOperationAsync(evt, MediaOperationStage.Discovered, ct).ConfigureAwait(false);
            await _debounce.EnqueueBoundedAsync(evt, ct).ConfigureAwait(false);
            pending.Remove(evt);
        }
    }

    /// <summary>
    /// When a file's content hash is already in the database but the file is
    /// still sitting in the Watch Folder (not auto-organized on first ingest),
    /// attempt to organize it using the canonical values that may have been
    /// enriched by external providers since the initial scan.
    /// </summary>
    internal void OnFileDetected(object? sender, FileEvent evt)
    {
        if (!_lifetime.Token.IsCancellationRequested)
        {
            BufferFswEvent(evt);
        }
    }

    /// <summary>Puts a file handed to the engine directly (an upload, a restore) in the queue for the pipeline.</summary>
    public Task EnqueueIntakeAsync(IntakeFileRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        if (!IntakeSourceKinds.IsValid(request.SourceKind))
        {
            throw new ArgumentOutOfRangeException(
                nameof(request), request.SourceKind, "Unsupported intake source kind.");
        }

        var fullPath = Path.GetFullPath(request.Path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The intake file does not exist.", fullPath);
        }

        var destination = string.IsNullOrWhiteSpace(request.DestinationLibraryId)
            ? null
            : _libraryFolderResolver.ResolveById(request.DestinationLibraryId);
        if (!string.IsNullOrWhiteSpace(request.DestinationLibraryId) && destination is null)
        {
            throw new InvalidOperationException(
                $"Direct intake destination library '{request.DestinationLibraryId}' is not configured.");
        }

        if (destination is not null
            && (string.Equals(destination.Kind, LibraryKinds.Personal, StringComparison.OrdinalIgnoreCase)
                || string.Equals(destination.Area, LibraryAreas.View, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Personal View library '{destination.Name}' must use the local-asset intake path; "
                + "catalogue ingestion is not permitted for this destination.");
        }

        _debounce.Enqueue(new FileEvent
        {
            Path = fullPath,
            EventType = FileEventType.Created,
            OccurredAt = DateTimeOffset.UtcNow,
            Intake = new IntakeContext
            {
                SourceKind = request.SourceKind,
                SourceId = request.SourceId,
                DestinationLibraryId = request.DestinationLibraryId,
                ActorProfileId = request.ActorProfileId,
            },
        });

        return Task.CompletedTask;
    }

    /// <summary>The watcher is paused: flush what is buffered, then forget everything seen so files written after a wipe are not dropped.</summary>
    internal async Task PauseAsync(CancellationToken ct)
    {
        try
        {
            await FlushFswBufferAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Pending FSW buffer flush failed while pausing watcher - continuing");
        }

        _state.ForgetEverything();
    }

    /// <summary>The watcher resumes: files seen before the wipe may come in again.</summary>
    internal void ForgetSeenPaths() => _state.ForgetSeenPaths();

    /// <summary>Stops the flush timer when the engine is disposed.</summary>
    internal void StopTimer() => _state.DisposeFlushTimer();
}
