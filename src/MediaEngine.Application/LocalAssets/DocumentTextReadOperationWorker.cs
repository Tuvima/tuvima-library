using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;

namespace MediaEngine.Application.LocalAssets;

/// <summary>
/// Reads document text from the durable media-operation queue, a few files at a time, so the
/// folder scan never waits on PDF or Office parsing. Queued work survives an Engine restart.
/// </summary>
public sealed class DocumentTextReadOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    DocumentTextReadService reader,
    ILogger<DocumentTextReadOperationWorker> logger) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly OperationClaim Claim = new(
        OperationClaim.OwnerFor("document-text"), [MediaOperationType.ViewDocumentTextRead], BatchSize: 4, Lease: TimeSpan.FromMinutes(2));
    private static readonly TimeSpan FailureRetryWait = TimeSpan.FromMinutes(5);

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(5);

    protected override IReadOnlyList<string> OperationTypes => Claim.Types;

    protected override async Task<TimeSpan> PollAsync(CancellationToken ct) =>
        await RunBatchAsync(ct).ConfigureAwait(false) == 0 ? UntilWork : TimeSpan.Zero;

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "Document text worker failed; queued work will be retried.");

    /// <summary>Leases and processes one batch. Returns how many operations were handled.</summary>
    public Task<int> RunBatchAsync(CancellationToken ct) =>
        ClaimAndWorkBatchAsync(Claim, operation => ProcessAsync(operation, ct), ct);

    private async Task ProcessAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The queued operation has no document target.", ct).ConfigureAwait(false) is not { } itemId)
        {
            return;
        }

        try
        {
            await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.Parsing, 10, ct).ConfigureAwait(false);
            var outcome = await reader.ReadItemAsync(itemId, ct).ConfigureAwait(false);
            switch (outcome.Status)
            {
                case DocumentTextReadStatus.Read:
                    await Operations.MarkSucceededAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
                    break;
                case DocumentTextReadStatus.NoText:
                    await Operations.MarkNoResultAsync(operation.Id, "no_text", outcome.Summary, ct).ConfigureAwait(false);
                    break;
                default:
                    await Operations.MarkFailedTerminalAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // One bad document must not stop the rest of the batch; the job is retried later.
            Logger.LogWarning(ex, "Document text read {OperationId} failed for item {ItemId}.", operation.Id, itemId);
            await RetryLaterAsync(operation, ex.GetType().Name, FailureRetryWait, ct).ConfigureAwait(false);
        }
    }
}
