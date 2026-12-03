using System.Globalization;
using Dapper;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.Backup;

/// <summary>
/// Stores the kept fixes a restore brought in (<c>kept_fixes</c>) and finds them by file fingerprint. The restore writes them in the
/// same transaction as everything else it puts back (<see cref="Store"/>).
/// </summary>
public sealed class KeptFixRepository(IDatabaseConnection db) : IKeptFixRepository
{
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
        var rows = connection.Query<string>(new CommandDefinition(
            "SELECT fix_json FROM kept_fixes WHERE fingerprint = @key;",
            new { key },
            cancellationToken: ct));
        IReadOnlyList<KeptFix> fixes = [.. rows.Select(KeptFixJson.FromJson).OrderBy(fix => fix.Kind)];
        return Task.FromResult(fixes);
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
    public Task<Guid?> ResolveSeriesAsync(KeptFixTarget series, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(series);
        ct.ThrowIfCancellationRequested();

        using var connection = db.CreateConnection();
        var found = new KeptFixTargetFinder(new TitleRecognitionReader(connection, null)).FindSeries(series);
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
