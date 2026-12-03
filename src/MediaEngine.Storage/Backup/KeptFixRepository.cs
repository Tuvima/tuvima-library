using System.Globalization;
using System.Text.Json;
using Dapper;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaEngine.Storage.Backup;

/// <summary>
/// Stores the kept fixes a restore brought in (<c>kept_fixes</c>) and finds them by file fingerprint. The restore writes them in the
/// same transaction as everything else it puts back (<see cref="Store"/>).
/// </summary>
public sealed class KeptFixRepository(IDatabaseConnection db, ILogger<KeptFixRepository>? logger = null) : IKeptFixRepository
{
    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;

    /// <inheritdoc/>
    public Task<IReadOnlyList<KeptFix>> FindByFingerprintAsync(string fingerprint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ct.ThrowIfCancellationRequested();

        var key = fingerprint.Trim().ToLowerInvariant();
        if (!KeptFixJson.IsFingerprint(key))
        {
            return Task.FromResult<IReadOnlyList<KeptFix>>([]);
        }

        using var connection = db.CreateConnection();
        var rows = connection.Query<(string Kind, string Json)>(new CommandDefinition(
            "SELECT kind AS Kind, fix_json AS Json FROM kept_fixes WHERE fingerprint = @key;",
            new { key },
            cancellationToken: ct)).ToList();
        IReadOnlyList<KeptFix> fixes = [.. ReadValid(connection, key, rows).OrderBy(fix => fix.Kind)];
        return Task.FromResult(fixes);
    }

    /// <summary>
    /// The fixes in <paramref name="rows"/> that can be read. A row that cannot (damaged text) is logged and removed, and the file's other
    /// fixes are unaffected: one bad row for one kind must not stop the rest from being put back.
    /// </summary>
    private List<KeptFix> ReadValid(SqliteConnection connection, string fingerprint, IEnumerable<(string Kind, string Json)> rows)
    {
        var valid = new List<KeptFix>();
        foreach (var (kind, json) in rows)
        {
            try
            {
                valid.Add(KeptFixJson.FromJson(json));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException or InvalidOperationException or ArgumentException)
            {
                _logger.LogWarning(ex, "A kept {Kind} fix for file {Fingerprint} is damaged and is dropped; the file's other fixes are unaffected.", kind, fingerprint[..12]);
                connection.Execute("DELETE FROM kept_fixes WHERE fingerprint = @fingerprint AND kind = @kind;", new { fingerprint, kind });
            }
        }

        return valid;
    }

    /// <inheritdoc/>
    public Task<Guid?> ResolveWorkAsync(KeptFixTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        var found = new KeptFixTargetFinder(new TitleRecognitionReader(connection, null)).FindWork(target);
        return Task.FromResult(found is null ? (Guid?)null : GuidSql.FromDb(found));
    }

    /// <inheritdoc/>
    public Task<Guid?> ResolveSeriesAsync(KeptFixTarget series, string? workMediaType, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        var found = new KeptFixTargetFinder(new TitleRecognitionReader(connection, null)).FindSeries(series, workMediaType);
        return Task.FromResult(found is null ? (Guid?)null : GuidSql.FromDb(found));
    }

