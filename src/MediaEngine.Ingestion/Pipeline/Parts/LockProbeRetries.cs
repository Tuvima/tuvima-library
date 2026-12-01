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
using Microsoft.Extensions.Options;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Brings a file back to the front of the line when it was locked and could not be read yet.</summary>
public sealed class LockProbeRetries
{
    private readonly IngestionOptions _options;
    private readonly DebounceQueue _debounce;
    private readonly IngestionLifetime _lifetime;
    private readonly IngestionOperations _ops;
    private readonly ILogger<IngestionEngine> _logger;

    public LockProbeRetries(
        IOptions<IngestionOptions> options,
        DebounceQueue debounce,
        IngestionLifetime lifetime,
        IngestionOperations ops,
        ILogger<IngestionEngine> logger)
    {
        _options = options.Value;
        _debounce = debounce;
        _lifetime = lifetime;
        _ops = ops;
        _logger = logger;
    }

    internal TimeSpan ComputeLockProbeRetryDelay(int attempt)
    {
        var baseSeconds = Math.Max(1, _options.LockProbeRetryBaseDelaySeconds);
        var multiplier = Math.Pow(2, Math.Max(0, attempt));
        var seconds = Math.Min(300, baseSeconds * multiplier);
        return TimeSpan.FromSeconds(seconds);
    }

    internal void ScheduleLockProbeRetry(IngestionCandidate candidate, DateTimeOffset nextRetryAt)
    {
        var delay = nextRetryAt - DateTimeOffset.UtcNow;
        if (delay < TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
        }

        _lifetime.TrackBackgroundTask(RunLockProbeRetryAsync(candidate, delay, _lifetime.Token), "delayed lock-probe retry");
    }

    internal async Task RunLockProbeRetryAsync(
        IngestionCandidate candidate,
        TimeSpan delay,
        CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            if (!File.Exists(candidate.Path))
            {
                await _ops.CloseVanishedFileOperationAsync(candidate, ct).ConfigureAwait(false);
                return;
            }

            _debounce.Enqueue(new FileEvent
            {
                Path = candidate.Path,
                OldPath = candidate.OldPath,
                EventType = candidate.EventType == FileEventType.Deleted
                    ? FileEventType.Created
                    : candidate.EventType,
                OccurredAt = DateTimeOffset.UtcNow,
                Intake = candidate.Intake,
            });
        }
        catch (ObjectDisposedException)
        {
            // The engine is stopping.
        }
        catch (InvalidOperationException)
        {
            // The debounce queue is stopping.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The engine is stopping.
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Delayed lock-probe retry failed for {Path}", candidate.Path);
        }
    }
}
