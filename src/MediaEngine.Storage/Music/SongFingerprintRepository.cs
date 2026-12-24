using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Music;

/// <summary>One stored song fingerprint: the tags as JSON and, once a sound analyser exists, the sound vector (little-endian 32-bit floats).</summary>
public sealed record SongFingerprintRow(
    Guid WorkId,
    int FingerprintVersion,
    string TagsJson,
    byte[]? SoundVector,
    string? SoundAnalyser,
    DateTimeOffset AnalysedAt);

/// <summary>Where the fingerprints stand: how many songs the Library has, and how many already have a current fingerprint.</summary>
public sealed record SongFingerprintProgress(int TotalSongs, int Analysed);

/// <summary>One playable song and whether it already has a current fingerprint, so a caller can count only the songs a person may see.</summary>
public sealed record SongFingerprintState(Guid WorkId, bool Analysed);

/// <summary>
/// The stored song fingerprints (spec music-similar-songs-and-radio WP1, WP2), backed by <c>song_fingerprints</c>. Every row is rebuilt from
/// the Library's own data, so nothing here is precious.
/// </summary>
public sealed class SongFingerprintRepository(IDatabaseConnection database)
{
    /// <summary>The songs a fingerprint still has to be made (or remade after a recipe change) for, oldest work first.</summary>
    public Task<IReadOnlyList<Guid>> ListNeedingFingerprintAsync(int currentVersion, int limit, DateTimeOffset? retryBefore, CancellationToken ct = default, string? recipe = null)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var ids = connection.Query<Guid>(new CommandDefinition(
            $"""
            SELECT w.id
            FROM works w
            LEFT JOIN song_fingerprints f ON f.work_id = w.id
            WHERE {SongSql.PlayableSongPredicate("w")}
              AND (f.work_id IS NULL OR f.fingerprint_version < @currentVersion
                   OR (@currentVersion > 1 AND (
                       (f.sound_vector IS NULL AND f.analysed_at < @retryBefore)
                       OR (f.sound_vector IS NOT NULL AND @recipe IS NOT NULL AND f.sound_analyser IS NOT @recipe)
                       OR CASE WHEN json_valid(f.tags_json) THEN json_extract(f.tags_json, '$.contentHash') END IS NOT (
                         SELECT ma.content_hash FROM editions e JOIN media_assets ma ON ma.edition_id = e.id
                         WHERE e.work_id = w.id AND {VaultSql.NotVaultAsset("ma.id")} ORDER BY ma.id LIMIT 1
                       ))))
            ORDER BY w.id
            LIMIT @limit;
            """,
            new { currentVersion, limit, recipe, retryBefore = retryBefore?.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture) }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<Guid>>([.. ids]);
    }

    // A replacement invalidates cached sound immediately, even if the background job
    // is paused during playback. Keep the tag component until the next batch.
    public IReadOnlySet<Guid> FindStaleSound(Guid? workId, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return connection.Query<Guid>(new CommandDefinition(
            $"""
            SELECT f.work_id FROM song_fingerprints f
            WHERE f.sound_vector IS NOT NULL AND (@workId IS NULL OR f.work_id = @workId)
              AND CASE WHEN json_valid(f.tags_json) THEN json_extract(f.tags_json, '$.contentHash') END IS NOT (
                  SELECT ma.content_hash FROM editions e JOIN media_assets ma ON ma.edition_id = e.id
                  WHERE e.work_id = f.work_id AND {VaultSql.NotVaultAsset("ma.id")} ORDER BY ma.id LIMIT 1
              );
            """, new { workId }, cancellationToken: ct)).ToHashSet();
    }

    public Task<SongFingerprintProgress> GetProgressAsync(int currentVersion, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QuerySingle<(int Total, int Analysed)>(new CommandDefinition(
            $"""
            SELECT COUNT(1) AS Total,
                   COALESCE(SUM(CASE WHEN f.fingerprint_version >= @currentVersion THEN 1 ELSE 0 END), 0) AS Analysed
            FROM works w
            LEFT JOIN song_fingerprints f ON f.work_id = w.id
            WHERE {SongSql.PlayableSongPredicate("w")};
            """,
            new { currentVersion }, cancellationToken: ct));
        return Task.FromResult(new SongFingerprintProgress(row.Total, row.Analysed));
    }