    /// <inheritdoc/>
    public Task<bool> MoveEditionAsync(Guid assetId, Guid targetWorkId, string fingerprint, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        return db.ExecuteWriteAsync((connection, transaction, innerCt) =>
        {
            innerCt.ThrowIfCancellationRequested();
            var asset = GuidSql.ToBlob(assetId);
            var target = GuidSql.ToBlob(targetWorkId);
            var edition = connection.QuerySingleOrDefault<EditionRow>(
                "SELECT e.id AS EditionId, e.work_id AS WorkId FROM media_assets ma JOIN editions e ON e.id = ma.edition_id WHERE ma.id = @asset;",
                new { asset },
                transaction);
            if (edition is null)
            {
                return false;
            }

            if (edition.WorkId.AsSpan().SequenceEqual(target))
            {
                return true; // already under the title the person chose
            }

            // The editor moves every file of an edition together or none; a file that shares its edition is not split from it here.
            var filesInEdition = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM media_assets WHERE edition_id = @edition;",
                new { edition = edition.EditionId },
                transaction);
            if (filesInEdition != 1)
            {
                return false;
            }

            connection.Execute(
                "UPDATE editions SET work_id = @target WHERE id = @edition AND work_id = @source;",
                new { target, edition = edition.EditionId, source = edition.WorkId },
                transaction);

            // The receipt is what a backup reads to keep an edition move (the editor writes the same rows when it saves one), so the fix
            // survives into the next backup after it has been applied here. It is a record only: nothing waits on its sync state.
            var token = "kept-fix-" + fingerprint;
            var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var sourceSeason = SeasonOf(connection, transaction, edition.WorkId);
            var targetSeason = SeasonOf(connection, transaction, target);
            connection.Execute(
                """
                INSERT OR REPLACE INTO media_editor_commits
                    (operation_token, request_hash, asset_id, source_work_id, target_work_id, target_tvdb_episode_id, committed_at, sync_state)
                VALUES (@token, 'kept-fix', @asset, @source, @target, '', @now, 'kept_fix');
                INSERT OR REPLACE INTO media_editor_commit_items
                    (operation_token, asset_id, source_edition_id, source_work_id, target_work_id, source_season_work_id, target_season_work_id)
                VALUES (@token, @asset, @edition, @source, @target, @sourceSeason, @targetSeason);
                """,
                new { token, asset, source = edition.WorkId, target, edition = edition.EditionId, sourceSeason, targetSeason, now },
                transaction);

            // A file that moved covers only what it is now filed under; the work it left may have no file left.
            WorkOwnershipSync.Recompute(connection, transaction, [GuidSql.FromDb(edition.WorkId), targetWorkId]);
            return true;
        }, ct);
    }

    /// <inheritdoc/>
    public Task ConsumeAsync(string fingerprint, KeptFixKind kind, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        connection.Execute(new CommandDefinition(
            "DELETE FROM kept_fixes WHERE fingerprint = @key AND kind = @kind;",
            new { key = fingerprint.Trim().ToLowerInvariant(), kind = KeptFixJson.KindName(kind) },
            cancellationToken: ct));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task AddRestoreCountsAsync(int applied, int sentToReview, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        connection.Execute(new CommandDefinition(
            """
            UPDATE backup_restores
            SET fixes_applied = fixes_applied + @applied, fixes_to_review = fixes_to_review + @sentToReview
            WHERE id = (SELECT id FROM backup_restores ORDER BY restored_at DESC, id LIMIT 1);
            """,
            new { applied, sentToReview },
            cancellationToken: ct));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<KeptFixCounts> GetCountsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        var restore = connection.QuerySingleOrDefault<(int Applied, int SentToReview)>(new CommandDefinition(
            "SELECT fixes_applied, fixes_to_review FROM backup_restores ORDER BY restored_at DESC, id LIMIT 1;",
            cancellationToken: ct));

        // Same test the backup uses to carry a fix on: no file in the Library has the fingerprint.
        var waiting = connection.ExecuteScalar<int>(new CommandDefinition(
            "SELECT COUNT(DISTINCT k.fingerprint) FROM kept_fixes k WHERE NOT EXISTS (SELECT 1 FROM media_assets ma WHERE ma.content_hash = k.fingerprint);",
            cancellationToken: ct));
        return Task.FromResult(new KeptFixCounts(restore.Applied, restore.SentToReview, waiting));
    }

    /// <inheritdoc/>
    public Task MarkDeferredAsync(string fingerprint, KeptFixKind kind, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        connection.Execute(new CommandDefinition(
            "UPDATE kept_fixes SET deferred_at = COALESCE(deferred_at, @now) WHERE fingerprint = @key AND kind = @kind;",
            new
            {
                now = DateTimeOffset.UtcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                key = fingerprint.Trim().ToLowerInvariant(),
                kind = KeptFixJson.KindName(kind),
            },
            cancellationToken: ct));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<DeferredKeptFix>> ListDeferredAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        var rows = connection.Query<DeferredRow>(new CommandDefinition(
            """
            SELECT k.fingerprint AS Fingerprint, k.kind AS Kind, k.fix_json AS Json, k.deferred_at AS DeferredAt, k.settled_tries AS SettledTries, ma.id AS AssetId
            FROM kept_fixes k JOIN media_assets ma ON ma.content_hash = k.fingerprint
            WHERE k.deferred_at IS NOT NULL
            ORDER BY COALESCE(k.last_tried_at, k.deferred_at), k.fingerprint, k.kind
            LIMIT 200;
            """,
            cancellationToken: ct)).ToList();

        var listed = new List<DeferredKeptFix>(rows.Count);
        foreach (var row in rows)
        {
            var read = ReadValid(connection, row.Fingerprint, [(row.Kind, row.Json)]);
            if (read.Count == 0)
            {
                continue;
            }

            listed.Add(new DeferredKeptFix(
                read[0],
                GuidSql.FromDb(row.AssetId),
                DateTimeOffset.TryParse(row.DeferredAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.UtcNow,
                row.SettledTries));
        }

        return Task.FromResult<IReadOnlyList<DeferredKeptFix>>(listed);
    }

    /// <inheritdoc/>
    public Task<int> NoteTryAsync(string fingerprint, KeptFixKind kind, bool settled, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        var key = fingerprint.Trim().ToLowerInvariant();
        var name = KeptFixJson.KindName(kind);
        connection.Execute(new CommandDefinition(
            "UPDATE kept_fixes SET last_tried_at = @now, settled_tries = settled_tries + @settled WHERE fingerprint = @key AND kind = @name;",
            new { now = DateTimeOffset.UtcNow.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), settled = settled ? 1 : 0, key, name },
            cancellationToken: ct));
        return Task.FromResult(connection.ExecuteScalar<int>(new CommandDefinition(
            "SELECT COALESCE((SELECT settled_tries FROM kept_fixes WHERE fingerprint = @key AND kind = @name), 0);",
            new { key, name },
            cancellationToken: ct)));
    }

    /// <summary>How long a file with no identity job at all is waited for before it is treated as settled (its job was never created).</summary>
    private static readonly TimeSpan NoJobGrace = TimeSpan.FromMinutes(10);

    /// <inheritdoc/>
    public Task<bool> IsFileIdentitySettledAsync(Guid assetId, DateTimeOffset deferredAt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // The same finished states the job store uses (IdentityJobRepository): anything else is still waiting or running.
        using var connection = db.CreateConnection();
        var jobs = connection.QuerySingle<(int Total, int Unfinished)>(new CommandDefinition(
            """
            SELECT COUNT(*) AS Total,
                   COALESCE(SUM(CASE WHEN state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview') THEN 1 ELSE 0 END), 0) AS Unfinished
            FROM identity_jobs WHERE entity_id = @asset;
            """,
            new { asset = GuidSql.ToBlob(assetId) },
            cancellationToken: ct));

        // No job yet is not settled: the job is created just after the fix is put off. Only a file that never got one is let go after a while.
        var settled = jobs.Total == 0 ? DateTimeOffset.UtcNow - deferredAt >= NoJobGrace : jobs.Unfinished == 0;
        return Task.FromResult(settled);
    }

    /// <inheritdoc/>
    public Task<bool> IsLibraryIdentitySettledAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        // Same count as IdentityJobRepository.CountActiveAsync: every job anywhere that is not in a finished state.
        using var connection = db.CreateConnection();
        var active = connection.ExecuteScalar<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM identity_jobs WHERE state NOT IN ('Ready', 'ReadyWithoutUniverse', 'Failed', 'RetailNoMatch', 'QidNoMatch', 'QidNeedsReview');",
            cancellationToken: ct));
        return Task.FromResult(active == 0);
    }

    private sealed class DeferredRow
    {
        public string Fingerprint { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Json { get; set; } = "";
        public string? DeferredAt { get; set; }
        public int SettledTries { get; set; }
        public byte[] AssetId { get; set; } = [];
    }

    private static byte[] SeasonOf(SqliteConnection connection, SqliteTransaction transaction, byte[] workId) =>
        connection.ExecuteScalar<byte[]?>("SELECT parent_work_id FROM works WHERE id = @workId;", new { workId }, transaction) ?? workId;

    private sealed class EditionRow
    {
        public byte[] EditionId { get; set; } = [];
        public byte[] WorkId { get; set; } = [];
    }

    /// <summary>
    /// Puts <paramref name="fixes"/> into <c>kept_fixes</c> inside the caller's write transaction. A fix for a file and kind that is
    /// already kept replaces it: the backup being restored is what the person wants back. Returns how many were written.
    /// </summary>
    internal static int Store(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<KeptFix> fixes, DateTimeOffset now)
    {
        var keptAt = now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        foreach (var fix in fixes)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText =
                "INSERT OR REPLACE INTO kept_fixes (fingerprint, kind, fix_json, kept_at) VALUES ($fingerprint, $kind, $json, $keptAt)";
            command.Parameters.AddWithValue("$fingerprint", fix.Fingerprint);
            command.Parameters.AddWithValue("$kind", KeptFixJson.KindName(fix.Kind));
            command.Parameters.AddWithValue("$json", KeptFixJson.ToJson(fix));
            command.Parameters.AddWithValue("$keptAt", keptAt);
            command.ExecuteNonQuery();
        }

        return fixes.Count;
    }
}
