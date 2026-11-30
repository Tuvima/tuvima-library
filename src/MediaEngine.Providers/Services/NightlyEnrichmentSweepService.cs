using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Services;

/// <summary>
/// Background worker for the nightly enrichment catch-up (the <c>pass2_nightly_sweep</c> schedule, shown as
/// "Nightly enrichment catch-up" in Scheduled tasks). Once a night it gives TV episodes whose picture pass was
/// skipped or failed another go.
///
/// The worker only runs when <c>two_pass_enabled</c> is on in <c>config/hydration.json</c>, as it always has.
/// The list of deferred enrichment requests this worker used to read is gone: nothing had added to it since the
/// earlier redesign (engine-and-dashboard-health-pass WP10).
/// </summary>
public sealed class NightlyEnrichmentSweepService : BackgroundService
{
    private readonly IConfigurationLoader _config;
    private readonly ILogger<NightlyEnrichmentSweepService> _logger;
    private readonly IRecurringTaskRecorder? _recorder;
    private readonly IEntityAssetRepository? _assets;
    private readonly IImageEnrichmentService? _images;

    /// <summary>The most TV episodes given another picture pass in one nightly sweep.</summary>
    private const int EpisodeStillRetryLimit = 100;

    // Same key as the maintenance schedule and the Scheduled tasks list (ScheduledTaskKeys.NightlyEnrichmentSweep).
    private const string NightlySweepTaskKey = "pass2_nightly_sweep";

    /// <summary>The cron used when <c>config/maintenance.json</c> has no entry for the sweep.</summary>
    private const string DefaultNightlySweepCron = "0 2 * * *";

    /// <summary>Tracks the last nightly sweep execution to avoid re-running within the same hour.</summary>
    private DateTime _lastNightlyRun = DateTime.MinValue;

    public NightlyEnrichmentSweepService(
        IConfigurationLoader config,
        ILogger<NightlyEnrichmentSweepService> logger,
        IRecurringTaskRecorder? recorder = null,
        IEntityAssetRepository? assets = null,
        IImageEnrichmentService? images = null)
    {
        _recorder = recorder;
        _assets = assets;
        _images = images;
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ── Background loop ────────────────────────────────────────────────────────

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Short startup delay to let the rest of the app initialise.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _logger.LogInformation("NightlyEnrichmentSweepService started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var delay = await RunOnceAsync(DateTime.Now, stoppingToken).ConfigureAwait(false);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "NightlyEnrichmentSweepService loop error");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _logger.LogInformation("NightlyEnrichmentSweepService stopped");
    }

    // ── Sweep ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// One pass of the loop: does nothing while <c>two_pass_enabled</c> is off, otherwise runs the sweep when it is due.
    /// Returns how long to wait before the next pass (zero right after a sweep).
    /// </summary>
    internal async Task<TimeSpan> RunOnceAsync(DateTime now, CancellationToken ct)
    {
        var settings = LoadSettings();

        if (!settings.TwoPassEnabled)
        {
            return TimeSpan.FromMinutes(1);
        }

        if (await RunSweepIfDueAsync(now, ct).ConfigureAwait(false))
        {
            return TimeSpan.Zero;
        }

        // Nothing to do — wait before next check.
        return TimeSpan.FromSeconds(Math.Max(settings.Pass2IdleDelaySeconds, 1));
    }

    /// <summary>Runs the nightly sweep when <paramref name="now"/> falls in its window; returns whether it ran.</summary>
    internal async Task<bool> RunSweepIfDueAsync(DateTime now, CancellationToken ct)
    {
        if (!IsNightlySweepDue(now))
        {
            return false;
        }

        _logger.LogInformation("Nightly enrichment sweep triggered");
        _lastNightlyRun = now;
        if (_recorder is null)
        {
            await RetryMissedEpisodeStillsAsync(ct).ConfigureAwait(false);
        }
        else
        {
            await _recorder.RecordAsync(
                    NightlySweepTaskKey,
                    async token =>
                    {
                        await RetryMissedEpisodeStillsAsync(token).ConfigureAwait(false);
                        return null;
                    },
                    ct)
                .ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Gives TV episodes whose picture pass was skipped or failed another go. An episode the provider checked and has
    /// no picture for carries a mark and is left to the existing 90-day refresh, so this only catches missed passes.
    /// </summary>
    internal async Task RetryMissedEpisodeStillsAsync(CancellationToken ct)
    {
        if (_assets is null || _images is null)
        {
            return;
        }

        try
        {
            var assetIds = await _assets.GetTvEpisodeAssetsMissingProviderStillAsync(EpisodeStillRetryLimit, ct).ConfigureAwait(false);
            if (assetIds.Count == 0)
            {
                return;
            }

            _logger.LogInformation("Nightly sweep: {Count} TV episodes get another picture pass", assetIds.Count);
            foreach (var assetId in assetIds)
            {
                ct.ThrowIfCancellationRequested();
                await _images.EnrichEpisodeStillsAsync(assetId, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The sweep carries on with its other work; the next night tries again.
            _logger.LogWarning(ex, "Nightly sweep could not retry missed episode pictures");
        }
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private HydrationSettings LoadSettings()
    {
        try
        {
            return _config.LoadHydration();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Nightly sweep could not read the hydration settings; using the built-in defaults");
            return new HydrationSettings();
        }
    }

    /// <summary>
    /// Simple nightly sweep check: parses hour and minute from the cron expression
    /// and checks if <paramref name="now"/> is within a 10-minute window after the
    /// scheduled time, and we haven't already run this hour today.
    /// </summary>
    private bool IsNightlySweepDue(DateTime now)
    {
        try
        {
            var maintenance = _config.LoadMaintenance();
            var cronExpr = maintenance.Schedules.TryGetValue(NightlySweepTaskKey, out var s)
                ? s
                : DefaultNightlySweepCron;
            var parts = cronExpr.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return false;
            }

            if (!int.TryParse(parts[0], out var minute) || !int.TryParse(parts[1], out var hour))
            {
                return false;
            }

            // Check if we're in the right hour and minute window (within 10 minutes).
            if (now.Hour != hour)
            {
                return false;
            }

            if (now.Minute < minute || now.Minute > minute + 9)
            {
                return false;
            }

            // Don't re-run if we already ran this hour today.
            if (_lastNightlyRun.Date == now.Date && _lastNightlyRun.Hour == now.Hour)
            {
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Nightly sweep could not read its schedule; treating the sweep as not due");
            return false;
        }
    }
}
