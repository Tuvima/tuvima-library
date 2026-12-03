using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Upkeep;

/// <summary>
/// Hands back interrupted work in the shared media-operations list: everything a worker held when the Engine stopped, once at
/// start-up, then (while the Engine runs) any task whose worker died after claiming it, every <see cref="RescueInterval"/>.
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
        TimeSpan heartbeatGrace)
    {
        _operations = operations;
        _logger = logger;
        _rescueInterval = rescueInterval;
        _heartbeatGrace = heartbeatGrace;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var reclaimed = await _operations.ReclaimStuckAsync(TimeSpan.FromMinutes(2), stoppingToken);
            if (reclaimed > 0)
            {
                _logger.LogInformation("Recovered {Count} interrupted media operations after restart.", reclaimed);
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
