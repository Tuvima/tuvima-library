using System.Data;
using Dapper;
using MediaEngine.Domain.PersonalMedia;

namespace MediaEngine.Storage.View;

/// <summary>One Shared Library contribution as stored.</summary>
public sealed class ViewContributionRow
{
    public Guid Id { get; init; }
    public Guid? SubmittedByProfileId { get; init; }
    public string SubmittedByName { get; init; } = "";
    public string Status { get; init; } = "";
    public string DestinationKind { get; init; } = "";
    public string? DestinationLabel { get; init; }
    public string? Note { get; init; }
    public int Revision { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
    public string? DecidedByName { get; init; }
    public string? DecisionReason { get; init; }
}

/// <summary>One item of a Shared Library contribution, with the facts of the item it points at.</summary>
public sealed class ViewContributionItemRow
{
    public Guid Id { get; init; }
    public Guid? ItemId { get; init; }
    public string? Title { get; init; }
    public string MediaKind { get; init; } = "";
    public string? ContentKind { get; init; }
    public string Operation { get; init; } = "";
    public string ExecutionState { get; init; } = "";
    public string? Error { get; init; }
}

/// <summary>One entry of a contribution's log.</summary>
public sealed class ViewContributionEventRow
{
    public Guid Id { get; init; }
    public string ActorName { get; init; } = "";
    public string EventType { get; init; } = "";
    public string? Detail { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
}

/// <summary>
/// Query blueprint for Shared Library contributions: reads take the caller's connection; writes take the caller's
/// connection and transaction, so the service keeps deciding what happens together.
/// </summary>
public static class ViewSharedContributionStoreRepository
{
    /// <summary>How many contributions by this person already hold the item and are still pending.</summary>
    public static int CountPendingForItem(
        IDbConnection connection, IDbTransaction transaction, Guid itemId, Guid actorProfileId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<int>(new CommandDefinition("""
            SELECT COUNT(*)
              FROM view_shared_contribution_items ci
              JOIN view_shared_contributions c ON c.id = ci.contribution_id
             WHERE ci.item_id = @itemId AND c.submitted_by_profile_id = @actorProfileId
               AND c.status = 'pending';
            """, new { itemId, actorProfileId }, transaction, cancellationToken: token));
    }

    /// <summary>Adds a new pending contribution (revision 1).</summary>
    public static void InsertContribution(
        IDbConnection connection, IDbTransaction transaction, Guid contributionId, Guid actorProfileId,
        string contributorName, string destinationKind, string? destinationLabel, string? note, string idempotencyKey,
        DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        connection.Execute(new CommandDefinition("""
            INSERT INTO view_shared_contributions
                (id, submitted_by_profile_id, submitted_by_name, status, destination_kind,
                 destination_label, note, revision, idempotency_key, submitted_at, updated_at)
            VALUES (@contributionId, @actorProfileId, @contributorName, 'pending', @destinationKind,
                    @destinationLabel, @note, 1, @idempotencyKey, @now, @now);
            """, new
        {
            contributionId,
            actorProfileId,
            contributorName,
            destinationKind,
            destinationLabel,
            note,
            idempotencyKey,
            now,
        }, transaction, cancellationToken: token));
    }

    /// <summary>Adds one item to a contribution, waiting to be transferred.</summary>
    public static void InsertContributionItem(
        IDbConnection connection, IDbTransaction transaction, Guid contributionId, Guid itemId, Guid actorProfileId,
        string contributorName, int position, string operation, string manifest, DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        connection.Execute(new CommandDefinition("""
            INSERT INTO view_shared_contribution_items
                (id, contribution_id, item_id, original_profile_id, original_profile_name,
                 position, operation, source_manifest_json, execution_state, updated_at)
            VALUES (@id, @contributionId, @itemId, @actorProfileId, @contributorName,
                    @position, @operation, @manifest, 'waiting', @now);
            """, new
        {
            id = Guid.NewGuid(),
            contributionId,
            itemId,
            actorProfileId,
            contributorName,
            position,
            operation,
            manifest,
            now,
        }, transaction, cancellationToken: token));
    }

