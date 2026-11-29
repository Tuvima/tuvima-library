using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Domain.Ingestion;

/// <summary>
/// Works out which <see cref="IngestionFileStep"/> a file has reached, and how it ended, from its intake operation and
/// its identity job. This is the only place the pipeline's own stage and state names are turned into steps.
/// <para>
/// A file's intake operation is "open" while it is waiting or running, or while a retry is waiting (see
/// <see cref="IsOperationOpen"/>). While it is open its own stage decides the step. Once it has stopped, the identity
/// job of the file's asset decides; with no identity job the operation's status decides. An operation that stopped
/// without finishing (interrupted or blocked) counts as finished and failed. A retry that is overdue is shown as waiting,
/// never as failed (it is only failed once the Engine has recorded that it gave up), and it does not keep the live page busy. The data store query (<c>IngestionQueueProgressRepository</c>) applies
/// the same rule, so the two agree.
/// </para>
/// </summary>
public static class IngestionFileStepMapper
{
    /// <summary>
    /// How long a file may sit in the queue (pending or queued, no asset yet) with nothing touching it before it counts as
    /// waiting instead of as work in progress (#708). A file nobody claims must never keep the whole queue "working".
    /// </summary>
    public static readonly TimeSpan StaleQueuedAfter = TimeSpan.FromMinutes(10);

    /// <summary>The waiting id reported for files nobody has claimed (not a tool); the Dashboard words it as "files waiting".</summary>
    public const string UnclaimedWaitId = "unclaimed";

    /// <summary>
    /// What an intake operation records in its result summary when the file added nothing (see the pipeline). A file
    /// replaced in place with new content (<see cref="IngestionResultSummaries.ContentChanged"/>) or whose identity job
    /// was recovered (<see cref="IngestionResultSummaries.IdentityRecovered"/>) is deliberately not here: it is mapped like
    /// any other file, and its identity job decides how it ended.
    /// </summary>
    private static readonly string[] NotNewSummaries =
    [
        IngestionResultSummaries.Duplicate,
        IngestionResultSummaries.SamePathRedetected,
        IngestionResultSummaries.DuplicateRace,
    ];

