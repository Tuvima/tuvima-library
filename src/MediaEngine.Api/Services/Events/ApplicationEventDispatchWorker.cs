using MediaEngine.Domain.Events;
using MediaEngine.Storage;

namespace MediaEngine.Api.Services.Events;

/// <summary>
/// Hands each new application event on to the live connections of outside apps. It wakes when an event is recorded
/// (<see cref="WorkSignalKeys.ApplicationEvents"/>) and otherwise looks again after <see cref="SafetyNet"/>, so an idle Engine does not
/// read the data store. Its place in the event list is kept in the data store after each page it hands on, so events recorded while the
/// Engine was stopping are handed on after the next start instead of being skipped; only the first ever start begins at the newest event.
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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long? cursor = null;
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
                        // After the page is handed on: a stop in between hands the page on once more rather than skipping it.
                        await repository.SaveForwardedSequenceAsync(cursor.Value, stoppingToken).ConfigureAwait(false);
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
        return latest;
    }
}
