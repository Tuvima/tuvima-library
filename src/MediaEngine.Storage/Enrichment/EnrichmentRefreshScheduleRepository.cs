using System.Data;
using Dapper;

namespace MediaEngine.Storage.Enrichment;

/// <summary>A person or work due to be put on the refresh calendar, with when it was last enriched.</summary>
public sealed class EnrichmentRefreshSeed
{
    public Guid EntityId { get; init; }
    public string? LastSuccessAt { get; init; }
    public string? CreatedAt { get; init; }
}

/// <summary>The work a refresh of a work or one of its files is queued for.</summary>
public sealed class EnrichmentRefreshTarget
{
    public Guid EntityId { get; init; }
    public string? MediaType { get; init; }
    public string EntityType { get; init; } = "MediaAsset";
}

/// <summary>One calendar row with the name of what it refreshes.</summary>
public sealed class EnrichmentRefreshScheduleRow
{
    public string EntityType { get; init; } = string.Empty;
    public Guid EntityId { get; init; }
    public string EntityName { get; init; } = string.Empty;
    public string Stage { get; init; } = string.Empty;
    public string ProviderId { get; init; } = string.Empty;
    public string PolicyKey { get; init; } = string.Empty;
    public int IntervalDays { get; init; }
    public string? LastSuccessAt { get; init; }
    public string? LastAttemptAt { get; init; }
    public string NextDueAt { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public int FailureCount { get; init; }
    public string? RetryAfter { get; init; }
    public Guid? OperationId { get; init; }
    public string? Reason { get; init; }
}

/// <summary>How many calendar rows there are, how many are overdue and how many fall due within seven days.</summary>
public sealed class EnrichmentRefreshSummaryRow
{
    public int TotalCount { get; init; }
    public int OverdueCount { get; init; }
    public int DueNextSevenDaysCount { get; init; }
}

/// <summary>
/// Blueprint for the durable enrichment refresh calendar. Every method takes the caller's connection, opens none and begins no
/// transaction; the methods that take a transaction run inside the one <c>EnrichmentRefreshScheduleService</c> opens through the
/// write queue, in the order it calls them. Which people and works belong on the calendar, how soon each is due and what is queued
/// is decided by the service, never here.
/// </summary>
public static class EnrichmentRefreshScheduleRepository
{
    /// <summary>The calendar rows matching the filters, soonest due first.</summary>
    public static List<EnrichmentRefreshScheduleRow> QueryScheduleRows(IDbConnection conn, string? entityType, string? status, int limit)
    {
        return conn.Query<EnrichmentRefreshScheduleRow>(
            """
            SELECT schedule.entity_type AS EntityType,
                   schedule.entity_id AS EntityId,
                   COALESCE(person.name, title.value, schedule.entity_type) AS EntityName,
                   schedule.stage AS Stage,
                   schedule.provider_id AS ProviderId,
                   schedule.policy_key AS PolicyKey,
                   schedule.interval_days AS IntervalDays,
                   schedule.last_success_at AS LastSuccessAt,
                   schedule.last_attempt_at AS LastAttemptAt,
                   schedule.next_due_at AS NextDueAt,
                   schedule.status AS Status,
                   schedule.failure_count AS FailureCount,
                   schedule.retry_after AS RetryAfter,
                   schedule.operation_id AS OperationId,
                   schedule.reason AS Reason
            FROM enrichment_refresh_schedule schedule
            LEFT JOIN persons person
                ON schedule.entity_type = 'Person' AND person.id = schedule.entity_id
            LEFT JOIN canonical_values title
                ON title.entity_id = schedule.entity_id AND title.key = 'title'
            WHERE (@entityType IS NULL OR schedule.entity_type = @entityType COLLATE NOCASE)
              AND (@status IS NULL OR schedule.status = @status COLLATE NOCASE)
            ORDER BY schedule.next_due_at, EntityName COLLATE NOCASE
            LIMIT @limit;
            """,
            new
            {
                entityType,
                status,
                limit,
            }).AsList();
    }