    /// <summary>
    /// One page (plus one row) of contribution ids a person may see: their own, and, when <paramref name="review"/> is set, the ones
    /// they may review. A person without a kind never sees a contribution holding only items of that kind.
    /// </summary>
    public static List<Guid> QueryContributionIds(
        IDbConnection connection, bool review, bool serverReviewer, Guid? reviewerHousehold, Guid actorProfileId,
        string? status, IReadOnlyCollection<string> blockedKinds, int take, int offset, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition("""
            SELECT id FROM view_shared_contributions
             WHERE ((@review = 1 AND (@serverReviewer = 1 OR EXISTS (
                        -- A household administrator only sees what people in their own household submitted.
                        SELECT 1 FROM profiles submitter
                         WHERE submitter.id = view_shared_contributions.submitted_by_profile_id
                           AND submitter.household_id = @reviewerHousehold)))
                    OR submitted_by_profile_id = @actorProfileId)
               AND (@status IS NULL OR status = @status)
               -- Without a kind, a contribution that holds only items of the kinds the profile may not use is left out entirely.
               AND (@hasBlockedKinds = 0 OR EXISTS (
                        SELECT 1 FROM view_shared_contribution_items ci
                          LEFT JOIN local_items li ON li.id = ci.item_id
                         -- An item removed by Empty Trash leaves its history row with no item; that row is not a hidden kind.
                         WHERE ci.contribution_id = view_shared_contributions.id
                           AND (li.id IS NULL
                                OR ((@documentsAllowed = 1 OR li.media_kind <> 'document')
                                    AND (li.content_kind IS NULL OR li.content_kind NOT IN @blockedKinds)))))
             ORDER BY CASE status WHEN 'pending' THEN 0 ELSE 1 END, submitted_at DESC
             LIMIT @take OFFSET @offset;
            """, new
        {
            review = review ? 1 : 0,
            serverReviewer = serverReviewer ? 1 : 0,
            reviewerHousehold,
            actorProfileId,
            status,
            documentsAllowed = blockedKinds.Contains(ViewContentKinds.Documents) ? 0 : 1,
            hasBlockedKinds = blockedKinds.Count == 0 ? 0 : 1,
            blockedKinds = blockedKinds.Count == 0 ? new[] { ViewContentKinds.Photos } : blockedKinds.ToArray(),
            take,
            offset,
        },
            cancellationToken: ct)).ToList();
    }

    /// <summary>The household a submitter belongs to; null when they have none.</summary>
    public static Guid? QueryHouseholdOfProfile(IDbConnection connection, Guid submitter) =>
        connection.QuerySingleOrDefault<Guid?>(
            "SELECT household_id FROM profiles WHERE id = @submitter;", new { submitter });

    /// <summary>True when both profiles live in the same household (a profile with no household matches nobody).</summary>
    public static bool InSameHousehold(IDbConnection connection, Guid first, Guid otherProfileId) =>
        connection.ExecuteScalar<int>("""
            SELECT COUNT(*) FROM profiles a JOIN profiles b ON b.household_id = a.household_id
             WHERE a.id = @first AND b.id = @otherProfileId;
            """, new { first, otherProfileId }) > 0;

    /// <summary>Accepted contributions that still have items to transfer, so the transfer can be picked up again.</summary>
    public static List<Guid> QueryRecoverableIds(IDbConnection connection, string alreadyInShared, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition("""
            SELECT DISTINCT c.id
              FROM view_shared_contributions c
              JOIN view_shared_contribution_items ci ON ci.contribution_id = c.id
             WHERE c.status = 'accepted'
               -- An item removed by Empty Trash has no item left to copy; its history row is only history.
               AND ci.item_id IS NOT NULL
               AND ci.execution_state IN ('waiting', 'transferring', 'cleanup_pending', 'needs_attention', 'failed')
               -- An exact copy already in the Shared Library was refused for good; there is nothing to retry.
               AND COALESCE(ci.error, '') <> @alreadyInShared;
            """, new { alreadyInShared }, cancellationToken: ct)).ToList();
    }

    /// <summary>The profile that accepted a contribution; null when none is recorded.</summary>
    public static Guid? QueryDecidedByProfile(IDbConnection connection, Guid contributionId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingle<Guid?>(new CommandDefinition(
            "SELECT decided_by_profile_id FROM view_shared_contributions WHERE id = @contributionId;",
            new { contributionId }, cancellationToken: ct));
    }

    /// <summary>Records a decision while the contribution is still pending at the expected revision; returns how many rows changed.</summary>
    public static int UpdateDecision(
        IDbConnection connection, IDbTransaction transaction, Guid id, int revision, string status, DateTimeOffset now,
        Guid actorId, string actorName, string? reason, string? destinationKind, string? destinationLabel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return connection.Execute(new CommandDefinition("""
            UPDATE view_shared_contributions
               SET status = @status, revision = revision + 1, decided_at = @now,
                   decided_by_profile_id = @actorId, decided_by_name = @actorName,
                   decision_reason = @reason,
                   destination_kind = COALESCE(@destinationKind, destination_kind),
                   destination_label = CASE WHEN @destinationKind IS NULL THEN destination_label ELSE @destinationLabel END,
                   updated_at = @now
             WHERE id = @id AND status = 'pending' AND revision = @revision;
            """, new
        {
            id,
            revision,
            status,
            now,
            actorId,
            actorName,
            reason,
            destinationKind,
            destinationLabel
        },
            transaction, cancellationToken: token));
    }

