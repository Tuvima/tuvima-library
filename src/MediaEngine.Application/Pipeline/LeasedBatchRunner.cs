using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;

namespace MediaEngine.Application.Pipeline;

/// <summary>
/// Works through a batch of tasks one worker claimed in a single step, and keeps the claim on every task not yet finished
/// alive while it does, so the Engine's rescue of lost tasks (<see cref="MediaOperationRecoveryHostedService"/>) never takes
/// one from a worker that is still going. A worker that dies stops renewing, and its tasks are then handed back.
/// </summary>
internal static class LeasedBatchRunner
{
    public static async Task RunAsync(
        IMediaOperationRepository operations,
        ILogger logger,
        string workerName,
        IReadOnlyList<MediaOperation> leased,
        TimeSpan leaseDuration,
        Func<MediaOperation, Task> processAsync,
        CancellationToken ct,
        TimeSpan? renewEvery = null)
    {
        var interval = renewEvery ?? leaseDuration / 4;
        for (var index = 0; index < leased.Count; index++)
        {
            // This task and every one still waiting behind it in the batch.
            var unfinished = leased.Skip(index).Select(operation => operation.Id).ToArray();
            await RenewAsync(operations, logger, workerName, unfinished, leaseDuration, ct).ConfigureAwait(false);

            using var itemDone = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var renewing = KeepRenewingAsync(operations, logger, workerName, unfinished, leaseDuration, interval, itemDone.Token);
            try
            {
                await processAsync(leased[index]).ConfigureAwait(false);
            }
            finally
            {
                await itemDone.CancelAsync().ConfigureAwait(false);
                await renewing.ConfigureAwait(false);
            }
        }
    }

    private static async Task KeepRenewingAsync(
        IMediaOperationRepository operations,
        ILogger logger,
        string workerName,
        Guid[] ids,
        TimeSpan leaseDuration,
        TimeSpan interval,
        CancellationToken itemDone)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(itemDone).ConfigureAwait(false))
            {
                await RenewAsync(operations, logger, workerName, ids, leaseDuration, itemDone).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (itemDone.IsCancellationRequested)
        {
            // The task finished (or the Engine is stopping): nothing left to keep alive.
        }
    }

    private static async Task RenewAsync(
        IMediaOperationRepository operations,
        ILogger logger,
        string workerName,
        Guid[] ids,
        TimeSpan leaseDuration,
        CancellationToken ct)
    {
        try
        {
            await operations.RenewLeasesAsync(workerName, ids, leaseDuration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A missed renewal is not fatal: the next one comes a few seconds later, well inside the lease.
            logger.LogWarning(ex, "Could not renew the claim on {Count} queued tasks held by {Worker}.", ids.Length, workerName);
        }
    }
}