    /// <summary>The counts of the calendar rows matching the filters.</summary>
    public static EnrichmentRefreshSummaryRow QueryScheduleSummary(
        IDbConnection conn, string? entityType, string? status, string now, string sevenDays)
    {
        return conn.QuerySingle<EnrichmentRefreshSummaryRow>(
            """
            SELECT COUNT(*) AS TotalCount,
                   SUM(CASE WHEN next_due_at <= @now THEN 1 ELSE 0 END) AS OverdueCount,
                   SUM(CASE WHEN next_due_at > @now AND next_due_at <= @sevenDays THEN 1 ELSE 0 END) AS DueNextSevenDaysCount
            FROM enrichment_refresh_schedule
            WHERE (@entityType IS NULL OR entity_type = @entityType COLLATE NOCASE)
              AND (@status IS NULL OR status = @status COLLATE NOCASE);
            """,
            new
            {
                entityType,
                status,
                now,
                sevenDays,
            });
    }

    /// <summary>The calendar row of one person or work, or null.</summary>
    public static EnrichmentRefreshScheduleRow? QueryScheduleForEntity(IDbConnection conn, string entityType, Guid entityId)
    {
        return conn.QueryFirstOrDefault<EnrichmentRefreshScheduleRow>(
            """
            SELECT schedule.entity_type AS EntityType,
                   schedule.entity_id AS EntityId,
                   COALESCE(person.name, title.value, schedule.entity_type) AS EntityName,
                   schedule.stage AS Stage,
                   schedule.provider_id AS ProviderId,
                   schedule.policy_key AS PolicyKey,
                   schedule.interval_days AS IntervalDays,
                   schedule.last_success_at AS LastSuccessAt,
                   schedule.last_attempt_at AS LastAttemptAt,
                   schedule.next_due_at AS NextDueAt,
                   schedule.status AS Status,
                   schedule.failure_count AS FailureCount,
                   schedule.retry_after AS RetryAfter,
                   schedule.operation_id AS OperationId,
                   schedule.reason AS Reason
            FROM enrichment_refresh_schedule schedule
            LEFT JOIN persons person
                ON schedule.entity_type = 'Person' AND person.id = schedule.entity_id
            LEFT JOIN canonical_values title
                ON title.entity_id = schedule.entity_id AND title.key = 'title'
            WHERE schedule.entity_type = @entityType COLLATE NOCASE
              AND schedule.entity_id = @entityId
            LIMIT 1;
            """,
            new { entityType, entityId });
    }

    /// <summary>The work with this id, or the work of the file with this id, or null.</summary>
    public static EnrichmentRefreshTarget? QueryWorkTarget(IDbConnection conn, Guid entityId)
    {
        return conn.QueryFirstOrDefault<EnrichmentRefreshTarget>(
            """
            SELECT work.id AS EntityId,
                   work.media_type AS MediaType,
                   'Work' AS EntityType
            FROM works work
            WHERE work.id = @entityId

            UNION ALL

            SELECT work.id AS EntityId,
                   work.media_type AS MediaType,
                   'Work' AS EntityType
            FROM media_assets asset
            INNER JOIN editions edition ON edition.id = asset.edition_id
            INNER JOIN works work ON work.id = edition.work_id
            WHERE asset.id = @entityId
            LIMIT 1;
            """,
            new { entityId });
    }

    /// <summary>The people with a Wikidata id that are not on the calendar yet, or whose enrichment is newer than the calendar knows.</summary>
    public static List<EnrichmentRefreshSeed> QueryPeopleToSeed(IDbConnection conn, IDbTransaction tx)
    {
        return conn.Query<EnrichmentRefreshSeed>(
            """
            SELECT person.id AS EntityId, person.enriched_at AS LastSuccessAt, person.created_at AS CreatedAt
            FROM persons person
            LEFT JOIN enrichment_refresh_schedule schedule
              ON schedule.entity_type = 'Person'
             AND schedule.entity_id = person.id
             AND schedule.stage = 'people'
             AND schedule.provider_id = 'wikidata'
            WHERE person.wikidata_qid IS NOT NULL
              AND TRIM(person.wikidata_qid) <> ''
              AND (schedule.entity_id IS NULL
                   OR schedule.policy_key <> 'people.default'
                   OR (person.enriched_at IS NOT NULL
                       AND (schedule.last_success_at IS NULL OR person.enriched_at > schedule.last_success_at)));
            """, transaction: tx).AsList();
    }