    /// <summary>The contribution an item row belongs to.</summary>
    public static Guid QueryItemContribution(IDbConnection connection, IDbTransaction transaction, Guid id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return connection.QuerySingle<Guid>(new CommandDefinition(
            "SELECT contribution_id FROM view_shared_contribution_items WHERE id = @id;",
            new { id }, transaction, cancellationToken: token));
    }

    /// <summary>Sets the transfer state (and error) of one item and touches its contribution.</summary>
    public static void UpdateItemState(
        IDbConnection connection, IDbTransaction transaction, Guid id, Guid contributionId, string state, string? error,
        DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        connection.Execute(new CommandDefinition("""
            UPDATE view_shared_contribution_items
               SET execution_state = @state, error = @error, updated_at = @now
             WHERE id = @id;
            UPDATE view_shared_contributions SET updated_at = @now WHERE id = @contributionId;
            """, new { id, contributionId, state, error, now }, transaction, cancellationToken: token));
    }

    /// <summary>Adds an entry to a contribution's log.</summary>
    public static void InsertEvent(
        IDbConnection connection, IDbTransaction transaction, Guid contributionId, Guid? actorId, string actorName,
        string eventType, string? detail, DateTimeOffset occurredAt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        connection.Execute(new CommandDefinition("""
            INSERT INTO view_shared_contribution_events
                (id, contribution_id, actor_profile_id, actor_name, event_type, detail, occurred_at)
            VALUES (@id, @contributionId, @actorId, @actorName, @eventType, @detail, @occurredAt);
            """, new { id = Guid.NewGuid(), contributionId, actorId, actorName, eventType, detail, occurredAt },
            transaction, cancellationToken: ct));
    }

    /// <summary>The contribution this person already submitted with the same idempotency key; null when none.</summary>
    public static Guid? QueryIdByIdempotency(IDbConnection connection, Guid profileId, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<Guid?>(new CommandDefinition("""
            SELECT id FROM view_shared_contributions
             WHERE submitted_by_profile_id = @profileId AND idempotency_key = @key;
            """, new { profileId, key }, cancellationToken: ct));
    }

    /// <summary>A profile's display name; null when the profile does not exist.</summary>
    public static string? QueryProfileName(IDbConnection connection, Guid profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<string>(new CommandDefinition(
            "SELECT display_name FROM profiles WHERE id = @profileId;", new { profileId }, cancellationToken: ct));
    }

    /// <summary>One contribution; null when it does not exist.</summary>
    public static ViewContributionRow? QueryContribution(IDbConnection connection, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<ViewContributionRow>(new CommandDefinition("""
            SELECT id AS Id, submitted_by_profile_id AS SubmittedByProfileId,
                   submitted_by_name AS SubmittedByName, status AS Status,
                   destination_kind AS DestinationKind, destination_label AS DestinationLabel,
                   note AS Note, revision AS Revision, submitted_at AS SubmittedAt,
                   decided_at AS DecidedAt, decided_by_name AS DecidedByName,
                   decision_reason AS DecisionReason
              FROM view_shared_contributions WHERE id = @id;
            """, new { id }, cancellationToken: ct));
    }

    /// <summary>The items of one contribution in order.</summary>
    public static List<ViewContributionItemRow> QueryContributionItems(IDbConnection connection, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ViewContributionItemRow>(new CommandDefinition("""
            SELECT sci.id AS Id, sci.item_id AS ItemId,
                   CASE WHEN li.id IS NULL THEN 'Removed item' ELSE COALESCE(li.title, li.primary_file_name) END AS Title,
                   COALESCE(li.media_kind, 'other') AS MediaKind, li.content_kind AS ContentKind,
                   sci.operation AS Operation,
                   sci.execution_state AS ExecutionState, sci.error AS Error
              FROM view_shared_contribution_items sci
              LEFT JOIN local_items li ON li.id = sci.item_id
             WHERE sci.contribution_id = @id ORDER BY sci.position;
            """, new { id }, cancellationToken: ct)).ToList();
    }

    /// <summary>The log of one contribution in order.</summary>
    public static IEnumerable<ViewContributionEventRow> QueryContributionEvents(IDbConnection connection, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ViewContributionEventRow>(new CommandDefinition("""
            SELECT id AS Id, actor_name AS ActorName, event_type AS EventType,
                   detail AS Detail, occurred_at AS OccurredAt
              FROM view_shared_contribution_events
             WHERE contribution_id = @id ORDER BY occurred_at, id;
            """, new { id }, cancellationToken: ct));
    }
}
