using System.Globalization;
using Dapper;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

public sealed class PlaybackStateRepository
{
    private readonly IDatabaseConnection _db;

    public PlaybackStateRepository(IDatabaseConnection db)
    {
        _db = db;
    }

    public Task StoreInspectionAsync(
        Guid assetId,
        string sourceHash,
        long? fileSize,
        double? durationSecs,
        string? container,
        string? metadataJson,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        conn.Execute("""
            INSERT INTO playback_inspection_cache
                (asset_id, source_hash, inspected_at, file_size, duration_secs, container, metadata_json)
            VALUES
                (@assetId, @sourceHash, @inspectedAt, @fileSize, @durationSecs, @container, @metadataJson)
            ON CONFLICT(asset_id, source_hash) DO UPDATE SET
                inspected_at = excluded.inspected_at,
                file_size = excluded.file_size,
                duration_secs = excluded.duration_secs,
                container = excluded.container,
                metadata_json = excluded.metadata_json;
            """,
            new
            {
                assetId,
                sourceHash,
                inspectedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                fileSize,
                durationSecs,
                container,
                metadataJson,
            });

        return Task.CompletedTask;
    }

    public Task<string?> GetInspectionMetadataAsync(
        Guid assetId,
        string sourceHash,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var metadata = conn.QueryFirstOrDefault<string?>("""
            SELECT metadata_json
            FROM playback_inspection_cache
            WHERE asset_id = @assetId
              AND source_hash = @sourceHash
            LIMIT 1;
            """, new { assetId, sourceHash });
        return Task.FromResult(metadata);
    }

    public Task<IReadOnlyList<OfflineVariantDto>> ListOfflineVariantsAsync(
        Guid assetId,
        string sourceHash,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rows = conn.Query<OfflineVariantRow>("""
            SELECT id AS Id,
                   asset_id AS AssetId,
                   profile_key AS ProfileKey,
                   source_hash AS SourceHash,
                   display_name AS DisplayName,
                   status AS Status,
                   output_path AS OutputPath,
                   file_size AS FileSizeBytes,
                   container AS Container,
                   video_codec AS VideoCodec,
                   audio_codec AS AudioCodec,
                   width AS Width,
                   height AS Height,
                   bitrate_kbps AS BitrateKbps,
                   created_at AS CreatedAt,
                   expires_at AS ExpiresAt
            FROM offline_variants
            WHERE asset_id = @assetId
              AND source_hash = @sourceHash
              AND (@ownerProfileId IS NULL OR owner_profile_id = @ownerProfileId)
              AND (@ownerDeviceId IS NULL OR owner_device_id = @ownerDeviceId)
            ORDER BY created_at DESC;
            """,
            new { assetId, sourceHash, ownerProfileId, ownerDeviceId }).AsList();

        // An expired variant is gone as far as a client is concerned, whether or not the cleanup pass has removed it yet.
        var now = DateTimeOffset.UtcNow;
        return Task.FromResult<IReadOnlyList<OfflineVariantDto>>(
            rows.Where(row => !IsExpired(row.ExpiresAt, now)).Select(ToDto).ToList());
    }

    public Task<OfflineVariantFile?> GetOfflineVariantFileAsync(
        Guid assetId,
        Guid variantId,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var row = conn.QueryFirstOrDefault<VariantFileRow>("""
            SELECT output_path AS OutputPath,
                   status AS Status,
                   file_size AS FileSizeBytes,
                   expires_at AS ExpiresAt
            FROM offline_variants
            WHERE id = @variantId
              AND asset_id = @assetId
              AND (@ownerProfileId IS NULL OR owner_profile_id = @ownerProfileId)
              AND (@ownerDeviceId IS NULL OR owner_device_id = @ownerDeviceId)
            LIMIT 1;
            """,
            new { assetId, variantId, ownerProfileId, ownerDeviceId });

        // Expiry is enforced here too, so a download stops at expires_at even when cleanup is switched off or has not run yet.
        return Task.FromResult<OfflineVariantFile?>(row is null || IsExpired(row.ExpiresAt, DateTimeOffset.UtcNow)
            ? null
            : new OfflineVariantFile(row.OutputPath, row.Status, row.FileSizeBytes));
    }

