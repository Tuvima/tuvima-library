using System.Diagnostics;
using MediaEngine.Domain.Events;
using MediaEngine.Storage;

namespace MediaEngine.Api.Services.Events;

/// <summary>
/// Hands each new application event on to the live connections of outside apps. It wakes when an event is recorded
/// (<see cref="WorkSignalKeys.ApplicationEvents"/>) and otherwise looks again after <see cref="SafetyNet"/>, so an idle Engine does not
/// read the data store. Its place in the event list is kept in the data store, saved at most every <see cref="SaveEvery"/> while events flow and once
/// more when the worker stops, so events recorded while the Engine was stopping are handed on after the next start instead of being skipped;
/// only the first ever start begins at the newest event. Saving less often than each page keeps a busy list from costing a write for every
/// event; the price is that a crash (not a clean stop) can hand on up to a few seconds of already handed-on events a second time.
/// </summary>
public sealed class ApplicationEventDispatchWorker(
    IApplicationEventRepository repository,
    ApplicationEventDispatcher dispatcher,
    WorkSignal signals,
    ILogger<ApplicationEventDispatchWorker> logger) : BackgroundService
{
    internal const int PageSize = 250;
    private static readonly string[] WakeOn = [WorkSignalKeys.ApplicationEvents];

    /// <summary>How long an idle worker sleeps with no signal before it looks again. Tests shorten it.</summary>
    internal TimeSpan SafetyNet { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The least time between two saves of the place while events flow. Tests change it.</summary>
    internal TimeSpan SaveEvery { get; init; } = TimeSpan.FromSeconds(5);

    private long _handedOn;
    private bool _unsaved;
    private long _lastSavedAt = Stopwatch.GetTimestamp();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long? cursor = null;
        try
        {
            await RunAsync(cursor, stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            await SaveAtStopAsync().ConfigureAwait(false);
        }
    }

    private async Task RunAsync(long? cursor, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Taken before the look, so an event recorded while the pass runs ends the wait at once.
                var watch = signals.Watch(WakeOn);
                cursor ??= await ResolveStartAsync(stoppingToken).ConfigureAwait(false);
                IReadOnlyList<StoredApplicationEvent> page;
                do
                {
                    page = await repository.ReadAfterAsync(cursor.Value, PageSize, stoppingToken).ConfigureAwait(false);
                    foreach (var value in page)
                    {
                        await dispatcher.DispatchAsync(value, stoppingToken).ConfigureAwait(false);
                        cursor = value.Sequence;
                    }

                    if (page.Count > 0)
                    {
                        // Saved after the page is handed on, so a crash hands it on once more rather than skipping it.
                        _handedOn = cursor.Value;
                        _unsaved = true;
                        if (Stopwatch.GetElapsedTime(_lastSavedAt) >= SaveEvery)
                        {
                            await repository.SaveForwardedSequenceAsync(_handedOn, stoppingToken).ConfigureAwait(false);
                            _unsaved = false;
                            _lastSavedAt = Stopwatch.GetTimestamp();
                        }
                    }
                } while (page.Count == PageSize);
                await watch.WaitAsync(SafetyNet, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Application event dispatch polling failed; retrying.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    /// <summary>The Engine is stopping: records how far the forwarder got, so the next start carries on from there.</summary>
    private async Task SaveAtStopAsync()
    {
        if (!_unsaved)
        {
            return;
        }

        try
        {
            await repository.SaveForwardedSequenceAsync(_handedOn, CancellationToken.None).ConfigureAwait(false);
            _unsaved = false;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The application event forwarder could not record its place at stop; the next start hands on a few events again.");
        }
    }

    /// <summary>
    /// Where this start carries on: after the last event handed on before the stop. The first ever start (nothing stored), or a stored
    /// place beyond the newest event (the event list was emptied since), begins at the newest event and records it.
    /// </summary>
    private async Task<long> ResolveStartAsync(CancellationToken ct)
    {
        var stored = await repository.GetForwardedSequenceAsync(ct).ConfigureAwait(false);
        var latest = (await repository.GetBoundsAsync(ct).ConfigureAwait(false)).LatestSequence ?? 0;
        if (stored is { } place && place <= latest)
        {
            return place;
        }

        await repository.SaveForwardedSequenceAsync(latest, ct).ConfigureAwait(false);
        _lastSavedAt = Stopwatch.GetTimestamp();
        return latest;
    }
}