    /// <summary>The works with a Wikidata id that are not on the calendar yet, or whose enrichment is newer than the calendar knows.</summary>
    public static List<EnrichmentRefreshSeed> QueryWorksToSeed(
        IDbConnection conn,
        IDbTransaction tx,
        string now,
        string discoveryCapability,
        string discoveryVersion,
        string structuredPolicy)
    {
        return conn.Query<EnrichmentRefreshSeed>(
            """
            SELECT work.id AS EntityId,
                   CASE WHEN EXISTS (
                       SELECT 1
                       FROM entity_capability_states discovery
                       WHERE discovery.entity_id = work.id
                         AND discovery.capability_id = @discoveryCapability
                         AND discovery.capability_version = @discoveryVersion
                         AND discovery.status IN ('succeeded', 'no_result')
                   ) THEN enriched.value ELSE NULL END AS LastSuccessAt,
                   @now AS CreatedAt
            FROM works work
            INNER JOIN canonical_values qid
                ON qid.entity_id = work.id AND qid.key = 'wikidata_qid'
            LEFT JOIN canonical_values enriched
                ON enriched.entity_id = work.id AND enriched.key = 'stage3_enriched_at'
            LEFT JOIN enrichment_refresh_schedule schedule
                ON schedule.entity_type = 'Work'
               AND schedule.entity_id = work.id
               AND schedule.stage = 'universe'
               AND schedule.provider_id = 'wikidata'
            WHERE TRIM(qid.value) <> ''
              AND work.is_catalog_only = 0
              AND (schedule.entity_id IS NULL
                   OR schedule.policy_key <> @structuredPolicy
                   OR (enriched.value IS NOT NULL
                       AND (schedule.last_success_at IS NULL OR enriched.value > schedule.last_success_at)));
            """, new
            {
                now,
                discoveryCapability,
                discoveryVersion,
                structuredPolicy,
            }, tx).AsList();
    }

    /// <summary>Makes every refresh that was queued more than a day ago and never observed to finish eligible for a retry.</summary>
    public static void ReleaseStaleQueuedRows(IDbConnection conn, IDbTransaction tx, string now, string staleAttempt)
    {
        conn.Execute(
            """
            UPDATE enrichment_refresh_schedule
            SET status = 'Scheduled',
                failure_count = failure_count + 1,
                retry_after = @now,
                next_due_at = @now,
                reason = 'Queue completion was not observed; eligible for retry',
                updated_at = @now
            WHERE status = 'Queued'
              AND last_attempt_at < @staleAttempt
              AND (last_success_at IS NULL OR last_success_at < last_attempt_at);
            """,
            new
            {
                now,
                staleAttempt,
            }, tx);
    }

    /// <summary>The person with this id when it has a Wikidata id, or null.</summary>
    public static EnrichmentRefreshSeed? QueryPersonSeed(IDbConnection conn, IDbTransaction tx, Guid entityId)
    {
        return conn.QueryFirstOrDefault<EnrichmentRefreshSeed>(
            """
            SELECT id AS EntityId, enriched_at AS LastSuccessAt, created_at AS CreatedAt
            FROM persons
            WHERE id = @entityId
              AND wikidata_qid IS NOT NULL
              AND TRIM(wikidata_qid) <> '';
            """,
            new { entityId }, tx);
    }

