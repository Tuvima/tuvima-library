using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// The one background loop for Tuvima ID (spec tuvima-id-sign-in, ID-WP5). Each pass asks <see cref="TuvimaIdSyncService.RunDueWorkAsync"/> what is
/// due, which does nothing and sends nothing while the server is unlinked. A pass happens about every minute (or sooner after a Tuvima ID
/// sign-in); the work itself keeps its own, longer rhythm and its own waits after a failure, so this loop is never a tight loop.
/// </summary>
public sealed class TuvimaIdSyncHostedService(
    TuvimaIdSyncService sync,
    TuvimaIdSyncOptions options,
    ILogger<TuvimaIdSyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (options.InitialDelay > TimeSpan.Zero)
            {
                await Task.Delay(options.InitialDelay, stoppingToken).ConfigureAwait(false);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await sync.RunDueWorkAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One bad pass never ends the loop: it is logged by its type only (never a person or a reason) and the next pass tries again.
                    logger.LogWarning("A Tuvima ID pass failed ({Error}); the next pass will try again.", ex.GetType().Name);
                }

                await sync.WaitForWorkAsync(options.Tick, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }
}
