using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Jobs;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>
/// SQLite implementation of <see cref="IIdentityJobRepository"/>.
/// Manages durable identity pipeline jobs that survive engine restarts.
/// </summary>
public sealed class IdentityJobRepository : IIdentityJobRepository, ILeasedBridgeJobRepository, IRetailLeaseStore
{
    private readonly IDatabaseConnection _db;
    private readonly FolderFirstCheckSignal? _firstCheckSignal;

    /// <param name="db">The data store.</param>
    /// <param name="firstCheckSignal">Woken when a file's outcome is counted for a folder that is being checked (Library setup spec D35).</param>
    public IdentityJobRepository(IDatabaseConnection db, FolderFirstCheckSignal? firstCheckSignal = null)
    {
        _db = db;
        _firstCheckSignal = firstCheckSignal;
    }

    public Task CreateAsync(IdentityJob job, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // The part files of one audiobook recording share one identity job. It belongs to the lead part (the
        // lowest part number, then the first path), not to whichever part finished ingesting first: a later,
        // lower part takes over a sibling's job while that job still waits for its first lease. Taking over
        // and creating run in one write, so two parts arriving together cannot both miss the other's job.
        var sql = $"""
            UPDATE identity_jobs
            SET    entity_id = @EntityId,
                   updated_at = @UpdatedAt
            WHERE  @MediaType = 'Audiobooks'
              AND  pass = @Pass
              AND  state = 'Queued'
              AND  lease_owner IS NULL
              AND  entity_id IN (
                  SELECT sibling.id
                  FROM   media_assets current_asset
                  JOIN   editions current_edition ON current_edition.id = current_asset.edition_id
                  JOIN   works recording ON recording.id = current_edition.work_id
                  JOIN   editions sibling_edition ON sibling_edition.work_id = recording.id
                  JOIN   media_assets sibling ON sibling.edition_id = sibling_edition.id
                  WHERE  current_asset.id = @EntityId
                    AND  sibling.id != @EntityId
                    AND  recording.parent_key LIKE 'source-folder:%'
                    AND  ({AudiobookPartOrderSql("current_asset")}) < ({AudiobookPartOrderSql("sibling")})
              );

            INSERT OR IGNORE INTO identity_jobs
                (id, entity_id, entity_type, media_type,
                 state, pass, attempt_count, poison_attempt_count, last_outcome_category, lease_owner, lease_expires_at,
                 selected_candidate_id, resolved_qid, last_error, next_retry_at,
                 created_at, updated_at)
            SELECT
                @Id, @EntityId, @EntityType, @MediaType,
                @State, @Pass, @AttemptCount, @PoisonAttemptCount, @LastOutcomeCategory, @LeaseOwner, @LeaseExpiresAt,
                @SelectedCandidateId, @ResolvedQid, @LastError, @NextRetryAt,
                @CreatedAt, @UpdatedAt
            WHERE NOT EXISTS (
                SELECT 1
                FROM   identity_jobs
                WHERE  entity_id = @EntityId
                  AND  pass = @Pass
                  AND  state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview')
            ) AND NOT EXISTS (
                SELECT 1 FROM identity_jobs sibling
                JOIN media_assets sa ON sa.id=sibling.entity_id
                JOIN editions se ON se.id=sa.edition_id
                JOIN editions current_edition ON current_edition.work_id=se.work_id
                JOIN media_assets current_asset ON current_asset.edition_id=current_edition.id
                JOIN works recording ON recording.id=se.work_id
                WHERE @MediaType='Audiobooks' AND current_asset.id=@EntityId
                  AND sibling.entity_id!=@EntityId AND recording.parent_key LIKE 'source-folder:%'
            );
            """;
        var parameters = new
        {
            job.Id,
            job.EntityId,
            job.EntityType,
            job.MediaType,
            job.State,
            job.Pass,
            job.AttemptCount,
            job.PoisonAttemptCount,
            job.LastOutcomeCategory,
            job.LeaseOwner,
            LeaseExpiresAt = job.LeaseExpiresAt?.ToString("O"),
            job.SelectedCandidateId,
            job.ResolvedQid,
            job.LastError,
            NextRetryAt = job.NextRetryAt?.ToString("O"),
            CreatedAt = job.CreatedAt.ToString("O"),
            UpdatedAt = job.UpdatedAt.ToString("O"),
        };
        return _db.ExecuteWriteAsync((conn, tx, innerCt) => conn.Execute(sql, parameters, tx), ct);
    }