    /// <summary>Every playable song with whether it has a current fingerprint (ids only, so thousands of songs stay cheap).</summary>
    public Task<IReadOnlyList<SongFingerprintState>> ListStatesAsync(int currentVersion, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<(Guid WorkId, long Analysed)>(new CommandDefinition(
            $"""
            SELECT w.id AS WorkId,
                   CASE WHEN f.fingerprint_version >= @currentVersion THEN 1 ELSE 0 END AS Analysed
            FROM works w
            LEFT JOIN song_fingerprints f ON f.work_id = w.id
            WHERE {SongSql.PlayableSongPredicate("w")};
            """,
            new { currentVersion }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<SongFingerprintState>>([.. rows.Select(row => new SongFingerprintState(row.WorkId, row.Analysed == 1))]);
    }

    /// <summary>A cheap fingerprint of the whole table (how many rows, and the newest analysis), so a cache can tell when to reload.</summary>
    public Task<(int Count, string? Newest)> GetStampAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QuerySingle<(int Count, string? Newest)>(new CommandDefinition(
            "SELECT COUNT(1) AS Count, MAX(analysed_at) AS Newest FROM song_fingerprints;", cancellationToken: ct));
        return Task.FromResult(row);
    }

    public Task<IReadOnlyList<SongFingerprintRow>> ListAllAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StoredRow>(new CommandDefinition(
            """
            SELECT work_id AS WorkId, fingerprint_version AS Version, tags_json AS TagsJson,
                   sound_vector AS SoundVector, sound_analyser AS SoundAnalyser, analysed_at AS AnalysedAt
            FROM song_fingerprints;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<SongFingerprintRow>>([.. rows.Select(row => new SongFingerprintRow(
            row.WorkId, row.Version, row.TagsJson, row.SoundVector, row.SoundAnalyser, DateTimeOffset.Parse(row.AnalysedAt, System.Globalization.CultureInfo.InvariantCulture)))]);
    }

    public Task SaveAsync(SongFingerprintRow row, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            // A song removed from the Library between being picked and being saved has no work row; its fingerprint is simply not kept.
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO song_fingerprints(work_id, fingerprint_version, tags_json, sound_vector, sound_analyser, analysed_at)
                SELECT @workId, @version, @tagsJson, @soundVector, @soundAnalyser, @analysedAt
                WHERE EXISTS (SELECT 1 FROM works WHERE id = @workId)
                ON CONFLICT(work_id) DO UPDATE SET
                    fingerprint_version = excluded.fingerprint_version,
                    tags_json = excluded.tags_json,
                    sound_vector = excluded.sound_vector,
                    sound_analyser = excluded.sound_analyser,
                    analysed_at = excluded.analysed_at;
                """,
                new
                {
                    workId = row.WorkId,
                    version = row.FingerprintVersion,
                    tagsJson = row.TagsJson,
                    soundVector = row.SoundVector,
                    soundAnalyser = row.SoundAnalyser,
                    analysedAt = row.AnalysedAt.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                }, transaction, cancellationToken: token));
        }, ct);

    /// <summary>Forgets every fingerprint, so the background job makes them all again ("rebuilt on request"). Returns how many were forgotten.</summary>
    public Task<int> ClearAsync(CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition("DELETE FROM song_fingerprints;", transaction: transaction, cancellationToken: token)), ct);

    /// <summary>True when a person is playing something right now (a heartbeat from a playing session within <paramref name="within"/>).</summary>
    public Task<bool> IsAnyoneListeningAsync(DateTimeOffset now, TimeSpan within, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var cutoff = now.Subtract(within).UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var count = connection.ExecuteScalar<long>(new CommandDefinition(
            "SELECT COUNT(1) FROM player_sessions WHERE playback_state = 'playing' AND COALESCE(last_heartbeat_at, updated_at) >= @cutoff;",
            new { cutoff }, cancellationToken: ct));
        return Task.FromResult(count > 0);
    }

    private sealed class StoredRow
    {
        public Guid WorkId { get; init; }
        public int Version { get; init; }
        public string TagsJson { get; init; } = string.Empty;
        public byte[]? SoundVector { get; init; }
        public string? SoundAnalyser { get; init; }
        public string AnalysedAt { get; init; } = string.Empty;
    }
}
