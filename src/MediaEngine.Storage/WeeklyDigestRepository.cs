using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>SQLite implementation of <see cref="IWeeklyDigestRepository"/>, backed by <c>weekly_digests</c> and reading <c>personal_activity</c>.</summary>
public sealed class WeeklyDigestRepository(IDatabaseConnection db) : IWeeklyDigestRepository
{
    public Task<bool> ExistsAsync(Guid profileId, string weekStart, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM weekly_digests WHERE profile_id = @profileId AND week_start = @weekStart;",
            new { profileId, weekStart }, cancellationToken: ct)) > 0);
    }

    public Task<WeeklyDigestActivity> GetActivityAsync(Guid profileId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        // Playback only (My list adds are not activity), and never anything in the Vault. A title is counted once however many sessions
        // it had; a song counts as its own item. started_at is ISO 8601 UTC, so the text comparison is a time comparison.
        var row = connection.QuerySingle<ActivityRow>(new CommandDefinition(
            $"""
            SELECT
              COUNT(DISTINCT CASE WHEN kind = 'watch' THEN {TitleKey} END) AS WatchedTitles,
              COALESCE(SUM(CASE WHEN kind = 'watch' THEN played_seconds END), 0) AS WatchedSeconds,
              COUNT(DISTINCT CASE WHEN kind = 'listen' THEN {TitleKey} END) AS ListenedItems,
              COALESCE(SUM(CASE WHEN kind = 'listen' THEN played_seconds END), 0) AS ListenedSeconds,
              COUNT(DISTINCT CASE WHEN kind = 'read' THEN {TitleKey} END) AS ReadTitles,
              COALESCE(SUM(CASE WHEN kind = 'read' THEN played_seconds END), 0) AS ReadSeconds,
              COUNT(DISTINCT CASE WHEN finished = 1 AND media_type <> 'Music' THEN {TitleKey} END) AS FinishedTitles
              FROM personal_activity
             WHERE profile_id = @profileId AND kind IN ('watch', 'listen', 'read')
               AND started_at >= @from AND started_at < @to
               AND {VaultSql.NotVaultAsset("asset_id")};
            """,
            new { profileId, from = HouseholdMessageRepository.Iso(from), to = HouseholdMessageRepository.Iso(to) }, cancellationToken: ct));
        return Task.FromResult(new WeeklyDigestActivity(
            row.WatchedTitles, row.WatchedSeconds, row.ListenedItems, row.ListenedSeconds, row.ReadTitles, row.ReadSeconds, row.FinishedTitles));
    }

    public Task<bool> AddAsync(Guid profileId, string weekStart, DateTimeOffset generatedAt, string payloadJson, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            return connection.Execute(new CommandDefinition(
                """
                INSERT OR IGNORE INTO weekly_digests (id, profile_id, week_start, generated_at, payload_json)
                VALUES (@id, @profileId, @weekStart, @generatedAt, @payloadJson);
                """,
                new { id = Guid.CreateVersion7(), profileId, weekStart, generatedAt = HouseholdMessageRepository.Iso(generatedAt), payloadJson },
                transaction, cancellationToken: token)) > 0;
        }, ct);

    public Task<IReadOnlyList<StoredWeeklyDigest>> ListForViewerAsync(Guid viewerProfileId, DateTimeOffset generatedSince, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var rows = connection.Query<DigestRow>(new CommandDefinition(
            """
            SELECT d.id AS Id, d.profile_id AS ProfileId, p.display_name AS ProfileName, d.week_start AS WeekStart,
                   d.generated_at AS GeneratedAt, d.payload_json AS PayloadJson
              FROM weekly_digests d
              JOIN profiles p ON p.id = d.profile_id
              LEFT JOIN profile_extras_settings s ON s.profile_id = d.profile_id
             WHERE d.generated_at >= @since
               AND (d.profile_id = @viewer OR (s.digest_enabled = 1 AND s.digest_copy_to_profile_id = @viewer))
               AND NOT EXISTS (SELECT 1 FROM weekly_digest_dismissals x WHERE x.digest_id = d.id AND x.profile_id = @viewer)
             ORDER BY d.generated_at DESC, d.id DESC;
            """,
            new { viewer = viewerProfileId, since = HouseholdMessageRepository.Iso(generatedSince) }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<StoredWeeklyDigest>>(rows
            .Select(row => new StoredWeeklyDigest(
                row.Id, row.ProfileId, row.ProfileName, row.WeekStart,
                DateTimeOffset.Parse(row.GeneratedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), row.PayloadJson))
            .ToList());
    }

    public Task<bool> DismissAsync(Guid digestId, Guid viewerProfileId, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var visible = connection.ExecuteScalar<long>(new CommandDefinition(
                """
                SELECT COUNT(*)
                  FROM weekly_digests d
                  LEFT JOIN profile_extras_settings s ON s.profile_id = d.profile_id
                 WHERE d.id = @digestId
                   AND (d.profile_id = @viewer OR (s.digest_enabled = 1 AND s.digest_copy_to_profile_id = @viewer));
                """,
                new { digestId, viewer = viewerProfileId }, transaction, cancellationToken: token));
            if (visible == 0)
            {
                return false;
            }

            connection.Execute(new CommandDefinition(
                "INSERT OR IGNORE INTO weekly_digest_dismissals (digest_id, profile_id, dismissed_at) VALUES (@digestId, @viewer, @at);",
                new { digestId, viewer = viewerProfileId, at = HouseholdMessageRepository.Iso(now) }, transaction, cancellationToken: token));
            return true;
        }, ct);

    public Task<int> DeleteGeneratedBeforeAsync(DateTimeOffset before, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            return connection.Execute(new CommandDefinition(
                "DELETE FROM weekly_digests WHERE generated_at < @before;",
                new { before = HouseholdMessageRepository.Iso(before) }, transaction, cancellationToken: token));
        }, ct);

    // A title is its work, or its lower-cased name when the history row has no work; a song is one item per track.
    private const string TitleKey = "CASE WHEN work_id IS NULL THEN 'T' || LOWER(title) ELSE HEX(work_id) END";

    private sealed class ActivityRow
    {
        public int WatchedTitles { get; set; }
        public long WatchedSeconds { get; set; }
        public int ListenedItems { get; set; }
        public long ListenedSeconds { get; set; }
        public int ReadTitles { get; set; }
        public long ReadSeconds { get; set; }
        public int FinishedTitles { get; set; }
    }

    private sealed class DigestRow
    {
        public Guid Id { get; set; }
        public Guid ProfileId { get; set; }
        public string ProfileName { get; set; } = string.Empty;
        public string WeekStart { get; set; } = string.Empty;
        public string GeneratedAt { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
    }
}