    /// <summary>Row value ordering an audiobook part asset: its part number, then its path.</summary>
    private static string AudiobookPartOrderSql(string assetAlias) => $"""
        COALESCE((SELECT CAST(part.value AS INTEGER) FROM canonical_values part
                  WHERE part.entity_id = {assetAlias}.id AND part.key = 'audiobook_part_number'), 2147483647),
        COALESCE({assetAlias}.file_path_root, '')
        """;

    /// <summary>
    /// A job is not leased while its file is in a folder whose first check has paused it (Library setup spec D35): most of the folder's
    /// first files did not match, and nothing more of it is identified until an administrator chooses. A folder that is only being
    /// checked is identified as normal. When no folder is paused the subquery finds no row in the small index and costs nothing.
    /// </summary>
    private static readonly string PausedFolderSql = $"""
        EXISTS (
            SELECT 1
            FROM   folder_first_checks paused_check
            WHERE  paused_check.state = 'paused'
              AND  EXISTS (
                       SELECT 1
                       FROM   media_assets paused_asset
                       WHERE  paused_asset.id = identity_jobs.entity_id
                         AND  COALESCE(NULLIF(paused_asset.library_id, ''), paused_check.library_id) = paused_check.library_id
                         AND  {FolderPathSql.InFolder("paused_asset.file_path_root", "paused_check")}))
        """;

    /// <summary>
    /// A recording's job is not leased while some of its part files have not been registered yet (fewer part
    /// assets than the folder's part count), so the lead part has carried the job before identification starts.
    /// A part that never arrives (unreadable, removed) holds the recording back only until
    /// <see cref="IncompleteRecordingHold"/> has passed since the job was created.
    /// </summary>
    private const string IncompleteAudiobookRecordingSql = """
        identity_jobs.media_type = 'Audiobooks'
        AND identity_jobs.state = 'Queued'
        AND identity_jobs.created_at > @incompleteRecordingCutoff
        AND EXISTS (
            SELECT 1
            FROM   media_assets job_asset
            JOIN   editions job_edition ON job_edition.id = job_asset.edition_id
            JOIN   works recording ON recording.id = job_edition.work_id
            JOIN   canonical_values part_count ON part_count.entity_id = job_asset.id
                                              AND part_count.key = 'audiobook_part_count'
            WHERE  job_asset.id = identity_jobs.entity_id
              AND  recording.parent_key LIKE 'source-folder:%'
              AND  CAST(part_count.value AS INTEGER) > (
                       SELECT COUNT(*)
                       FROM   editions part_edition
                       JOIN   media_assets part_asset ON part_asset.edition_id = part_edition.id
                       WHERE  part_edition.work_id = recording.id))
        """;

    internal static readonly TimeSpan IncompleteRecordingHold = TimeSpan.FromMinutes(10);

    // Files that stop being Unmatched when a person matches the book of @EntityId (a file): the book's other files, and files covering it.
    // A file covering other books as well stays until each of those has a job that got past the retail lookup with a match.
    private const string UnmatchedClearedByMatchSql = """
        DELETE FROM unmatched_assets
        WHERE asset_id IN (
                SELECT woa.asset_id
                FROM   work_owned_assets woa
                WHERE  woa.work_id IN (SELECT work_id FROM work_owned_assets WHERE asset_id = @EntityId))
          AND NOT EXISTS (
                SELECT 1
                FROM   work_owned_assets other
                WHERE  other.asset_id = unmatched_assets.asset_id
                  AND  other.is_covered = 1
                  AND  other.work_id NOT IN (SELECT work_id FROM work_owned_assets WHERE asset_id = @EntityId)
                  AND  NOT EXISTS (
                        SELECT 1
                        FROM   identity_jobs j
                        JOIN   work_owned_assets own ON own.asset_id = j.entity_id
                        WHERE  own.work_id = other.work_id
                          AND  j.state NOT IN ('Queued', 'RetailSearching', 'RetailNoMatch', 'Failed')));
        """;

