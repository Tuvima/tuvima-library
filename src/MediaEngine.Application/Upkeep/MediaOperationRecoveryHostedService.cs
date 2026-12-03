using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Upkeep;

/// <summary>
/// Hands back interrupted work in the shared media-operations list: everything a worker held when the Engine stopped, once at
/// start-up (whatever the age of its last heartbeat, since only one Engine runs and nothing of this one has claimed work yet), then (while the Engine runs) any task whose worker died after claiming it, every <see cref="RescueInterval"/>.
/// </summary>
public sealed class MediaOperationRecoveryHostedService : BackgroundService
{
    /// <summary>How often the running Engine looks for tasks whose worker died.</summary>
    internal static readonly TimeSpan RescueInterval = TimeSpan.FromMinutes(3);

    /// <summary>
    /// A task whose lease has run out is only handed back once its worker has also stopped reporting for this long, so work
    /// that is still going (and keeps reporting progress) is never taken from its worker.
    /// </summary>
    internal static readonly TimeSpan HeartbeatGrace = TimeSpan.FromMinutes(2);

    private readonly IMediaOperationRepository _operations;
    private readonly ILogger<MediaOperationRecoveryHostedService> _logger;
    private readonly TimeSpan _rescueInterval;
    private readonly TimeSpan _heartbeatGrace;
    private readonly DateTimeOffset _engineStartedAt;

    public MediaOperationRecoveryHostedService(
        IMediaOperationRepository operations,
        ILogger<MediaOperationRecoveryHostedService> logger)
        : this(operations, logger, RescueInterval, HeartbeatGrace)
    {
    }

    /// <summary>For tests only: the same service with short times, so a lapsed lease can be seen being rescued.</summary>
    internal MediaOperationRecoveryHostedService(
        IMediaOperationRepository operations,
        ILogger<MediaOperationRecoveryHostedService> logger,
        TimeSpan rescueInterval,
        TimeSpan heartbeatGrace,
        DateTimeOffset? engineStartedAt = null)
    {
        _operations = operations;
        _logger = logger;
        _rescueInterval = rescueInterval;
        _heartbeatGrace = heartbeatGrace;
        // Created while the host builds its list of hosted services, before any of them (so any worker) has started: work claimed
        // or updated before this moment was left by the Engine that stopped. (The process start time is not used: it is only as
        // exact as the operating system's boot clock, which drifts by seconds on some systems.)
        _engineStartedAt = engineStartedAt ?? DateTimeOffset.UtcNow;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Everything still claimed or running from before this process started belongs to the Engine that stopped, however
            // fresh its heartbeat; a worker that already claimed work in this process is not touched.
            var reclaimed = await _operations.ReclaimOrphanedByEarlierEngineAsync(_engineStartedAt, stoppingToken);
            if (reclaimed > 0)
            {
                _logger.LogInformation("Recovered {Count} interrupted media operations after restart.", reclaimed);
            }

            // A Wikidata bridge task is not claimed again by any worker, so one whose identity job has moved on is closed here.
            var closed = await _operations.CloseBridgeOperationsOfFinishedJobsAsync(stoppingToken);
            if (closed > 0)
            {
                _logger.LogInformation("Closed {Count} interrupted Wikidata bridge tasks whose identity job had already finished.", closed);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Media operation recovery failed during startup.");
        }

        using var timer = new PeriodicTimer(_rescueInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RescueLapsedAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }

    private async Task RescueLapsedAsync(CancellationToken ct)
    {
        try
        {
            var reclaimed = await _operations.ReclaimLapsedLeasesAsync(_heartbeatGrace, ct);
            if (reclaimed > 0)
            {
                _logger.LogInformation("Handed back {Count} media operations whose worker stopped reporting.", reclaimed);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Media operation rescue failed; it will try again at the next interval.");
        }
    }
}