    /// <summary>
    /// True for a file the Library already had, noticed again where it already was and unchanged (for example after the
    /// organiser moved it into place). It is not a file someone added, so it is left out of the live numbers entirely.
    /// A file replaced in place with new content, or whose identity job was recovered, is not this: it counts as found.
    /// </summary>
    public static bool IsAlreadyKnownFile(IngestionQueueFileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return string.Equals(row.Status, MediaOperationStatus.Succeeded, StringComparison.OrdinalIgnoreCase)
            && string.Equals(row.ResultSummary, IngestionResultSummaries.SamePathRedetected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the intake operation is still in the queue: pending, queued, leased, running or paused, or waiting for a
    /// retry (however overdue; only a recorded give-up leaves the queue).
    /// </summary>
    public static bool IsOperationOpen(string status, DateTimeOffset? nextRetryAt, DateTimeOffset now)
    {
        switch (status.ToLowerInvariant())
        {
            case MediaOperationStatus.Pending:
            case MediaOperationStatus.Queued:
            case MediaOperationStatus.Leased:
            case MediaOperationStatus.Running:
            case MediaOperationStatus.Paused:
                return true;

            case MediaOperationStatus.RetryWaiting:
            case MediaOperationStatus.FailedRetryable:
                _ = nextRetryAt;
                _ = now;
                return true;

            default:
                return false;
        }
    }

    /// <summary>Where one file is, and how it ended if it is finished.</summary>
    public static IngestionFileProgress Map(IngestionQueueFileRow row, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(row);

        // A file that was already in the Library (an exact duplicate, or the same path seen again) is finished the
        // moment it is recognised. It points at the existing asset, so the asset's own identity work and holds must not
        // count for it.
        if (string.Equals(row.Status, MediaOperationStatus.Succeeded, StringComparison.OrdinalIgnoreCase)
            && NotNewSummaries.Contains(row.ResultSummary ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            return Finished(IngestionFileOutcome.Skipped);
        }

        var identity = ParseIdentityState(row.IdentityState);
        IngestionFileProgress progress;
        if (IsUnclaimed(row, now))
        {
            // Queued or pending, no asset and untouched for a long time: waiting, so the run can finish without it (#708).
            return new IngestionFileProgress(IngestionFileStep.Found, false, IngestionFileOutcome.None, UnclaimedWaitId);
        }

        if (IsOverdueRetry(row, now))
        {
            // A retry that should have run by now is waiting, not failed. It is reported like an unclaimed file so the run can finish without it.
            return new IngestionFileProgress(StepForStage(row), false, IngestionFileOutcome.None, UnclaimedWaitId);
        }

        if (IsOperationOpen(row.Status, row.NextRetryAt, now))
        {
            // Still being worked on: the operation's own stage says where, whatever its asset's identity job says.
            progress = Working(StepForStage(row));
        }
        else if (identity is { } state)
        {
            progress = MapIdentity(state, row);
        }
        else
        {
            progress = MapStoppedOperation(row);
        }

        if (row.HeldToolId is not null)
        {
            // A file whose inspection waits on a missing tool is never finished while it waits.
            var step = progress.Step > IngestionFileStep.Enriching ? IngestionFileStep.Enriching : progress.Step;
            return new IngestionFileProgress(step, false, IngestionFileOutcome.None, row.HeldToolId);
        }

        return progress;
    }

    private static bool IsOverdueRetry(IngestionQueueFileRow row, DateTimeOffset now)
        => row.HeldToolId is null
           && (string.Equals(row.Status, MediaOperationStatus.RetryWaiting, StringComparison.OrdinalIgnoreCase)
               || string.Equals(row.Status, MediaOperationStatus.FailedRetryable, StringComparison.OrdinalIgnoreCase))
           && (row.NextRetryAt is not { } due || due < now);

    private static bool IsUnclaimed(IngestionQueueFileRow row, DateTimeOffset now)
        => row.AssetId is null
           && row.HeldToolId is null
           && (string.Equals(row.Status, MediaOperationStatus.Pending, StringComparison.OrdinalIgnoreCase)
               || string.Equals(row.Status, MediaOperationStatus.Queued, StringComparison.OrdinalIgnoreCase))
           && now - row.UpdatedAt >= StaleQueuedAfter;

    private static IngestionFileProgress MapIdentity(IdentityJobState state, IngestionQueueFileRow row) => state switch
    {
        IdentityJobState.Queued or IdentityJobState.RetailSearching
            => Working(IngestionFileStep.Identifying),

        IdentityJobState.RetailMatched
            or IdentityJobState.RetailMatchedNeedsReview
            or IdentityJobState.BridgeSearching
            or IdentityJobState.QidResolved
            or IdentityJobState.Hydrating
            => Working(IngestionFileStep.Hydrating),

        IdentityJobState.UniverseEnriching => Working(IngestionFileStep.Enriching),

        // The title was matched; a missing Wikidata identity does not stop it being added (the retail identity stays).
        IdentityJobState.Ready
            or IdentityJobState.ReadyWithoutUniverse
            or IdentityJobState.QidNoMatch
            => Finished(row.HasPendingReview ? IngestionFileOutcome.NeedsReview : IngestionFileOutcome.Added),

        // A file nothing matched is Unmatched (it stays in the Library and is looked up again later), unless a review item was raised for it
        // (a placeholder title, or a film TMDB lists as TV), which is a Needs Review case.
        IdentityJobState.RetailNoMatch
            => Finished(row.HasPendingReview ? IngestionFileOutcome.NeedsReview : IngestionFileOutcome.Unmatched),

        IdentityJobState.QidNeedsReview
            => Finished(IngestionFileOutcome.NeedsReview),

        IdentityJobState.Failed => Finished(IngestionFileOutcome.Failed),

        _ => Working(IngestionFileStep.Identifying),
    };

    private static IngestionFileProgress MapStoppedOperation(IngestionQueueFileRow row)
    {
        switch (row.Status.ToLowerInvariant())
        {
            case MediaOperationStatus.Skipped:
            case MediaOperationStatus.NoResult:
            case MediaOperationStatus.MissingConfirmed:
            case MediaOperationStatus.NotApplicable:
            case MediaOperationStatus.Cancelled:
                return Finished(IngestionFileOutcome.Skipped);

            case MediaOperationStatus.Succeeded:
                // Finished with no identity job: the file's library does not look titles up, so it is simply added.
                return Finished(row.HasPendingReview ? IngestionFileOutcome.NeedsReview : IngestionFileOutcome.Added);

            default:
                // Failed, dead-lettered, interrupted, blocked, or a retry that never came: it will not finish by itself.
                return Finished(IngestionFileOutcome.Failed);
        }
    }

    private static IngestionFileStep StepForStage(IngestionQueueFileRow row) => row.Stage?.ToLowerInvariant() switch
    {
        MediaOperationStage.Discovered => IngestionFileStep.Found,

        MediaOperationStage.Queued
            or MediaOperationStage.Settling
            or MediaOperationStage.WaitingForLock
            or MediaOperationStage.Hashing
            or MediaOperationStage.Parsing
            => IngestionFileStep.Settled,

        MediaOperationStage.Scoring => IngestionFileStep.Read,

        MediaOperationStage.Registered
            or MediaOperationStage.QueuedIdentity
            or MediaOperationStage.Completed
            => IngestionFileStep.Registered,

        // A retry leaves the stage as "failed": the file was at least picked up, and registered if it has an asset.
        _ => row.AssetId is null ? IngestionFileStep.Settled : IngestionFileStep.Registered,
    };

    private static IngestionFileProgress Working(IngestionFileStep step)
        => new(step, false, IngestionFileOutcome.None, null);

    private static IngestionFileProgress Finished(IngestionFileOutcome outcome)
        => new(IngestionFileStep.Done, true, outcome, null);

    private static IdentityJobState? ParseIdentityState(string? state)
        => !string.IsNullOrWhiteSpace(state) && Enum.TryParse<IdentityJobState>(state, ignoreCase: true, out var parsed)
            ? parsed
            : null;
}
