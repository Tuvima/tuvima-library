using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Looks after live streams while the Engine runs (spec live-tv-and-dvr WP3): removes the pieces of streams from an earlier run when it starts, ends
/// streams nobody has asked about for the idle time so a paused viewer does not hold a tuner forever, and ends every stream when the Engine stops.
/// </summary>
public sealed class LiveStreamReaper(LiveStreamService streams, IConfigurationLoader configuration, TimeProvider clock, ILogger<LiveStreamReaper> logger) : BackgroundService
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        streams.RemoveLeftovers();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(configuration.LoadLiveTv().SchedulerTickSeconds, 5, 300)), clock, stoppingToken).ConfigureAwait(false);
                await streams.EndIdleAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Looking after live streams failed; it will look again.");
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await streams.EndAllAsync().ConfigureAwait(false);
    }
}
