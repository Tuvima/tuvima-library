using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;

namespace MediaEngine.Api.Services.LiveTv;

/// <summary>
/// Refreshes Live TV sources from the shared task list (spec live-tv-and-dvr WP1, WP1b, WP2). A queued refresh is kept across an Engine restart.
/// One source at a time: a provider call can be slow, and providers limit connections. A failure is recorded on the source as a plain note
/// and on the task, never thrown; the source keeps its last good list.
/// </summary>
internal sealed class LiveTvRefreshOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    LiveTvRefreshService refresh,
    ILogger<LiveTvRefreshOperationWorker> logger) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly OperationClaim Claim = new(
        OperationClaim.OwnerFor("live-tv-refresh"), [MediaOperationType.LiveTvSourceRefresh], BatchSize: 1, Lease: TimeSpan.FromMinutes(10));

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(30);

    protected override IReadOnlyList<string> OperationTypes => Claim.Types;

    protected override async Task<TimeSpan> PollAsync(CancellationToken ct)
    {
        var leased = await ClaimAsync(Claim, ct).ConfigureAwait(false);
        if (leased.Count == 0)
        {
            return UntilWork;
        }

        await WorkBatchAsync(Claim, leased, operation => ProcessAsync(operation, ct), ct).ConfigureAwait(false);
        return TimeSpan.Zero;
    }

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "The Live TV refresh worker failed; queued refreshes will be retried.");

    internal async Task ProcessAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The queued refresh names no source.", ct).ConfigureAwait(false) is not { } sourceId)
        {
            return;
        }

        try
        {
            var outcome = await refresh.RefreshAsync(sourceId, ct).ConfigureAwait(false);
            if (outcome is null)
            {
                await Operations.MarkNoResultAsync(operation.Id, "source_missing", "The source was removed before it was refreshed.", ct).ConfigureAwait(false);
            }
            else if (outcome.Ok)
            {
                await Operations.MarkSucceededAsync(operation.Id, outcome.Note, ct).ConfigureAwait(false);
            }
            else
            {
                // The next scheduled refresh tries again; the task itself is not retried, so one problem never queues twice.
                await Operations.MarkFailedTerminalAsync(operation.Id, outcome.Note, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The type only: the text of a web or file error can name a provider's address.
            Logger.LogWarning("Live TV refresh {OperationId} for source {SourceId} failed ({Problem}).", operation.Id, sourceId, ex.GetType().Name);
            await Operations.MarkFailedTerminalAsync(operation.Id, "Something went wrong while refreshing this source.", ct).ConfigureAwait(false);
        }
    }
}