    public Task<Guid> CreateOrResumeUserResolutionAsync(IdentityJob job, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return _db.ExecuteWriteAsync((conn, tx, innerCt) =>
        {
            innerCt.ThrowIfCancellationRequested();
            // A person choosing the match ends the file's Unmatched state.
            conn.Execute("DELETE FROM unmatched_assets WHERE asset_id = @EntityId;", new { job.EntityId }, tx);
            // The match belongs to the book, not to the one file it was saved on: every other file of that book, and a folder-level file
            // covering several books, leave Unmatched too, the folder-level one only once each book it covers has a match.
            conn.Execute(UnmatchedClearedByMatchSql, new { job.EntityId }, tx);
            var activeJobId = conn.QueryFirstOrDefault<Guid?>("""
                SELECT id
                FROM identity_jobs
                WHERE entity_id = @EntityId
                  AND pass = @Pass
                  AND state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview')
                ORDER BY updated_at DESC, created_at DESC
                LIMIT 1;
                """, new { job.EntityId, job.Pass }, tx);

            if (activeJobId.HasValue)
            {
                conn.Execute("""
                    UPDATE identity_jobs
                    SET entity_type          = @EntityType,
                        media_type           = @MediaType,
                        state                = @State,
                        selected_candidate_id = @SelectedCandidateId,
                        resolved_qid         = @ResolvedQid,
                        last_error           = NULL,
                        next_retry_at        = NULL,
                        lease_owner          = NULL,
                        lease_expires_at     = NULL,
                        updated_at           = @UpdatedAt
                    WHERE id = @Id;
                    """, new
                {
                    Id = activeJobId.Value,
                    job.EntityType,
                    job.MediaType,
                    job.State,
                    job.SelectedCandidateId,
                    job.ResolvedQid,
                    UpdatedAt = DateTimeOffset.UtcNow.ToString("O"),
                }, tx);
                return activeJobId.Value;
            }

            conn.Execute("""
                INSERT INTO identity_jobs
                    (id, entity_id, entity_type, media_type,
                     state, pass, attempt_count, poison_attempt_count, last_outcome_category, lease_owner, lease_expires_at,
                     selected_candidate_id, resolved_qid, last_error, next_retry_at,
                     created_at, updated_at)
                VALUES
                    (@Id, @EntityId, @EntityType, @MediaType,
                     @State, @Pass, @AttemptCount, @PoisonAttemptCount, @LastOutcomeCategory, NULL, NULL,
                     @SelectedCandidateId, @ResolvedQid, NULL, NULL,
                     @CreatedAt, @UpdatedAt);
                """, new
            {
                job.Id,
                job.EntityId,
                job.EntityType,
                job.MediaType,
                job.State,
                job.Pass,
                job.AttemptCount,
                job.PoisonAttemptCount,
                job.LastOutcomeCategory,
                job.SelectedCandidateId,
                job.ResolvedQid,
                CreatedAt = job.CreatedAt.ToString("O"),
                UpdatedAt = job.UpdatedAt.ToString("O"),
            }, tx);
            return job.Id;
        }, ct);
    }

    public Task<IdentityJob?> GetByEntityAsync(Guid entityId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var row = conn.QueryFirstOrDefault<IdentityJobRow>(
            SelectSql + """
             WHERE entity_id = @entityId OR entity_id IN (
                 SELECT sibling.id FROM media_assets current
                 JOIN editions ce ON ce.id = current.edition_id
                 JOIN works w ON w.id = ce.work_id
                 JOIN editions se ON se.work_id = w.id
                 JOIN media_assets sibling ON sibling.edition_id = se.id
                 WHERE current.id = @entityId AND w.media_type = 'Audiobooks'
                   AND w.parent_key LIKE 'source-folder:%' AND w.work_kind != 'parent'
             )
             ORDER BY CASE
                          WHEN state IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview') THEN 1
                          ELSE 0
                      END,
                      updated_at DESC,
                      created_at DESC
             LIMIT 1;
            """,
            new { entityId });
        return Task.FromResult(row is null ? null : MapRow(row));
    }

    public Task<IdentityJob?> GetByIdAsync(Guid jobId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var row = conn.QueryFirstOrDefault<IdentityJobRow>(SelectSql + " WHERE id = @jobId LIMIT 1;",
            new { jobId });
        return Task.FromResult(row is null ? null : MapRow(row));
    }

    public bool SupportsMediaTypeLeaseFilter => true;

    public Task<bool> RenewRetailLeaseAsync(Guid id, string owner, TimeSpan duration, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return _db.ExecuteWriteAsync((conn, tx, _) =>
        {
            var now = DateTimeOffset.UtcNow;
            return conn.Execute("""
                UPDATE identity_jobs SET lease_expires_at = @expires
                WHERE id = @id AND lease_owner = @owner AND lease_expires_at > @now
                  AND state IN ('Queued','RetailSearching');
                """, new { id, owner, now = now.ToString("O"), expires = now.Add(duration).ToString("O") }, tx) == 1;
        }, ct);
    }

