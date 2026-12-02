using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Notices when the encoder choice or the hardware no longer matches the stored speed measurement (a new graphics card, a changed Playback
/// setting) and measures again (spec D1). Checks a minute after start, then every few minutes; it never measures a computer that was never
/// measured (first-run setup or a first request does that).
/// </summary>
public sealed class ConversionSpeedMeasurementWatcher(
    IMobileVersionMeasurementRunner runner,
    TimeProvider clock,
    ILogger<ConversionSpeedMeasurementWatcher> logger) : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstCheck, clock, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await CheckAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(CheckEvery, clock, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping.
        }
    }

    internal async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            await runner.RemeasureIfHardwareChangedAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Checking whether the conversion speed needs measuring again failed; it will be checked again later");
        }
    }
}
