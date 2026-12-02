using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Runs the recording engine's tick on a timer for as long as the Engine runs (spec live-tv-and-dvr WP4). The recordings themselves are durable rows,
/// so nothing depends on a screen being open. On a stop the running recordings are left marked as recording, so the next start can pick them up.
/// </summary>
public sealed class LiveTvRecordingScheduler(
    LiveTvRecordingEngine engine, IConfigurationLoader configuration, TimeProvider clock, ILogger<LiveTvRecordingScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await engine.TickAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(configuration.LoadLiveTv().RecordingTickSeconds, 1, 300)), clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The recording scheduler failed; it will look again.");
                await Task.Delay(TimeSpan.FromSeconds(15), clock, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await engine.StopForShutdownAsync().ConfigureAwait(false);
    }
}
