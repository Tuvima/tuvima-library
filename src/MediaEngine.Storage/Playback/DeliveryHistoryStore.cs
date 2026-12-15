using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

public sealed record DeliveryInterval(Guid SessionId, long StartMs, long EndMs, bool IsStart, string Method);

public sealed class DeliveryRow
{
    public Guid SessionId { get; init; }
    public long StartMs { get; init; }
    public long EndMs { get; init; }
    public bool IsStart { get; init; }
    public string Method { get; init; } = "";
    public Guid ProfileId { get; init; }
    public string Profile { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Device { get; init; }
    public string? Client { get; init; }
    public Guid LibraryId { get; init; }
    public string Kind { get; init; } = "";
    public string MediaType { get; init; } = "";
    public string Connection { get; init; } = "";
    public string Outcome { get; init; } = "";
    public string StartedAt { get; init; } = "";
    public string LastSeen { get; init; } = "";
    public double PositionSeconds { get; init; }
    public double? DurationSeconds { get; init; }
}

/// <summary>Only the interval is new data. Resolve identity and title at read time so removal is immediate.</summary>
public sealed class DeliveryHistoryStore(IDatabaseConnection database)
{
    public const int Limit = 100000;
    private const string Purge = """
        DELETE FROM delivery_intervals WHERE end_ms <=
            (SELECT @now - keep_days * 86400000 FROM delivery_history_policy WHERE id=1);
        """;

    public Task SetRetentionAsync(int days, long now, CancellationToken ct)
    {
        if (days is not (0 or 1 or 7 or 30))
        {
            throw new ArgumentOutOfRangeException(nameof(days));
        }

        return database.ExecuteWriteAsync((db, tx, _) =>
        {
            db.Execute("""
                UPDATE delivery_history_policy SET keep_days=@days,
                    collecting_since=CASE WHEN keep_days=0 OR @days=0 THEN @now
                        ELSE MAX(collecting_since, @now - @days * 86400000) END WHERE id=1;
                """, new { days, now }, tx);
            db.Execute(days == 0 ? "DELETE FROM delivery_intervals;" : Purge, new { now }, tx);
        }, ct);
    }

    public Task AppendAsync(IReadOnlyList<DeliveryInterval> batch, long now, bool expire, CancellationToken ct) =>
        database.ExecuteWriteAsync((db, tx, token) =>
        {
            if (expire)
            {
                db.Execute(Purge, new { now }, tx);
            }

            foreach (var item in batch)
            {
                token.ThrowIfCancellationRequested();
                db.Execute("""
                    INSERT OR IGNORE INTO delivery_intervals(session_id,start_ms,end_ms,is_start,method)
                    SELECT @SessionId,@StartMs,@EndMs,@IsStart,@Method
                    FROM personal_activity a JOIN delivery_history_policy p ON p.id=1
                    WHERE a.telemetry_session_id=@SessionId AND a.kind IN ('watch','listen')
                        AND NOT EXISTS (SELECT 1 FROM playback_telemetry_sessions t
                            JOIN view_personal_spaces v ON v.library_id=t.library_id WHERE t.id=@SessionId)
                        AND p.keep_days>0 AND @StartMs>=p.collecting_since AND @EndMs>@now-p.keep_days*86400000;
                    """, new { item.SessionId, item.StartMs, item.EndMs, item.IsStart, item.Method, now }, tx);
            }
        }, ct);

    public (int Days, List<DeliveryRow> Rows) Read(long since, long until, long now, string kind, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var days = db.ExecuteScalar<int>("SELECT keep_days FROM delivery_history_policy WHERE id=1");
        if (days == 0)
        {
            return (0, []);
        }

        since = Math.Max(since, now - days * 86400000L);
        var rows = db.Query<DeliveryRow>(new CommandDefinition($"""
            SELECT d.session_id AS SessionId, d.start_ms AS StartMs, d.end_ms AS EndMs, d.is_start AS IsStart, d.method,
                   a.profile_id AS ProfileId, p.display_name AS Profile,
                   a.title || COALESCE(' · ' || a.subtitle,'') AS Title, a.device_name AS Device,
                   t.client_name || COALESCE(' ' || t.client_version,'') AS Client,
                   t.library_id AS LibraryId, a.kind, a.media_type AS MediaType,
                   COALESCE(t.connection_type,'unknown') AS Connection, COALESCE(t.completion_reason,t.state) AS Outcome,
                   t.started_at AS StartedAt,t.last_observed_at AS LastSeen,
                   t.last_position_seconds AS PositionSeconds,t.duration_seconds AS DurationSeconds
            FROM delivery_intervals d
            JOIN personal_activity a ON a.telemetry_session_id=d.session_id
            JOIN profiles p ON p.id=a.profile_id
            JOIN playback_telemetry_sessions t ON t.id=d.session_id AND t.profile_id=a.profile_id
            WHERE d.end_ms>=@since AND d.end_ms<=@now AND d.start_ms<@until AND a.kind=@kind
                AND (d.end_ms>@since OR d.start_ms=d.end_ms)
                AND NOT EXISTS (SELECT 1 FROM view_personal_spaces v WHERE v.library_id=t.library_id)
                AND {VaultSql.NotVaultAsset("a.asset_id")}
            ORDER BY d.end_ms DESC LIMIT {Limit + 1}
            """, new { since, until, now, kind }, cancellationToken: ct)).AsList();
        return (days, rows);
    }
}
