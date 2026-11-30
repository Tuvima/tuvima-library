using MediaEngine.Storage;

namespace MediaEngine.Api.Services.EngineLogs;

/// <summary>
/// Background service that writes the data store's write queue summary to the Engine log at a steady interval,
/// only when writes happened since the last one (health pass D18, WP21a). Measurement only: it reads what the
/// data store recorded and never touches the queue.
/// </summary>
public sealed class WriteQueueSummaryService : BackgroundService
{
    internal static readonly TimeSpan SummaryInterval = TimeSpan.FromMinutes(5);

    private readonly WriteQueueSummaryWriter _writer;

    public WriteQueueSummaryService(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _writer = new WriteQueueSummaryWriter(
            WriteQueueMeasurements.Shared,
            loggerFactory.CreateLogger("MediaEngine.Storage.WriteQueue"),
            SummaryInterval);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SummaryInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                _writer.WriteIfAny();
            }
        }
        catch (OperationCanceledException)
        {
            // Engine shutdown: the loop ends.
        }

        // One last summary so a short run does not lose its numbers.
        _writer.WriteIfAny();
    }
}
