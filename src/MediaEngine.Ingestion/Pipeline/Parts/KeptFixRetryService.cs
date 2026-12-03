using MediaEngine.Storage.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>
/// Tries again the kept fixes that were put off at identification because the Series, episode or title they name was not in the Library yet
/// (<see cref="KeptFixApplier"/>, decision 1). Those works are built by the file's own Wikidata hydration, so this runs after identification: it
/// looks at the deferred fixes of files that are now in the Library every half minute, applies each one whose target has appeared, and gives up on
/// the rest (to Needs Review) only after the file's identity work has settled and a few tries found the target still absent, so nothing waits
/// forever. It costs one small query while nothing is deferred, so a Library that was never restored pays nothing.
/// </summary>
public sealed class KeptFixRetryService : BackgroundService
{
    internal static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly IKeptFixRepository _fixes;
    private readonly KeptFixApplier _applier;
    private readonly ILogger<KeptFixRetryService> _logger;

    public KeptFixRetryService(IKeptFixRepository fixes, KeptFixApplier applier, ILogger<KeptFixRetryService> logger)
    {
        _fixes = fixes;
        _applier = applier;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(PollInterval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogDebug("Kept fix retry stopped.");
        }
    }

    /// <summary>One pass over every deferred fix, file by file. Never throws except when cancelled: a failure is logged and tried again next pass.</summary>
    public async Task<KeptFixOutcome> RunOnceAsync(CancellationToken ct)
    {
        int applied = 0, waiting = 0, sentToReview = 0;
        try
        {
            var deferred = await _fixes.ListDeferredAsync(ct).ConfigureAwait(false);
            foreach (var file in deferred.GroupBy(d => d.AssetId))
            {
                ct.ThrowIfCancellationRequested();
                var outcome = await _applier.RetryDeferredAsync([.. file], ct).ConfigureAwait(false);
                applied += outcome.Applied;
                waiting += outcome.Deferred;
                sentToReview += outcome.SentToReview;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Kept fixes put off earlier could not all be tried this time; they will be tried again.");
        }

        if (applied > 0 || sentToReview > 0)
        {
            _logger.LogInformation(
                "Kept fixes after hydration: {Applied} put back, {Waiting} still waiting, {SentToReview} sent to Needs Review.",
                applied, waiting, sentToReview);
        }

        return new KeptFixOutcome(applied, waiting, sentToReview);
    }
}
