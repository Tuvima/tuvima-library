using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage;

namespace MediaEngine.Application.LocalAssets.Filing;

/// <summary>
/// Applies auto-filing rules and works out Inbox suggestions from the durable media-operation queue, a few documents
/// at a time, so reading a document never waits on it. Queued work survives an Engine restart.
/// </summary>
public sealed class DocumentApplyRulesOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    DocumentFilingService filing,
    ILogger<DocumentApplyRulesOperationWorker> logger) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly OperationClaim Claim = new(
        OperationClaim.OwnerFor("document-rules"), [MediaOperationType.ViewDocumentApplyRules], BatchSize: 8, Lease: TimeSpan.FromMinutes(2));
    private static readonly TimeSpan FailureRetryWait = TimeSpan.FromMinutes(5);

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(5);

    protected override IReadOnlyList<string> OperationTypes => Claim.Types;

    protected override async Task<TimeSpan> PollAsync(CancellationToken ct) =>
        await RunBatchAsync(ct).ConfigureAwait(false) == 0 ? UntilWork : TimeSpan.Zero;

    protected override void LogPollFailure(Exception exception) =>
        Logger.LogError(exception, "Auto-filing worker failed; queued work will be retried.");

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
            await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.Analyzing, 10, ct).ConfigureAwait(false);
            var outcome = await filing.ProcessAsync(itemId, ct).ConfigureAwait(false);
            if (outcome.Status == DocumentFilingStatus.Applied)
            {
                await Operations.MarkSucceededAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
            }
            else
            {
                await Operations.MarkMissingConfirmedAsync(operation.Id, outcome.Summary, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // One bad document must not stop the rest of the batch; the job is retried later.
            Logger.LogWarning(ex, "Auto-filing {OperationId} failed for item {ItemId}.", operation.Id, itemId);
            await RetryLaterAsync(operation, ex.GetType().Name, FailureRetryWait, ct).ConfigureAwait(false);
        }
    }
}