    /// <summary>Every offline variant whose <c>expires_at</c> is at or before <paramref name="now"/>, whatever its status.</summary>
    public Task<IReadOnlyList<ExpiredOfflineVariant>> ListExpiredOfflineVariantsAsync(
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rows = conn.Query<ExpiredOfflineVariantRow>("""
            SELECT id AS Id, output_path AS OutputPath, file_size AS FileSizeBytes, expires_at AS ExpiresAt
            FROM offline_variants
            WHERE expires_at IS NOT NULL;
            """).AsList();

        // Parsed here rather than compared as text so every stored offset format is judged on the same clock.
        IReadOnlyList<ExpiredOfflineVariant> expired = rows
            .Where(row => ParseDate(row.ExpiresAt) is { } at && at <= now)
            .Select(row => new ExpiredOfflineVariant(row.Id, row.OutputPath, row.FileSizeBytes))
            .ToList();
        return Task.FromResult(expired);
    }

    /// <summary>
    /// Removes the variant row, any device list entry that still marks it as stored, and the completed encode job that
    /// produced it, in one transaction. Without the job a later request for the same variant would be answered with the
    /// finished job (queueing reuses completed jobs) and the variant could never be prepared again.
    /// </summary>
    public Task DeleteOfflineVariantAsync(Guid variantId, CancellationToken ct = default) =>
        _db.ExecuteWriteAsync((conn, tx, _) =>
        {
            conn.Execute("""
                DELETE FROM device_downloads WHERE variant_id = @variantId;
                DELETE FROM encode_jobs
                WHERE status = 'complete'
                  AND output_path IS NOT NULL
                  AND EXISTS (SELECT 1 FROM offline_variants v
                              WHERE v.id = @variantId AND v.asset_id = encode_jobs.asset_id AND v.output_path = encode_jobs.output_path
                                AND encode_jobs.owner_profile_id IS v.owner_profile_id
                                AND (encode_jobs.owner_device_id IS NULL OR encode_jobs.owner_device_id = v.owner_device_id));
                DELETE FROM offline_variants WHERE id = @variantId;
                """, new { variantId }, tx);
        }, ct);

    /// <summary>
    /// True when another offline variant that has not expired (any profile or device) points at the same file, so the
    /// file must stay when this variant is removed. Paths are compared without regard to case: a false "shared" only
    /// keeps a file a little longer, never deletes one that is in use.
    /// </summary>
    public Task<bool> IsFileUsedByAnotherLiveVariantAsync(
        Guid variantId,
        string outputPath,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var others = conn.Query<string?>(
            "SELECT expires_at FROM offline_variants WHERE id <> @variantId AND output_path = @outputPath COLLATE NOCASE;",
            new { variantId, outputPath }).AsList();
        return Task.FromResult(others.Any(expiresAt => !IsExpired(expiresAt, now)));
    }

