using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// Queues a refresh for every source whose scheduled time has come (spec live-tv-and-dvr D11: refresh runs on a schedule the person sets). It
/// only queues; <see cref="LiveTvRefreshOperationWorker"/> does the work from the shared task list, so a restart loses nothing.
/// </summary>
internal sealed class LiveTvRefreshScheduler(
    LiveTvSourceRepository sources,
    LiveTvRefreshQueue queue,
    IConfigurationLoader configuration,
    TimeProvider clock,
    ILogger<LiveTvRefreshScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await QueueDueAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(configuration.LoadLiveTv().SchedulerTickSeconds, 5, 3600)), clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The Live TV refresh scheduler failed; it will look again.");
                await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Queues what is due now and pushes each source's next time on, so a slow refresh is never queued twice. Returns how many were queued.</summary>
    internal async Task<int> QueueDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var queued = 0;
        foreach (var source in await sources.ListDueAsync(now, ct).ConfigureAwait(false))
        {
            var (_, already) = await queue.QueueAsync(source.Id, ct).ConfigureAwait(false);
            await sources.SetNextRefreshAsync(source.Id, now.AddMinutes(source.RefreshIntervalMinutes), ct).ConfigureAwait(false);
            if (!already)
            {
                queued++;
            }
        }

        return queued;
    }
}
