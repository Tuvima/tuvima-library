using Microsoft.Extensions.Hosting;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// About once a second: ends waits that ran their 10 seconds and lets go of members not heard from for 30 seconds, so a closed app or a lost
/// connection never holds a room open. It holds no state of its own.
/// </summary>
public sealed class WatchTogetherSweepWorker(
    IWatchTogetherSessionService sessions,
    ILogger<WatchTogetherSweepWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    sessions.Sweep();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "A Watch Together sweep failed; it runs again in a second.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The Engine is stopping.
        }
    }
}
