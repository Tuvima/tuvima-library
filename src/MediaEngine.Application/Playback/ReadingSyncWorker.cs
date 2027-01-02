using System.Globalization;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public static class ReadingSyncSchedule
{
    // HighMemoryLoadThresholdBytes already excludes the GC's safety margin. Subtracting
    // that margin again before our own reserve can block even a small server indefinitely.
    internal static long AvailableMb(long budgetMb, long totalBytes, long usedBytes) =>
        totalBytes > 0 && usedBytes > 0
            ? Math.Min(budgetMb, Math.Max(0, totalBytes - usedBytes) / 1048576)
            : budgetMb;

    public static bool InWindow(string window, TimeOnly now)
    {
        var parts = window.Split('-');
        if (parts.Length != 2 ||
            !TimeOnly.TryParseExact(parts[0], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(parts[1], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            return false;
        }

        return now.IsBetween(start, end);
    }

    // A true entry means the hardware encoder has actually published its first playable segments.
    public static bool CanRun(bool managedEncode, bool[] pictureEncodes, double pressure, long freeMb)
    {
        if (managedEncode || pressure >= .85 || freeMb < 1024)
        {
            return false;
        }

        return pictureEncodes switch
        {
            [] => true,
            [true] => pressure < .60 && freeMb >= 2048,
            _ => false
        };
    }
}

public sealed class ReadingSyncWorker(
    ReadingSyncRepository store,
    ReadingSyncProcessor processor,
    ReadingSyncService sync,
    IConfigurationLoader configuration,
    ResourceMonitorService resources,
    IBackgroundQuietPeriod quiet,
    WorkSignal signals,
    AdaptiveHlsService hls,
    EncodeQueueService encodes,
    ILogger<ReadingSyncWorker> logger) : BackgroundService
{
    private bool Allowed()
    {
        var snapshot = resources.GetSnapshot();
        var gc = GC.GetGCMemoryInfo();
        var free = ReadingSyncSchedule.AvailableMb(snapshot.FreeRamMb, gc.TotalAvailableMemoryBytes, gc.MemoryLoadBytes);
        return ReadingSyncSchedule.CanRun(encodes.IsEncoding, hls.PictureEncodes, snapshot.CpuPressure, free);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reconcile = DateTimeOffset.MinValue;
        var nextGapScan = DateTimeOffset.MinValue;
        await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
        var delay = TimeSpan.Zero;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            var watch = signals.Watch([WorkSignalKeys.ReadingSync]);
            delay = TimeSpan.FromSeconds(10);
            SyncTask? job = null;
            var reserved = false;
            ReadingSyncService.Prediction? prediction = null;
            var started = 0L;
            var predicted = false;
            var idle = false;
            try
            {
                if (DateTimeOffset.UtcNow >= reconcile)
                {
                    await store.ReconcileAsync(stoppingToken).ConfigureAwait(false);
                    reconcile = DateTimeOffset.UtcNow.AddMinutes(1);
                }
                sync.WaitingForResources = !Allowed();
                if (sync.Paused || sync.WaitingForResources || !sync.TryBegin())
                {
                    processor.ReleaseIndex();
                    continue;
                }
                reserved = true;
                var window = configuration.LoadTranscoding().MaintenanceWindow;
                bool InWindow() => ReadingSyncSchedule.InWindow(window, TimeOnly.FromDateTime(DateTime.Now));
                var bulk = InWindow();
                job = store.Next(sync.MayCheck(bulk), bulk);
                // Explicit requests and initial file preparation always go first.
                if (sync.WaitingPrediction is { } hint && !hint.Completed.Task.IsCompleted &&
                    (job == null || (job.DurationMs > 0 && job.Priority > 0)))
                {
                    if (!hint.Token.IsCancellationRequested && sync.MayPredict(bulk) && hls.PictureEncodes.Length == 0 &&
                        sync.Candidate(hint.Pair, hint.Position, hint.Target) is { } candidate)
                    {
                        prediction = hint;
                        started = Environment.TickCount64;
                        job = candidate;
                    }
                    else
                    {
                        hint.Completed.TrySetResult(false);
                    }
                }
                // At most one local gap per return, ahead of bulk scans only.
                if (bulk && sync.MayPredict(bulk) && hls.PictureEncodes.Length == 0 &&
                    (job == null || job.Priority >= 3) && sync.IdleCheck(Environment.TickCount64) is { } gap)
                {
                    job = gap;
                    idle = true;
                }
                // Queue the next round even outside maintenance so administration
                // can show scheduled work. Only run it inside the window.
                if (job == null && sync.Ready && DateTimeOffset.UtcNow >= nextGapScan)
                {
                    var added = await store.ExpandAsync(stoppingToken).ConfigureAwait(false);
                    if (added && bulk)
                    {
                        job = store.Next(true, true);
                    }
                    // Do not rescan the full cache on every idle wake.
                    nextGapScan = DateTimeOffset.UtcNow.AddMinutes(15);
                }
                bool CanSample() => quiet.IsQuiet && sync.MayCheck(InWindow()) && !sync.HintPending &&
                    hls.PictureEncodes.Length == 0;
                var heading = job == null && CanSample() ? store.NextHeading(stoppingToken) : null;
                var sample = job == null && heading == null && CanSample() ? store.NextNarration(stoppingToken) : null;
                if (job == null && sample == null && heading == null)
                {
                    sync.End();
                    reserved = false;
                    processor.ReleaseIndex();
                    // A committed import or a requested position wakes the worker. A safety pass
                    // discovers identities added by later enrichment and recovers after restarts.
                    await watch.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
                    reconcile = DateTimeOffset.MinValue;
                    delay = TimeSpan.FromMilliseconds(500);
                    continue;
                }
                bool Suspended() => sync.Paused ||
                    (idle && (sync.HintPending || !InWindow() || !sync.MayPredict(true) ||
                        hls.PictureEncodes.Length > 0)) ||
                    (prediction != null && (prediction.Token.IsCancellationRequested || !sync.MayPredict(InWindow()) || hls.PictureEncodes.Length > 0)) ||
                    ((sample != null || heading != null) && !CanSample()) ||
                    (job is { DurationMs: > 0 } &&
                    (!sync.MayCheck(InWindow()) || (job.Priority >= 3 && !InWindow())));
                if (Suspended())
                {
                    continue;
                }

                sync.MarkChecking(heading != null || sample != null || job is { DurationMs: > 0 });
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var work = heading != null
                    ? processor.HeadingsAsync(heading, stop.Token)
                    : sample != null
                    ? processor.SampleAsync(sample, stop.Token)
                    : processor.ProcessAsync(job!, idle || prediction != null, stop.Token);
                // A new request or import interrupts speculative maintenance.
                // Avoid reranking every book each second while Whisper runs.
                Task activity = idle ? Task.WhenAny(work, watch.WaitAsync(TimeSpan.FromMinutes(1), stop.Token)) : work;
                while (!activity.IsCompleted)
                {
                    await Task.WhenAny(activity, Task.Delay(1000, stoppingToken)).ConfigureAwait(false);
                    if (!work.IsCompleted && (stoppingToken.IsCancellationRequested || !Allowed() || Suspended()))
                    {
                        break;
                    }
                }
                if (idle || !work.IsCompleted)
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
                await work.ConfigureAwait(false);
                predicted = prediction != null;
                if (sample == null && heading == null)
                {
                    nextGapScan = DateTimeOffset.MinValue;
                }
                delay = TimeSpan.FromMilliseconds(250);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { processor.ReleaseIndex(); }
            catch (Exception ex)
            {
                logger.LogWarning("Reading sync deferred after {Reason}", ex.GetType().Name);
                if (job != null && !idle && prediction == null)
                {
                    try { await store.FinishAsync(job, null, stoppingToken).ConfigureAwait(false); }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning("Reading sync could not save retry time ({Reason})", error.GetType().Name);
                    }
                }
            }
            finally
            {
                if (prediction != null)
                {
                    sync.EndPrediction(prediction, started, predicted);
                }
                if (reserved)
                {
                    sync.End();
                }
            }
        }
    }
}
