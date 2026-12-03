namespace MediaEngine.Application.Backups;

/// <summary>
/// Replaces the server key a restore from Tuvima Cloud brought back as soon as the Engine is up (spec tuvima-cloud-backup D5, CB-WP4), and again whenever
/// Tuvima ID could not be reached, so the computer the backup came from stops being able to sign in as this server. With nothing waiting it ends at
/// once, so it sends nothing on a normal start.
/// </summary>
public sealed class CloudRestoredServerKeyRotationWorker(
    ICloudRestoredServerKey restoredKey,
    TimeProvider clock,
    ILogger<CloudRestoredServerKeyRotationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (await TickAsync(stoppingToken).ConfigureAwait(false) is not { } wait)
                {
                    return;
                }

                await Task.Delay(wait, clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping; the restored key stays marked, so the next start tries again.
        }
    }

    /// <summary>One try: how long to wait before the next one, or null when there is nothing more to do. Public so a test can drive it without waiting.</summary>
    public async Task<TimeSpan?> TickAsync(CancellationToken ct)
    {
        try
        {
            return await restoredKey.RotatePendingAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Whatever went wrong (the marker or the key file could not be used, the key could not be read, Tuvima ID answered something unexpected), it must never
            // stop the Engine: say so (the kind only, never anything from the key) and try again later.
            logger.LogError("The restored Tuvima ID key could not be replaced ({Type}); trying again later.", ex.GetType().Name);
            return TimeSpan.FromMinutes(5);
        }
    }
}
