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
    private readonly ILogger _logger;

    public WriteQueueSummaryService(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger("MediaEngine.Storage.WriteQueue");
        _writer = new WriteQueueSummaryWriter(WriteQueueMeasurements.Shared, _logger, SummaryInterval);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(SummaryInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                TryWrite(_writer.WriteIfAny);
            }
        }
        catch (OperationCanceledException)
        {
            // Engine shutdown: the loop ends.
        }

        // One last summary so a short run does not lose its numbers.
        TryWrite(_writer.WriteFinalIfAny);
    }

    // A measurement service must never stop the host: a failed summary is logged and the next one tries again.
    private void TryWrite(Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Write queue summary failed; will retry next interval");
        }
    }
}
