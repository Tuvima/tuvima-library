using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MediaEngine.Storage.Music;

namespace MediaEngine.Application.Music;

/// <summary>
/// The background job that fingerprints songs (spec music-similar-songs-and-radio D3): a few songs at a time, with a pause between batches,
/// and never while someone is playing music. Once every song has a current fingerprint it sleeps and looks again later for new songs.
/// </summary>
internal sealed class SongAnalysisHostedService(
    IServiceScopeFactory scopes,
    MusicRadioConfigurationProvider configuration,
    TimeProvider clock,
    ILogger<SongAnalysisHostedService> logger) : BackgroundService
{
    // A heartbeat from a playing session within this window counts as "someone is listening".
    private static readonly TimeSpan ListeningWindow = TimeSpan.FromSeconds(90);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let the Engine finish starting before the first batch.
            await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                var settings = configuration.Current.Analysis;
                var wait = TimeSpan.FromSeconds(settings.PauseSeconds);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var listening = await scope.ServiceProvider.GetRequiredService<SongFingerprintRepository>()
                        .IsAnyoneListeningAsync(clock.GetUtcNow(), ListeningWindow, stoppingToken).ConfigureAwait(false);
                    if (listening)
                    {
                        wait = TimeSpan.FromSeconds(settings.ListeningPauseSeconds);
                    }
                    else
                    {
                        var saved = await scope.ServiceProvider.GetRequiredService<SongAnalysisService>()
                            .RunBatchAsync(settings.BatchSize, stoppingToken).ConfigureAwait(false);
                        if (saved == 0)
                        {
                            wait = TimeSpan.FromMinutes(settings.IdleMinutes);
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Analysing music failed; it will try again after a pause.");
                    wait = TimeSpan.FromSeconds(Math.Max(settings.PauseSeconds, 60));
                }

                await Task.Delay(wait, clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }
}