    /// <summary>Where every offline variant's file lives, for the pass that sweeps leftover job folders.</summary>
    public Task<IReadOnlyList<string>> ListOfflineVariantOutputPathsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        IReadOnlyList<string> paths = conn.Query<string>("SELECT output_path FROM offline_variants WHERE output_path IS NOT NULL;").AsList();
        return Task.FromResult(paths);
    }

    /// <summary>The ids of encode jobs that are waiting or running, whose output folder must not be swept.</summary>
    public Task<IReadOnlySet<Guid>> ListActiveEncodeJobIdsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        IReadOnlySet<Guid> ids = conn.Query<Guid>("SELECT id FROM encode_jobs WHERE status IN ('queued', 'scheduled', 'running');").ToHashSet();
        return Task.FromResult(ids);
    }

    private static bool IsExpired(string? expiresAt, DateTimeOffset now) =>
        ParseDate(expiresAt) is { } at && at <= now;

    public Task<EncodeJobDto> QueueEncodeJobAsync(
        Guid assetId,
        string profileKey,
        string sourceHash,
        DateTimeOffset? scheduledFor,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();

        var existing = conn.QueryFirstOrDefault<EncodeJobRow>("""
            SELECT id AS Id,
                   asset_id AS AssetId,
                   owner_profile_id AS OwnerProfileId,
                   owner_device_id AS OwnerDeviceId,
                   profile_key AS ProfileKey,
                   status AS Status,
                   created_at AS CreatedAt,
                   scheduled_for AS ScheduledFor,
                   started_at AS StartedAt,
                   completed_at AS CompletedAt,
                   progress_pct AS ProgressPct,
                   output_path AS OutputPath,
                   output_bytes AS OutputBytes,
                   last_error AS LastError,
                   retry_count AS RetryCount
            FROM encode_jobs
             WHERE asset_id = @assetId
               AND profile_key = @profileKey
               AND source_hash = @sourceHash
               AND (@ownerProfileId IS NULL OR owner_profile_id = @ownerProfileId)
               AND (@ownerDeviceId IS NULL OR owner_device_id = @ownerDeviceId)
               AND (status IN ('queued', 'scheduled', 'running')
                    OR (status = 'complete' AND EXISTS (
                        SELECT 1 FROM offline_variants v
                        WHERE v.asset_id = encode_jobs.asset_id AND v.output_path = encode_jobs.output_path
                          AND (v.expires_at IS NULL OR v.expires_at > @now))))
            ORDER BY created_at DESC
            LIMIT 1;
            """,
            new { assetId, profileKey, sourceHash, ownerProfileId, ownerDeviceId, now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) });

        if (existing is not null)
        {
            return Task.FromResult(ToDto(existing));
        }

        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var status = scheduledFor.HasValue && scheduledFor.Value > now
            ? EncodeJobStatuses.Scheduled
            : EncodeJobStatuses.Queued;

        conn.Execute("""
            INSERT INTO encode_jobs
                (id, asset_id, owner_profile_id, owner_device_id, profile_key, source_hash, status, created_at, scheduled_for, progress_pct)
            VALUES
                (@id, @assetId, @ownerProfileId, @ownerDeviceId, @profileKey, @sourceHash, @status, @createdAt, @scheduledFor, 0);
            """,
            new
            {
                id,
                assetId,
                ownerProfileId,
                ownerDeviceId,
                profileKey,
                sourceHash,
                status,
                createdAt = now.ToString("O", CultureInfo.InvariantCulture),
                scheduledFor = scheduledFor?.ToString("O", CultureInfo.InvariantCulture),
            });

        return Task.FromResult(new EncodeJobDto
        {
            Id = id,
            AssetId = assetId,
            ProfileKey = profileKey,
            Status = status,
            CreatedAt = now,
            ScheduledFor = scheduledFor,
        });
    }

    public Task<IReadOnlyList<EncodeJobDto>> ListEncodeJobsAsync(
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rows = conn.Query<EncodeJobRow>("""
            SELECT id AS Id,
                   asset_id AS AssetId,
                   profile_key AS ProfileKey,
                   status AS Status,
                   created_at AS CreatedAt,
                   scheduled_for AS ScheduledFor,
                   started_at AS StartedAt,
                   completed_at AS CompletedAt,
                   progress_pct AS ProgressPct,
                   output_path AS OutputPath,
                   output_bytes AS OutputBytes,
                   last_error AS LastError,
                   retry_count AS RetryCount,
                   (SELECT v.expires_at FROM offline_variants v
                    WHERE v.asset_id = encode_jobs.asset_id AND v.output_path = encode_jobs.output_path
                    LIMIT 1) AS ExpiresAt
            FROM encode_jobs
            WHERE (@ownerProfileId IS NULL OR owner_profile_id = @ownerProfileId)
              AND (@ownerDeviceId IS NULL OR owner_device_id = @ownerDeviceId)
            ORDER BY created_at DESC
            LIMIT 200;
            """, new { ownerProfileId, ownerDeviceId }).AsList();

        return Task.FromResult<IReadOnlyList<EncodeJobDto>>(rows.Select(ToDto).ToList());
    }

    public Task<IReadOnlyList<EncodeJobDto>> ListActiveEncodeJobsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var rows = conn.Query<EncodeJobRow>("""
            SELECT id AS Id,
                   asset_id AS AssetId,
                   profile_key AS ProfileKey,
                   status AS Status,
                   created_at AS CreatedAt,
                   scheduled_for AS ScheduledFor,
                   started_at AS StartedAt,
                   completed_at AS CompletedAt,
                   progress_pct AS ProgressPct,
                   output_path AS OutputPath,
                   output_bytes AS OutputBytes,
                   last_error AS LastError,
                   retry_count AS RetryCount
            FROM encode_jobs
            WHERE status IN ('queued', 'scheduled', 'running')
            ORDER BY COALESCE(scheduled_for, created_at), created_at
            LIMIT 50;
            """).AsList();

        return Task.FromResult<IReadOnlyList<EncodeJobDto>>(rows.Select(ToDto).ToList());
    }

    public Task<bool> CancelEncodeJobAsync(
        Guid jobId,
        Guid? ownerProfileId = null,
        Guid? ownerDeviceId = null,
        CancellationToken ct = default,
        string? leaseOwner = null)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var affected = conn.Execute("""
            UPDATE encode_jobs
            SET status = 'cancelled',
                completed_at = @completedAt,
                lease_owner = NULL,
                lease_expires_at = NULL
            WHERE id = @jobId
              AND (@ownerProfileId IS NULL OR owner_profile_id = @ownerProfileId)
              AND (@ownerDeviceId IS NULL OR owner_device_id = @ownerDeviceId)
              AND (@leaseOwner IS NULL OR lease_owner = @leaseOwner)
              AND status IN ('queued', 'scheduled', 'running');
            """,
            new
            {
                jobId,
                ownerProfileId,
                ownerDeviceId,
                leaseOwner,
                completedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            });

        return Task.FromResult(affected > 0);
    }

    /// <summary>
    /// Claims the next waiting conversion job and records who holds it and until when. A claimed job is "running", so it is never offered
    /// twice; if the holder dies, <see cref="RecoverAbandonedEncodeJobsAsync"/> puts it back once the lease lapses or a new Engine starts.
    /// </summary>
    public Task<LeasedEncodeJob?> LeaseNextEncodeJobAsync(
        string? leaseOwner = null,
        TimeSpan? leaseDuration = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var now = DateTimeOffset.UtcNow;
        var row = conn.QueryFirstOrDefault<LeasedEncodeJobRow>("""
            SELECT id AS Id,
                   asset_id AS AssetId,
                   owner_profile_id AS OwnerProfileId,
                   owner_device_id AS OwnerDeviceId,
                   profile_key AS ProfileKey,
                   source_hash AS SourceHash
            FROM encode_jobs
            WHERE status IN ('queued', 'scheduled')
              AND (scheduled_for IS NULL OR scheduled_for <= @now)
              -- A phone download of a film waits for the film's Mobile version instead of converting the film a second time.
              AND NOT (profile_key = 'mobile' AND EXISTS (
                  SELECT 1 FROM media_versions v
                  WHERE v.asset_id = encode_jobs.asset_id AND v.label = 'mobile' AND v.state IN ('waiting', 'preparing')))
            ORDER BY COALESCE(scheduled_for, created_at), created_at
            LIMIT 1;
            """,
            new { now = now.ToString("O", CultureInfo.InvariantCulture) });

        if (row is null)
        {
            return Task.FromResult<LeasedEncodeJob?>(null);
        }

        var changed = conn.Execute("""
            UPDATE encode_jobs
            SET status = 'running',
                started_at = @startedAt,
                progress_pct = 1,
                lease_owner = @leaseOwner,
                lease_expires_at = @leaseExpiresAt
            WHERE id = @jobId
              AND status IN ('queued', 'scheduled');
            """,
            new
            {
                jobId = row.Id,
                startedAt = now.ToString("O", CultureInfo.InvariantCulture),
                leaseOwner = leaseOwner ?? EncodeJobLease.ProcessOwner,
                leaseExpiresAt = now.Add(leaseDuration ?? EncodeJobLease.Duration).ToString("O", CultureInfo.InvariantCulture),
            });

        return Task.FromResult(changed == 0
            ? null
            : new LeasedEncodeJob(row.Id, row.AssetId, row.OwnerProfileId, row.OwnerDeviceId, row.ProfileKey, row.SourceHash));
    }

    /// <summary>
    /// Hands out a film's ready Mobile version to every waiting phone download of it (mobile-versions-of-films, playback while streaming and
    /// downloading): the job is completed and an offline variant that points at the Mobile file beside the film is recorded, so the app downloads
    /// it from the same address as any prepared copy and nothing is converted a second time. The variant never expires; its file lies outside the
    /// variant cache, so the cleanup of expired variants never deletes it. Returns the ids of the jobs that were completed.
    /// </summary>
    /// <param name="onlyJobId">Look at this one job only (the request that just queued it); null looks at every waiting one.</param>
    public Task<IReadOnlyList<Guid>> CompleteJobsFromReadyFilmVersionsAsync(Guid? onlyJobId = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return _db.ExecuteWriteAsync((conn, transaction, _) =>
        {
            var waiting = conn.Query<ReadyFilmVersionJobRow>("""
                SELECT j.id AS JobId, j.asset_id AS AssetId, j.owner_profile_id AS OwnerProfileId, j.owner_device_id AS OwnerDeviceId,
                       j.source_hash AS SourceHash, v.path AS Path, v.picture_summary AS PictureSummary
                FROM encode_jobs j
                JOIN media_versions v ON v.asset_id = j.asset_id AND v.label = 'mobile'
                WHERE j.status IN ('queued', 'scheduled')
                  AND j.profile_key = 'mobile'
                  AND (@onlyJobId IS NULL OR j.id = @onlyJobId)
                  AND v.state = 'ready' AND v.path IS NOT NULL;
                """, new { onlyJobId }, transaction).AsList();

            var done = new List<Guid>();
            foreach (var job in waiting)
            {
                var info = new FileInfo(job.Path);
                if (!info.Exists)
                {
                    continue;
                }

                var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                var height = int.TryParse(System.Text.RegularExpressions.Regex.Match(job.PictureSummary ?? string.Empty, @"^\s*(\d+)p").Groups[1].Value, out var parsed)
                    ? parsed
                    : (int?)null;
                var parameters = new
                {
                    id = Guid.NewGuid(),
                    jobId = job.JobId,
                    assetId = job.AssetId,
                    ownerProfileId = job.OwnerProfileId,
                    ownerDeviceId = job.OwnerDeviceId,
                    sourceHash = job.SourceHash,
                    outputPath = job.Path,
                    fileSize = info.Length,
                    height,
                    now,
                };
                var completed = conn.Execute("""
                    UPDATE encode_jobs
                    SET status = 'complete', completed_at = @now, progress_pct = 100, output_path = @outputPath, output_bytes = @fileSize,
                        last_error = NULL, lease_owner = NULL, lease_expires_at = NULL
                    WHERE id = @jobId AND status IN ('queued', 'scheduled');
                    """, parameters, transaction);
                if (completed == 0)
                {
                    continue;
                }

                conn.Execute("""
                    INSERT INTO offline_variants
                        (id, asset_id, owner_profile_id, owner_device_id, profile_key, source_hash, display_name, status, output_path, file_size,
                         container, video_codec, audio_codec, width, height, bitrate_kbps, created_at, expires_at)
                    VALUES
                        (@id, @assetId, @ownerProfileId, @ownerDeviceId, 'mobile', @sourceHash, 'Mobile version', 'ready', @outputPath, @fileSize,
                         'mp4', 'h264', 'aac', NULL, @height, NULL, @now, NULL);
                    """, parameters, transaction);
                done.Add(job.JobId);
            }

            return (IReadOnlyList<Guid>)done;
        }, ct);
    }

    private sealed class ReadyFilmVersionJobRow
    {
        public Guid JobId { get; init; }
        public Guid AssetId { get; init; }
        public Guid? OwnerProfileId { get; init; }
        public Guid? OwnerDeviceId { get; init; }
        public string SourceHash { get; init; } = string.Empty;
        public string Path { get; init; } = string.Empty;
        public string? PictureSummary { get; init; }
    }

    /// <summary>Extends the lease of a job this owner is still working on. False means the job is no longer this owner's (it was recovered or finished).</summary>
    public Task<bool> RenewEncodeJobLeaseAsync(
        Guid jobId,
        string leaseOwner,
        TimeSpan? leaseDuration = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var changed = conn.Execute("""
            UPDATE encode_jobs
            SET lease_expires_at = @leaseExpiresAt
            WHERE id = @jobId
              AND status = 'running'
              AND lease_owner = @leaseOwner;
            """,
            new
            {
                jobId,
                leaseOwner,
                leaseExpiresAt = DateTimeOffset.UtcNow.Add(leaseDuration ?? EncodeJobLease.Duration).ToString("O", CultureInfo.InvariantCulture),
            });

        return Task.FromResult(changed > 0);
    }

    /// <summary>
    /// Puts back every running job that nobody is working on: one claimed by an owner other than <paramref name="currentOwner"/> (an Engine
    /// that has since stopped), or whose lease has lapsed. Each goes back to the queue with its try count raised, or is failed once it has
    /// been tried <see cref="EncodeJobLease.MaxAttempts"/> times. A job <paramref name="currentOwner"/> holds with a live lease is left alone.
    /// </summary>
    /// <remarks>
    /// "Claimed by another owner" counts as abandoned straight away (no waiting for the lease to run out) so a restart recovers at once.
    /// That is safe because the Engine allows one copy per user (the process instance lease): there is one Engine per data store.
    /// </remarks>
    public Task<IReadOnlyList<RecoveredEncodeJob>> RecoverAbandonedEncodeJobsAsync(string currentOwner, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        const string abandoned = """
            status = 'running'
              AND (lease_owner IS NULL
                   OR lease_owner <> @currentOwner
                   OR lease_expires_at IS NULL
                   OR lease_expires_at <= @now)
            """;

        var rows = conn.Query<AbandonedEncodeJobRow>($"""
            SELECT id AS Id, asset_id AS AssetId, profile_key AS ProfileKey, retry_count AS RetryCount
            FROM encode_jobs
            WHERE {abandoned};
            """, new { currentOwner, now }).AsList();

        var recovered = new List<RecoveredEncodeJob>(rows.Count);
        foreach (var row in rows)
        {
            var failed = row.RetryCount + 1 >= EncodeJobLease.MaxAttempts;
            var changed = conn.Execute($"""
                UPDATE encode_jobs
                SET status = @newStatus,
                    started_at = NULL,
                    progress_pct = 0,
                    retry_count = retry_count + 1,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    completed_at = @completedAt,
                    last_error = @error
                WHERE id = @jobId
                  AND {abandoned};
                """,
                new
                {
                    jobId = row.Id,
                    currentOwner,
                    now,
                    newStatus = failed ? EncodeJobStatuses.Failed : EncodeJobStatuses.Queued,
                    completedAt = failed ? now : null,
                    error = failed
                        ? "The conversion was interrupted too many times and was given up."
                        : "The conversion was interrupted by a restart and was queued again.",
                });

            if (changed > 0)
            {
                recovered.Add(new RecoveredEncodeJob(row.Id, row.AssetId, row.ProfileKey, failed));
            }
        }

        return Task.FromResult<IReadOnlyList<RecoveredEncodeJob>>(recovered);
    }

    /// <summary>
    /// Records the finished copy. With <paramref name="leaseOwner"/>, only the Engine that still holds the job can complete it; false
    /// means it no longer does (it was recovered, cancelled or finished) and nothing was written.
    /// </summary>
    public async Task<bool> CompleteEncodeJobAsync(
        LeasedEncodeJob job,
        string outputPath,
        string displayName,
        string container,
        string? videoCodec,
        string? audioCodec,
        int? width,
        int? height,
        int? bitrateKbps,
        DateTimeOffset? expiresAt = null,
        CancellationToken ct = default,
        string? leaseOwner = null)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(outputPath);
        var variantId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        var parameters = new
        {
            id = variantId,
            assetId = job.AssetId,
            ownerProfileId = job.OwnerProfileId,
            ownerDeviceId = job.OwnerDeviceId,
            profileKey = job.ProfileKey,
            sourceHash = job.SourceHash,
            displayName,
            outputPath,
            fileSize = info.Exists ? info.Length : 0,
            container,
            videoCodec,
            audioCodec,
            width,
            height,
            bitrateKbps,
            createdAt = now,
            expiresAt = expiresAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            jobId = job.Id,
            leaseOwner,
        };

        // The job row is updated first and only by its holder; a stale worker changes nothing and leaves no variant behind.
        return await _db.ExecuteWriteAsync((conn, transaction, _) =>
        {
            var completed = conn.Execute("""
            UPDATE encode_jobs
            SET status = 'complete',
                completed_at = @createdAt,
                progress_pct = 100,
                output_path = @outputPath,
                output_bytes = @fileSize,
                last_error = NULL,
                lease_owner = NULL,
                lease_expires_at = NULL
            WHERE id = @jobId
              AND (@leaseOwner IS NULL OR lease_owner = @leaseOwner);
            """, parameters, transaction);
            if (completed == 0)
            {
                return false;
            }

            conn.Execute("""
            INSERT INTO offline_variants
                (id, asset_id, owner_profile_id, owner_device_id, profile_key, source_hash, display_name, status, output_path, file_size,
                 container, video_codec, audio_codec, width, height, bitrate_kbps, created_at, expires_at)
            VALUES
                (@id, @assetId, @ownerProfileId, @ownerDeviceId, @profileKey, @sourceHash, @displayName, 'ready', @outputPath, @fileSize,
                 @container, @videoCodec, @audioCodec, @width, @height, @bitrateKbps, @createdAt, @expiresAt);
            """, parameters, transaction);

            return true;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Marks the job failed. With <paramref name="leaseOwner"/>, only the Engine that still holds it can; false means it no longer does.</summary>
    public Task<bool> FailEncodeJobAsync(Guid jobId, string error, CancellationToken ct = default, string? leaseOwner = null)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = _db.CreateConnection();
        var affected = conn.Execute("""
            UPDATE encode_jobs
            SET status = 'failed',
                completed_at = @completedAt,
                last_error = @error,
                retry_count = retry_count + 1,
                lease_owner = NULL,
                lease_expires_at = NULL
            WHERE id = @jobId
              AND (@leaseOwner IS NULL OR lease_owner = @leaseOwner);
            """,
            new
            {
                jobId,
                leaseOwner,
                completedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                error,
            });

        return Task.FromResult(affected > 0);
    }

    private static OfflineVariantDto ToDto(OfflineVariantRow row)
    {
        return new OfflineVariantDto
        {
            Id = row.Id,
            AssetId = row.AssetId,
            ProfileKey = row.ProfileKey,
            DisplayName = row.DisplayName,
            Status = row.Status,
            DownloadUrl = string.Equals(row.Status, OfflineVariantStatuses.Ready, StringComparison.OrdinalIgnoreCase)
                ? $"/api/v1/playback/{row.AssetId}/offline/{row.Id}"
                : null,
            FileSizeBytes = row.FileSizeBytes,
            Container = row.Container,
            VideoCodec = row.VideoCodec,
            AudioCodec = row.AudioCodec,
            Width = row.Width,
            Height = row.Height,
            BitrateKbps = row.BitrateKbps,
            CreatedAt = ParseDate(row.CreatedAt) ?? DateTimeOffset.MinValue,
            ExpiresAt = ParseDate(row.ExpiresAt),
            SourceHash = row.SourceHash,
        };
    }

    private static EncodeJobDto ToDto(EncodeJobRow row) => new()
    {
        Id = row.Id,
        AssetId = row.AssetId,
        ProfileKey = row.ProfileKey,
        Status = row.Status,
        CreatedAt = ParseDate(row.CreatedAt) ?? DateTimeOffset.MinValue,
        ScheduledFor = ParseDate(row.ScheduledFor),
        StartedAt = ParseDate(row.StartedAt),
        CompletedAt = ParseDate(row.CompletedAt),
        ProgressPct = row.ProgressPct,
        // Keep the established API v1 field while never exposing the Engine's
        // local filesystem path. Download access is represented by the scoped
        // OfflineVariantDto URL instead.
        OutputPath = null,
        OutputBytes = row.OutputBytes,
        LastError = row.LastError,
        RetryCount = row.RetryCount,
        ExpiresAt = ParseDate(row.ExpiresAt),
    };

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

    private sealed class OfflineVariantRow
    {
        public Guid Id { get; set; }
        public Guid AssetId { get; set; }
        public string ProfileKey { get; set; } = string.Empty;
        public string SourceHash { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? OutputPath { get; set; }
        public long? FileSizeBytes { get; set; }
        public string? Container { get; set; }
        public string? VideoCodec { get; set; }
        public string? AudioCodec { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public int? BitrateKbps { get; set; }
        public string CreatedAt { get; set; } = string.Empty;
        public string? ExpiresAt { get; set; }
    }

    private sealed class VariantFileRow
    {
        public string? OutputPath { get; set; }
        public string Status { get; set; } = string.Empty;
        public long? FileSizeBytes { get; set; }
        public string? ExpiresAt { get; set; }
    }

    private sealed class ExpiredOfflineVariantRow
    {
        public Guid Id { get; set; }
        public string? OutputPath { get; set; }
        public long? FileSizeBytes { get; set; }
        public string? ExpiresAt { get; set; }
    }

    private sealed class EncodeJobRow
    {
        public Guid Id { get; set; }
        public Guid AssetId { get; set; }
        public string ProfileKey { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        public string? ScheduledFor { get; set; }
        public string? StartedAt { get; set; }
        public string? CompletedAt { get; set; }
        public double ProgressPct { get; set; }
        public string? OutputPath { get; set; }
        public long? OutputBytes { get; set; }
        public string? LastError { get; set; }
        public int RetryCount { get; set; }
        public string? ExpiresAt { get; set; }
    }

    private sealed class AbandonedEncodeJobRow
    {
        public Guid Id { get; set; }
        public Guid AssetId { get; set; }
        public string ProfileKey { get; set; } = string.Empty;
        public int RetryCount { get; set; }
    }

    private sealed class LeasedEncodeJobRow
    {
        public Guid Id { get; set; }
        public Guid AssetId { get; set; }
        public Guid? OwnerProfileId { get; set; }
        public Guid? OwnerDeviceId { get; set; }
        public string ProfileKey { get; set; } = string.Empty;
        public string SourceHash { get; set; } = string.Empty;
    }
}

public sealed record OfflineVariantFile(string? OutputPath, string Status, long? FileSizeBytes);

public sealed record ExpiredOfflineVariant(Guid Id, string? OutputPath, long? FileSizeBytes);

public sealed record LeasedEncodeJob(
    Guid Id,
    Guid AssetId,
    Guid? OwnerProfileId,
    Guid? OwnerDeviceId,
    string ProfileKey,
    string SourceHash);

/// <summary>A running conversion that was put back in the queue (or failed, when <paramref name="Failed"/>) because nothing was working on it.</summary>
public sealed record RecoveredEncodeJob(Guid Id, Guid AssetId, string ProfileKey, bool Failed);

/// <summary>How long a conversion job's claim lasts and how often its holder renews it.</summary>
public static class EncodeJobLease
{
    /// <summary>A claimed job stays its holder's for this long unless renewed.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(5);

    /// <summary>How often the holder renews while it works (well inside <see cref="Duration"/>).</summary>
    public static readonly TimeSpan RenewInterval = TimeSpan.FromMinutes(1);

    /// <summary>A job that was abandoned this many times is failed instead of queued again.</summary>
    public const int MaxAttempts = 3;

    /// <summary>Names this process when a caller does not name its own owner.</summary>
    public static readonly string ProcessOwner = $"engine-{Guid.NewGuid():N}";
}
