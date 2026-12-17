using MediaEngine.Application.Pipeline;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment;

/// <summary>
/// Executes user-requested lyrics and subtitle refreshes from the durable media
/// operation queue. A queued request can be reclaimed after an Engine restart.
/// </summary>
public sealed class TextTrackRefreshOperationWorker(
    IMediaOperationRepository operations,
    WorkSignal signals,
    TextTrackEnrichmentWorker textTracks,
    ILogger<TextTrackRefreshOperationWorker> logger) : MediaOperationWorker(operations, signals, logger)
{
    private static readonly OperationClaim Claim = new(
        OperationClaim.OwnerFor("text-tracks"),
        [MediaOperationType.TextTrackLyrics, MediaOperationType.TextTrackSubtitles],
        BatchSize: 4,
        Lease: TimeSpan.FromMinutes(2));

    /// <summary>
    /// A lookup whose source could not be reached is tried at most this many times in all, so an offline Library does not keep every song's
    /// lookup alive for ever. The last attempt finishes it as dead-lettered (terminal). A later Find lyrics queues a fresh request (its key is
    /// new each time); a rescan puts the song's own automatic request back in the queue for one more try (see QuickHydrationWorker), and
    /// because the attempts already used still count, that try gives up again at once if the source is still down.
    /// </summary>
    internal const int MaxUnreachableAttempts = 3;

    /// <summary>The wait after the first failed attempt, then after the second. There is no wait after the last attempt: it gives up.</summary>
    internal static readonly RetrySchedule UnreachableRetry = new(TimeSpan.FromMinutes(15), TimeSpan.FromHours(2));

    /// <summary>The wait after any other failure of a lookup.</summary>
    private static readonly TimeSpan FailureRetryWait = TimeSpan.FromMinutes(5);

    protected override TimeSpan FailureWait => TimeSpan.FromSeconds(2);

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
        Logger.LogError(exception, "Text-track operation worker failed; queued work will be retried.");

    internal async Task ProcessAsync(MediaOperation operation, CancellationToken ct)
    {
        if (await TargetOrFailAsync(operation, "The queued operation has no media asset target.", ct) is not { } assetId)
        {
            return;
        }

        try
        {
            await Operations.UpdateStageAsync(operation.Id, MediaOperationStage.ProviderLookup, 10, ct);
            var kind = operation.OperationType == MediaOperationType.TextTrackLyrics
                ? TextTrackKind.Lyrics
                : TextTrackKind.Subtitles;
            // The person's audience was kept with the request, so the work is judged by who asked even after a restart.
            // Only a column that was never filled in means the Library asked itself; a value that cannot be read is treated as the narrowest.
            PluginAudience? requester = operation.RequestedAudience is null
                ? null
                : PluginDeclarationRules.TryParseAudience(operation.RequestedAudience, out var asked) ? asked : PluginAudience.Everyone;
            var result = await textTracks.EnrichAsync(assetId, kind, ct, requester).ConfigureAwait(false);
            switch (result.Status)
            {
                case "Updated":
                case "PreservedUserOwned":
                    await Operations.MarkSucceededAsync(operation.Id, result.Message, ct);
                    break;
                case "ProviderUnavailable":
                    await RetryOrGiveUpAsync(operation, result.Message, ct);
                    break;
                case "AuthenticationRequired":
                case "Disabled":
                case "ExternalLookupBlocked":
                case "NotAllowed":
                    await Operations.MarkBlockedAsync(operation.Id, result.Message, ct);
                    break;
                case "AssetMissing":
                    await Operations.MarkFailedTerminalAsync(operation.Id, result.Message, ct);
                    break;
                default:
                    await Operations.MarkNoResultAsync(operation.Id, result.Status, result.Message, ct);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Text-track refresh {OperationId} failed for asset {AssetId}.", operation.Id, assetId);
            await FailOrGiveUpAsync(operation, ex.Message, FailureRetryWait, MaxUnreachableAttempts, ct);
        }
    }

    // The poison count only grows on a failed attempt (a lease or a restart does not add to it), so it is the number of attempts already
    // made and this one is the next. The panel shows retry_waiting and dead_lettered alike as "could not be looked up right now".
    private async Task RetryOrGiveUpAsync(MediaOperation operation, string error, CancellationToken ct)
    {
        var attemptsMade = operation.PoisonAttemptCount + 1;
        if (attemptsMade >= MaxUnreachableAttempts)
        {
            Logger.LogInformation(
                "Text-track lookup {OperationId} for asset {AssetId} gave up after {Attempts} attempts because its source could not be reached.",
                operation.Id, operation.EntityId, attemptsMade);
            await Operations.MarkDeadLetteredAsync(operation.Id, error, ct);
            return;
        }

        await RetryLaterAsync(operation, error, UnreachableRetry.Repeating(attemptsMade), ct);
    }
}