    public Task<IReadOnlyList<IdentityJob>> LeaseNextAsync(
        string workerName,
        IReadOnlyList<IdentityJobState> states,
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken ct = default)
        => LeaseNextAsync(workerName, states, batchSize, leaseDuration, null, null, ct);

    public Task<IReadOnlyList<IdentityJob>> LeaseNextAsync(
        string workerName,
        IReadOnlyList<IdentityJobState> states,
        int batchSize,
        TimeSpan leaseDuration,
        IReadOnlyList<string>? onlyMediaTypes,
        IReadOnlyList<string>? exceptMediaTypes,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var now = DateTimeOffset.UtcNow.ToString("O");
        var leaseExpiry = DateTimeOffset.UtcNow.Add(leaseDuration).ToString("O");
        // Build IN clause from enum values (safe — not user input).
        var stateList = string.Join(", ", states.Select(s => $"'{s}'"));
        // Media type names are enum names from code, never user input.
        var mediaTypeFilter = string.Empty;
        if (onlyMediaTypes is { Count: > 0 })
        {
            mediaTypeFilter += $" AND media_type IN ({string.Join(", ", onlyMediaTypes.Select(t => $"'{t.Replace("'", string.Empty)}'"))})";
        }

        if (exceptMediaTypes is { Count: > 0 })
        {
            mediaTypeFilter += $" AND media_type NOT IN ({string.Join(", ", exceptMediaTypes.Select(t => $"'{t.Replace("'", string.Empty)}'"))})";
        }

        var sql = $"""
            UPDATE identity_jobs
            SET    lease_owner = CASE WHEN state = 'RetailMatchedNeedsReview'
                                      THEN @workerName || '/review' ELSE @workerName END,
                   lease_expires_at = @leaseExpiry,
                   updated_at = @now
            WHERE  id IN (
                -- Fair between media types: the oldest job of each type first, then the second oldest of each, and so on, so
                -- a slow or crowded type (900 music tracks) cannot keep films, TV and books at the back of one line.
                SELECT id FROM (
                    SELECT id, created_at,
                           ROW_NUMBER() OVER (PARTITION BY media_type ORDER BY created_at ASC) AS type_rank
                    FROM   identity_jobs
                    WHERE  state IN ({stateList})
                      AND  (lease_owner IS NULL OR lease_expires_at < @now)
                      AND  (next_retry_at IS NULL OR next_retry_at <= @now){mediaTypeFilter}
                      AND  NOT ({IncompleteAudiobookRecordingSql})
                      AND  NOT ({PausedFolderSql})
                )
                ORDER BY type_rank ASC, created_at ASC
                LIMIT  @batchSize
            )
            RETURNING id              AS Id,
                      entity_id       AS EntityId,
                      entity_type     AS EntityType,
                      media_type      AS MediaType,
                      state           AS State,
                      pass            AS Pass,
                      attempt_count   AS AttemptCount,
                      poison_attempt_count AS PoisonAttemptCount,
                      last_outcome_category AS LastOutcomeCategory,
                      lease_owner     AS LeaseOwner,
                      lease_expires_at AS LeaseExpiresAt,
                      selected_candidate_id AS SelectedCandidateId,
                      resolved_qid    AS ResolvedQid,
                      last_error      AS LastError,
                      next_retry_at   AS NextRetryAt,
                      created_at      AS CreatedAt,
                      updated_at      AS UpdatedAt;
            """;

        using var conn = _db.CreateConnection();
        var incompleteRecordingCutoff = DateTimeOffset.UtcNow.Subtract(IncompleteRecordingHold).ToString("O");
        var rows = conn.Query<IdentityJobRow>(sql, new
        {
            workerName,
            leaseExpiry,
            now,
            batchSize,
            incompleteRecordingCutoff,
        });
        return Task.FromResult<IReadOnlyList<IdentityJob>>(rows.Select(MapRow).ToList());
    }

    public Task UpdateStateAsync(Guid jobId, IdentityJobState newState, string? error = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var preserveLease = newState is
            IdentityJobState.RetailSearching or
            IdentityJobState.BridgeSearching or
            IdentityJobState.Hydrating;

        // A job that reaches its outcome has its own result: a provider outage or timeout it retried past
        // earlier is history, and whether one happened depends on load, not on what the Library decided.
        var finished = newState is
            IdentityJobState.Ready or
            IdentityJobState.ReadyWithoutUniverse or
            IdentityJobState.RetailNoMatch or
            IdentityJobState.QidNoMatch or
            IdentityJobState.QidNeedsReview;

        using var conn = _db.CreateConnection();
        conn.Execute("""
            UPDATE identity_jobs
            SET    state            = @state,
                   last_error       = @error,
                   last_outcome_category = CASE WHEN @finished = 1 THEN NULL ELSE last_outcome_category END,
                   lease_owner      = CASE WHEN @preserveLease = 1 THEN lease_owner ELSE NULL END,
                   lease_expires_at = CASE WHEN @preserveLease = 1 THEN lease_expires_at ELSE NULL END,
                   attempt_count    = attempt_count + @attemptIncrement,
                   updated_at       = @now
            WHERE  id = @jobId;
            """,
            new
            {
                jobId,
                state = newState.ToString(),
                error,
                finished = finished ? 1 : 0,
                preserveLease = preserveLease ? 1 : 0,
                attemptIncrement = preserveLease ? 1 : 0,
                now = DateTimeOffset.UtcNow.ToString("O"),
            });

        // A file whose retail lookup has an outcome counts toward the first check of the folder it is in (a folder added just now).
        var firstCheckOutcome = newState switch
        {
            IdentityJobState.RetailMatched => FolderFirstCheckOutcomes.Matched,
            IdentityJobState.RetailMatchedNeedsReview => FolderFirstCheckOutcomes.NeedsReview,
            IdentityJobState.RetailNoMatch => FolderFirstCheckOutcomes.Unmatched,
            _ => null,
        };
        if (firstCheckOutcome is not null && RecordFirstCheckOutcome(conn, jobId, firstCheckOutcome))
        {
            _firstCheckSignal?.Signal();
        }

        // A job that moves past the retail lookup without ending in no-match found its file a match (or sent it to a person to confirm),
        // so the file is no longer Unmatched. Queued and RetailSearching are a retry in progress, and Failed is not a match.
        if (newState is not (IdentityJobState.Queued or IdentityJobState.RetailSearching or IdentityJobState.RetailNoMatch or IdentityJobState.Failed))
        {
            ClearUnmatchedForJob(conn, jobId);
        }

        return Task.CompletedTask;
    }

    /// <summary>Counts the job's file (the job's entity is the asset, or the work whose files it covers) in the first check of its folder.</summary>
    private static bool RecordFirstCheckOutcome(Microsoft.Data.Sqlite.SqliteConnection conn, Guid jobId, string outcome)
    {
        var entityId = conn.ExecuteScalar<Guid?>("SELECT entity_id FROM identity_jobs WHERE id = @jobId;", new { jobId });
        return entityId is { } id && FolderFirstCheckRepository.RecordOutcome(conn, id, outcome);
    }

    /// <summary>Removes the Unmatched mark of the job's file (the job's entity is the asset, or the work whose files it covers).</summary>
    private static void ClearUnmatchedForJob(Microsoft.Data.Sqlite.SqliteConnection conn, Guid jobId) =>
        conn.Execute("""
            DELETE FROM unmatched_assets
            WHERE asset_id = (SELECT entity_id FROM identity_jobs WHERE id = @jobId)
               OR asset_id IN (SELECT ma.id
                               FROM   media_assets ma
                               JOIN   editions e ON e.id = ma.edition_id
                               WHERE  e.work_id = (SELECT entity_id FROM identity_jobs WHERE id = @jobId));
            """,
            new { jobId });

    public Task ScheduleRetryAsync(Guid jobId, IdentityJobState retryState, DateTimeOffset nextRetryAt, string error, CancellationToken ct = default)
        => ScheduleRetryForOutcomeAsync(
            jobId,
            retryState,
            nextRetryAt,
            error,
            BackgroundJobOutcomeCategory.ContentFailure,
            ct);

    public Task ScheduleRetryForOutcomeAsync(
        Guid jobId,
        IdentityJobState retryState,
        DateTimeOffset nextRetryAt,
        string error,
        BackgroundJobOutcomeCategory category,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var policy = BackgroundJobOutcomePolicy.For(category);
        using var conn = _db.CreateConnection();
        conn.Execute("""
            UPDATE identity_jobs
            SET    state            = @state,
                   last_error       = @error,
                   next_retry_at    = @nextRetryAt,
                   lease_owner      = NULL,
                   lease_expires_at = NULL,
                   attempt_count    = attempt_count + 1,
                   poison_attempt_count = poison_attempt_count + @poisonIncrement,
                   last_outcome_category = @category,
                   updated_at       = @now
            WHERE  id = @jobId;
            """,
            new
            {
                jobId,
                state = retryState.ToString(),
                error,
                poisonIncrement = policy.ConsumesPoisonBudget ? 1 : 0,
                category = category.ToString(),
                nextRetryAt = nextRetryAt.ToString("O"),
                now = DateTimeOffset.UtcNow.ToString("O"),
            });
        return Task.CompletedTask;
    }

    public Task MarkDeadLetteredAsync(Guid jobId, string error, CancellationToken ct = default)
        => MarkDeadLetteredForOutcomeAsync(
            jobId,
            error,
            BackgroundJobOutcomeCategory.ContentFailure,
            ct);

    public Task MarkDeadLetteredForOutcomeAsync(
        Guid jobId,
        string error,
        BackgroundJobOutcomeCategory category,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var policy = BackgroundJobOutcomePolicy.For(category);
        using var conn = _db.CreateConnection();
        conn.Execute("""
            UPDATE identity_jobs
            SET state = @state,
                last_error = @error,
                last_outcome_category = @category,
                poison_attempt_count = poison_attempt_count + @poisonIncrement,
                next_retry_at = NULL,
                lease_owner = NULL,
                lease_expires_at = NULL,
                updated_at = @now
            WHERE id = @jobId;
            """, new
        {
            jobId,
            state = IdentityJobState.Failed.ToString(),
            error,
            category = category.ToString(),
            poisonIncrement = policy.ConsumesPoisonBudget ? 1 : 0,
            now = DateTimeOffset.UtcNow.ToString("O"),
        });
        return Task.CompletedTask;
    }

    public Task SetSelectedCandidateAsync(Guid jobId, Guid candidateId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        conn.Execute("""
            UPDATE identity_jobs
            SET    selected_candidate_id = @candidateId,
                   updated_at           = @now
            WHERE  id = @jobId;
            """,
            new
            {
                jobId,
                candidateId,
                now = DateTimeOffset.UtcNow.ToString("O"),
            });
        return Task.CompletedTask;
    }

    public Task<bool> TryFinishBridgeAsync(IdentityJob reservation, WikidataBridgeCandidate? match, CancellationToken ct = default)
    {
        if (match is not null && match.JobId != reservation.Id)
        {
            throw new ArgumentException("Candidate belongs to a different job.", nameof(match));
        }

        return _db.ExecuteWriteAsync((conn, tx, token) =>
        {
            token.ThrowIfCancellationRequested();
            var changed = conn.Execute("""
                UPDATE identity_jobs
                SET state = @state, resolved_qid = @qid, lease_owner = NULL, lease_expires_at = NULL,
                    last_error = NULL, last_outcome_category = NULL, next_retry_at = NULL, updated_at = @now
                WHERE id = @id AND state = 'BridgeSearching' AND lease_owner = @owner AND lease_expires_at > @now;
                """, new
            {
                id = reservation.Id,
                owner = reservation.LeaseOwner,
                qid = match?.Qid,
                state = (match is null ? IdentityJobState.QidNoMatch : IdentityJobState.QidResolved).ToString(),
                now = DateTimeOffset.UtcNow.ToString("O"),
            }, tx);
            if (changed == 0)
            {
                return false;
            }

            if (match is not null)
            {
                WikidataCandidateRepository.Insert(conn, tx, [match]);
            }

            return true;
        }, ct);
    }

    public Task SetResolvedQidAsync(Guid jobId, string qid, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        conn.Execute("""
            UPDATE identity_jobs
            SET    resolved_qid = @qid,
                   updated_at   = @now
            WHERE  id = @jobId;
            """,
            new
            {
                jobId,
                qid,
                now = DateTimeOffset.UtcNow.ToString("O"),
            });
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IdentityJob>> GetStaleAsync(TimeSpan age, int limit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var cutoff = DateTimeOffset.UtcNow.Subtract(age).ToString("O");
        using var conn = _db.CreateConnection();
        var rows = conn.Query<IdentityJobRow>(
            SelectSql + """
                 WHERE state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview')
                   AND updated_at < @cutoff
                 ORDER BY updated_at ASC
                 LIMIT @limit;
                """,
            new { cutoff, limit });
        return Task.FromResult<IReadOnlyList<IdentityJob>>(rows.Select(MapRow).ToList());
    }

    public Task<int> ReclaimStuckJobsAsync(
        IdentityJobState processingState,
        TimeSpan stuckThreshold,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var resumeState = processingState switch
        {
            IdentityJobState.RetailSearching => IdentityJobState.Queued,
            IdentityJobState.BridgeSearching => IdentityJobState.RetailMatched,
            IdentityJobState.Hydrating => IdentityJobState.QidResolved,
            IdentityJobState.UniverseEnriching => IdentityJobState.QidResolved,
            _ => throw new ArgumentOutOfRangeException(
                nameof(processingState),
                processingState,
                "Only intermediate identity job states can be reclaimed."),
        };
        var cutoff = DateTimeOffset.UtcNow.Subtract(stuckThreshold).ToString("O");
        var now = DateTimeOffset.UtcNow.ToString("O");
        var processingStateName = processingState.ToString();
        using var conn = _db.CreateConnection();
        var affected = conn.Execute("""
            UPDATE identity_jobs
            SET    state            = 'Ready',
                   lease_owner      = NULL,
                   lease_expires_at = NULL,
                   last_error       = NULL,
                   last_outcome_category = NULL,
                   updated_at       = @now
            WHERE  state = 'UniverseEnriching'
              AND  @processingState = 'UniverseEnriching'
              AND  EXISTS (
                   SELECT 1
                   FROM canonical_values cv
                   WHERE cv.entity_id = identity_jobs.entity_id
                     AND cv.key = 'stage3_enhanced_at'
              );

            UPDATE identity_jobs
            SET    state            = 'QidResolved',
                   attempt_count    = 0,
                   next_retry_at    = NULL,
                   lease_owner      = NULL,
                   lease_expires_at = NULL,
                   last_error       = 'Recovered for Stage 3 artwork/enhancer retry',
                   updated_at       = @now
            WHERE  state = 'Failed'
              AND  @processingState = 'UniverseEnriching'
              AND  last_error = 'Stuck intermediate state exceeded retry limit'
              AND  EXISTS (
                   SELECT 1
                   FROM canonical_values cv
                   WHERE cv.entity_id = identity_jobs.entity_id
                     AND cv.key = 'wikidata_qid'
                     AND cv.value IS NOT NULL
                     AND cv.value <> ''
              )
              AND  EXISTS (
                   SELECT 1
                   FROM canonical_values cv
                   WHERE cv.entity_id = identity_jobs.entity_id
                     AND cv.key IN ('tmdb_id', 'tmdb_movie_id', 'tmdb_tv_id', 'tvdb_id', 'musicbrainz_id', 'musicbrainz_artist_id', 'musicbrainz_release_group_id')
                     AND cv.value IS NOT NULL
                     AND cv.value <> ''
              )
              AND  NOT EXISTS (
                   SELECT 1
                   FROM canonical_values cv
                   WHERE cv.entity_id = identity_jobs.entity_id
                     AND cv.key = 'stage3_enhanced_at'
              );

            UPDATE identity_jobs
            SET    state            = CASE WHEN state = 'BridgeSearching' AND lease_owner LIKE '%/review'
                                            THEN 'RetailMatchedNeedsReview' ELSE @resumeState END,
                   lease_owner      = NULL,
                   lease_expires_at = NULL,
                   last_error       = 'Reclaimed from stuck intermediate state',
                   updated_at       = @now
            WHERE  state = @processingState
              AND  (lease_owner IS NULL OR lease_expires_at < @now)
              AND  updated_at < @cutoff
              AND  poison_attempt_count < 5;

            UPDATE identity_jobs
            SET    state            = 'Failed',
                   lease_owner      = NULL,
                   lease_expires_at = NULL,
                   last_error       = 'Stuck intermediate state exceeded retry limit',
                   updated_at       = @now
            WHERE  state = @processingState
              AND  (lease_owner IS NULL OR lease_expires_at < @now)
              AND  updated_at < @cutoff
              AND  poison_attempt_count >= 5;
            """,
            new
            {
                cutoff,
                now,
                processingState = processingStateName,
                resumeState = resumeState.ToString(),
            });
        return Task.FromResult(affected);
    }

    public Task<int> RecoverInterruptedJobsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow.ToString("O");
        // Runs before workers start: even an unleased Stage 3 job may have been
        // waiting in the previous process's in-memory enrichment queue.
        return _db.ExecuteWriteAsync((conn, tx, _) => conn.Execute("""
            UPDATE identity_jobs
            SET    state = CASE state
                       WHEN 'RetailSearching' THEN 'Queued'
                       WHEN 'BridgeSearching' THEN CASE WHEN lease_owner LIKE '%/review'
                           THEN 'RetailMatchedNeedsReview' ELSE 'RetailMatched' END
                       WHEN 'Hydrating' THEN 'QidResolved'
                       WHEN 'UniverseEnriching' THEN 'QidResolved'
                       ELSE state
                   END,
                   lease_owner      = NULL,
                   lease_expires_at = NULL,
                   last_error       = 'Recovered after engine restart',
                   updated_at       = @now
            WHERE  state IN ('RetailSearching', 'BridgeSearching', 'Hydrating', 'UniverseEnriching')
               OR (lease_owner IS NOT NULL
                   AND state IN ('Queued', 'RetailMatched', 'RetailMatchedNeedsReview', 'QidResolved'));
            """,
            new { now }, transaction: tx), ct);
    }

    public Task<IReadOnlyList<IdentityJob>> GetByStateAsync(IdentityJobState state, int limit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rows = conn.Query<IdentityJobRow>(
            SelectSql + " WHERE state = @state ORDER BY created_at ASC LIMIT @limit;",
            new { state = state.ToString(), limit });
        return Task.FromResult<IReadOnlyList<IdentityJob>>(rows.Select(MapRow).ToList());
    }

    public Task<int> CountActiveAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var count = conn.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM identity_jobs WHERE state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview')");
        return Task.FromResult(count);
    }

    public Task ReleaseLeaseAsync(Guid jobId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        conn.Execute("""
            UPDATE identity_jobs
            SET    lease_owner      = NULL,
                   lease_expires_at = NULL,
                   updated_at       = @now
            WHERE  id = @jobId;
            """,
            new
            {
                jobId,
                now = DateTimeOffset.UtcNow.ToString("O"),
            });
        return Task.CompletedTask;
    }

    // ── Shared SELECT prefix ─────────────────────────────────────────────────

    private const string SelectSql = """
        SELECT id               AS Id,
               entity_id        AS EntityId,
               entity_type      AS EntityType,
               media_type       AS MediaType,
               state            AS State,
               pass             AS Pass,
               attempt_count    AS AttemptCount,
               poison_attempt_count AS PoisonAttemptCount,
               last_outcome_category AS LastOutcomeCategory,
               lease_owner      AS LeaseOwner,
               lease_expires_at AS LeaseExpiresAt,
               selected_candidate_id AS SelectedCandidateId,
               resolved_qid     AS ResolvedQid,
               last_error       AS LastError,
               next_retry_at    AS NextRetryAt,
               created_at       AS CreatedAt,
               updated_at       AS UpdatedAt
        FROM   identity_jobs
        """;

    // ── Private intermediate row type and mapper ─────────────────────────────

    private sealed class IdentityJobRow
    {
        public Guid Id { get; set; }
        public Guid EntityId { get; set; }
        public string EntityType { get; set; } = "";
        public string MediaType { get; set; } = "";
        public string State { get; set; } = "";
        public string Pass { get; set; } = "";
        public int AttemptCount { get; set; }
        public int PoisonAttemptCount { get; set; }
        public string? LastOutcomeCategory { get; set; }
        public string? LeaseOwner { get; set; }
        public string? LeaseExpiresAt { get; set; }
        public Guid? SelectedCandidateId { get; set; }
        public string? ResolvedQid { get; set; }
        public string? LastError { get; set; }
        public string? NextRetryAt { get; set; }
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
    }

    private static IdentityJob MapRow(IdentityJobRow r) => new()
    {
        Id = r.Id,
        EntityId = r.EntityId,
        EntityType = r.EntityType,
        MediaType = r.MediaType,
        State = r.State,
        Pass = r.Pass,
        AttemptCount = r.AttemptCount,
        PoisonAttemptCount = r.PoisonAttemptCount,
        LastOutcomeCategory = r.LastOutcomeCategory,
        LeaseOwner = r.LeaseOwner,
        LeaseExpiresAt = r.LeaseExpiresAt is not null ? DateTimeOffset.Parse(r.LeaseExpiresAt) : null,
        SelectedCandidateId = r.SelectedCandidateId,
        ResolvedQid = r.ResolvedQid,
        LastError = r.LastError,
        NextRetryAt = r.NextRetryAt is not null ? DateTimeOffset.Parse(r.NextRetryAt) : null,
        CreatedAt = DateTimeOffset.Parse(r.CreatedAt),
        UpdatedAt = DateTimeOffset.Parse(r.UpdatedAt),
    };
}
