using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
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

/// <summary>What the engine has noticed and is working on: the buffered watcher events, the paths in flight and the file fingerprints it has seen.</summary>
public sealed class IngestionIntakeState
{
    // Collect-then-process: accumulate FSW/poll events, flush them after the quiet period.
    private readonly List<FileEvent> _fswBuffer = [];
    private readonly HashSet<string> _activePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PollFingerprint> _queuedFingerprints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PollFingerprint> _pollFingerprints = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _fswBufferLock = new();
    private Timer? _fswFlushTimer;
    private readonly ILogger<IngestionEngine> _logger;

    public IngestionIntakeState(
        ILogger<IngestionEngine> logger)
    {
        _logger = logger;
    }

    internal bool TryTrackQueuedPath(string path)
    {
        var normalizedPath = Path.GetFullPath(path);
        var fingerprint = GetPollFingerprint(normalizedPath);

        lock (_fswBufferLock)
        {
            if (_activePaths.Contains(normalizedPath))
            {
                return false;
            }

            if (_queuedFingerprints.TryGetValue(normalizedPath, out var priorFingerprint)
                && priorFingerprint == fingerprint)
            {
                return false;
            }

            _activePaths.Add(normalizedPath);
            _queuedFingerprints[normalizedPath] = fingerprint;
            return true;
        }
    }

    /// <summary>
    /// A file set aside for now (no source can identify it yet, or it could not be read for a moment) must be offered again
    /// later, so the remembered "already offered at this size and time" mark goes too (spec D7).
    /// </summary>
    internal void SetAsidePath(string path)
    {
        ReleaseActivePath(path);
        try
        {
            var normalizedPath = Path.GetFullPath(path);
            lock (_fswBufferLock)
            {
                _queuedFingerprints.Remove(normalizedPath);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _logger.LogDebug(ex, "Could not forget the offered mark for {Path}", path);
        }
    }

    internal void ReleaseActivePath(string path)
    {
        try
        {
            var normalizedPath = Path.GetFullPath(path);
            lock (_fswBufferLock)
            {
                _activePaths.Remove(normalizedPath);
            }
        }
        catch
        {
            // Bad paths are already handled by the ingestion pipeline.
        }
    }

    internal static PollFingerprint GetPollFingerprint(string filePath)
    {
        var info = new FileInfo(filePath);
        return new PollFingerprint(
            info.Exists ? info.Length : 0,
            info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue);
    }

    internal bool TryGetPollFingerprint(string path, out PollFingerprint fingerprint)
    {
        lock (_fswBufferLock)
        {
            return _pollFingerprints.TryGetValue(path, out fingerprint);
        }
    }

    internal void TrackPollFingerprint(string path, PollFingerprint fingerprint)
    {
        lock (_fswBufferLock)
        {
            _pollFingerprints[path] = fingerprint;
        }
    }

    internal void PrunePollFingerprints(IReadOnlySet<string> existingPaths)
    {
        lock (_fswBufferLock)
        {
            foreach (var path in _pollFingerprints.Keys.ToList())
            {
                if (!existingPaths.Contains(path) && !File.Exists(path))
                {
                    _pollFingerprints.Remove(path);
                }
            }
        }
    }

    /// <summary>Drops the polling fallback's remembered file states for a folder that is no longer watched.</summary>
    internal void ForgetPollFingerprintsUnder(string folder)
    {
        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        lock (_fswBufferLock)
        {
            foreach (var path in _pollFingerprints.Keys.ToList())
            {
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    _pollFingerprints.Remove(path);
                }
            }
        }
    }

    internal List<FileEvent> FswBuffer => _fswBuffer;

    internal HashSet<string> ActivePaths => _activePaths;

    internal Dictionary<string, PollFingerprint> QueuedFingerprints => _queuedFingerprints;

    internal Dictionary<string, PollFingerprint> PollFingerprints => _pollFingerprints;

    internal object FswBufferLock => _fswBufferLock;

    internal Timer? FswFlushTimer
    {
        get => _fswFlushTimer;
        set => _fswFlushTimer = value;
    }

    /// <summary>The watcher is paused: forget the buffered events and everything seen, so files written after a wipe are not dropped as duplicates.</summary>
    internal void ForgetEverything()
    {
        lock (_fswBufferLock)
        {
            _fswFlushTimer?.Dispose();
            _fswFlushTimer = null;
            _fswBuffer.Clear();
            _activePaths.Clear();
            _queuedFingerprints.Clear();
            _pollFingerprints.Clear();
        }
    }

    /// <summary>The watcher resumes: clear the dedup state so files seen before the wipe can be enqueued again.</summary>
    internal void ForgetSeenPaths()
    {
        lock (_fswBufferLock)
        {
            _activePaths.Clear();
            _queuedFingerprints.Clear();
            _pollFingerprints.Clear();
        }
    }

    /// <summary>Stops the flush timer when the engine is disposed.</summary>
    internal void DisposeFlushTimer()
    {
        lock (_fswBufferLock)
        {
            _fswFlushTimer?.Dispose();
            _fswFlushTimer = null;
        }
    }
}

internal readonly record struct PollFingerprint(long Length, DateTime LastWriteUtc);