    /// <summary>The work with this id, or the work of the file with this id, when it has a Wikidata id, or null.</summary>
    public static EnrichmentRefreshSeed? QueryWorkSeed(
        IDbConnection conn,
        IDbTransaction tx,
        Guid entityId,
        string now,
        string discoveryCapability,
        string discoveryVersion)
    {
        return conn.QueryFirstOrDefault<EnrichmentRefreshSeed>(
            """
            SELECT work.id AS EntityId,
                   CASE WHEN EXISTS (
                       SELECT 1
                       FROM entity_capability_states discovery
                       WHERE discovery.entity_id = work.id
                         AND discovery.capability_id = @discoveryCapability
                         AND discovery.capability_version = @discoveryVersion
                         AND discovery.status IN ('succeeded', 'no_result')
                   ) THEN enriched.value ELSE NULL END AS LastSuccessAt,
                   @now AS CreatedAt
            FROM works work
            LEFT JOIN editions edition ON edition.work_id = work.id
            LEFT JOIN media_assets asset ON asset.edition_id = edition.id
            INNER JOIN canonical_values qid
                ON qid.entity_id = work.id AND qid.key = 'wikidata_qid'
            LEFT JOIN canonical_values enriched
                ON enriched.entity_id = work.id AND enriched.key = 'stage3_enriched_at'
            WHERE (work.id = @entityId OR asset.id = @entityId)
              AND TRIM(qid.value) <> ''
              AND work.is_catalog_only = 0
            LIMIT 1;
            """,
            new
            {
                entityId,
                now,
                discoveryCapability,
                discoveryVersion,
            }, tx);
    }

    /// <summary>Puts a person or work on the calendar, or brings its calendar row up to date.</summary>
    public static void UpsertSeed(
        IDbConnection conn,
        IDbTransaction tx,
        string entityType,
        Guid entityId,
        string stage,
        string provider,
        string policy,
        int intervalDays,
        string? lastSuccess,
        string nextDue,
        string updatedAt)
    {
        conn.Execute(
            """
            INSERT INTO enrichment_refresh_schedule
                (entity_type, entity_id, stage, provider_id, policy_key, interval_days,
                 last_success_at, next_due_at, status, updated_at)
            VALUES
                (@entityType, @entityId, @stage, @provider, @policy, @intervalDays,
                 @lastSuccess, @nextDue, 'Scheduled', @updatedAt)
            ON CONFLICT(entity_type, entity_id, stage, provider_id) DO UPDATE SET
                policy_key = excluded.policy_key,
                interval_days = excluded.interval_days,
                last_success_at = CASE
                    WHEN excluded.last_success_at IS NOT NULL
                         AND (enrichment_refresh_schedule.last_success_at IS NULL
                              OR excluded.last_success_at > enrichment_refresh_schedule.last_success_at)
                    THEN excluded.last_success_at
                    ELSE enrichment_refresh_schedule.last_success_at
                END,
                next_due_at = CASE
                    WHEN enrichment_refresh_schedule.policy_key <> excluded.policy_key
                    THEN excluded.next_due_at
                    WHEN excluded.last_success_at IS NOT NULL
                         AND (enrichment_refresh_schedule.last_success_at IS NULL
                              OR excluded.last_success_at > enrichment_refresh_schedule.last_success_at)
                    THEN excluded.next_due_at
                    ELSE enrichment_refresh_schedule.next_due_at
                END,
                status = CASE
                    WHEN enrichment_refresh_schedule.policy_key <> excluded.policy_key
                    THEN 'Scheduled'
                    WHEN excluded.last_success_at IS NOT NULL
                         AND enrichment_refresh_schedule.last_attempt_at IS NOT NULL
                         AND excluded.last_success_at >= enrichment_refresh_schedule.last_attempt_at
                    THEN 'Scheduled'
                    ELSE enrichment_refresh_schedule.status
                END,
                updated_at = excluded.updated_at;
            """,
            new
            {
                entityType,
                entityId,
                stage,
                provider,
                policy,
                intervalDays,
                lastSuccess,
                nextDue,
                updatedAt,
            }, tx);
    }

    /// <summary>Marks the calendar row of a person or work as queued, with the operation and the reason.</summary>
    public static int MarkQueued(
        IDbConnection conn,
        IDbTransaction tx,
        string entityType,
        Guid entityId,
        Guid? operationId,
        string reason,
        string now)
    {
        return conn.Execute(
            """
            UPDATE enrichment_refresh_schedule
            SET status = 'Queued', last_attempt_at = @now, operation_id = @operationId,
                reason = @reason, updated_at = @now
            WHERE entity_type = @entityType COLLATE NOCASE AND entity_id = @entityId;
            """,
            new { entityType, entityId, operationId, reason, now }, tx);
    }
}
