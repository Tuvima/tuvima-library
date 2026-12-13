using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Playback;

/// <summary>
/// Keeps the Playing now list honest every few seconds: measures how heavy each running encode is, and stops an encode by itself once
/// nobody has been watching for the grace period (playing-now spec D6, WP2 and WP3).
/// </summary>
public sealed class PlaybackActivityService(
    PlaybackActivityRegistry registry,
    IEncodeLoadSampler sampler,
    IConfigurationLoader configuration,
    TimeProvider clock,
    ILogger<PlaybackActivityService> logger,
    DeliveryDiagnostics diagnostics) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await TickAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is shutting down.
        }
    }

    /// <summary>How long an encode must have had no viewer before a waiting title may take its slot (long enough for a player still opening).</summary>
    internal static readonly TimeSpan PreemptAfterIdle = TimeSpan.FromSeconds(15);

    /// <summary>One pass: weigh the running encodes, then stop the forgotten ones. Public so tests drive it with a fake clock.</summary>
    public async Task TickAsync()
    {
        try
        {
            var settings = configuration.LoadTranscoding();
            var running = registry.Encodes.Where(e => !e.WaitingForSlot).ToArray();
            // Weighing the load is a nicety; when it fails, the forgotten conversions below must still be stopped.
            double? share = null;
            try
            {
                share = sampler.Sample();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The load of the running conversions could not be measured");
            }

            if (share is { } total && running.Length > 0)
            {
                // Each conversion's own share decides its label, but when together they take most of the machine none of them is "Light".
                var each = EncodeHeaviness.Classify(Math.Max(total / running.Length, total >= EncodeHeaviness.MachineBusyFrom ? EncodeHeaviness.HeavyFrom : 0d));
                foreach (var encode in running)
                {
                    encode.Heaviness = each;
                }
            }

            var due = registry.Evaluate(
                clock.GetUtcNow(),
                TimeSpan.FromSeconds(Math.Max(1, settings.GraceSecondsAfterLastViewer)),
                TimeSpan.FromMinutes(Math.Max(1, settings.PausedCountsAsWatchingMinutes)));
            foreach (var encode in due)
            {
                if (encode.ViewerClosedAt is not null)
                {
                    logger.LogInformation("Stopping an encode whose player closed (asset {AssetId})", encode.AssetId);
                }
                else
                {
                    logger.LogInformation("Stopping an encode nobody has watched for {Seconds} seconds (asset {AssetId})",
                        settings.GraceSecondsAfterLastViewer, encode.AssetId);
                }
                await registry.StopEntryAsync(encode).ConfigureAwait(false);
            }

            // Another title is waiting for the slot: an encode nobody is watching gives it up now instead of after the full grace period.
            var pausedAllowance = TimeSpan.FromMinutes(Math.Max(1, settings.PausedCountsAsWatchingMinutes));
            foreach (var encode in registry.PreemptableForWaiting(clock.GetUtcNow(), pausedAllowance, PreemptAfterIdle))
            {
                if (due.Contains(encode))
                {
                    continue;
                }

                logger.LogInformation("Stopping an unwatched encode so a waiting title can start (asset {AssetId})", encode.AssetId);
                await registry.StopEntryAsync(encode).ConfigureAwait(false);
            }

            registry.RaiseChanged();
            await diagnostics.SampleAsync(share, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Playing now could not be refreshed");
        }
    }
}
