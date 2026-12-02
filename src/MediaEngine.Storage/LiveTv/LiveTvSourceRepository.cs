using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.LiveTv;

/// <summary>Live TV sources and their playlist groups (spec live-tv-and-dvr WP1, WP1b). Holds no provider address: those are in the encrypted keys store.</summary>
public sealed class LiveTvSourceRepository(IDatabaseConnection database)
{
    private const string SourceFields = """
        id Id, kind Kind, name Name, status Status, device_id DeviceId, device_model DeviceModel, device_address DeviceAddress,
        tuner_count TunerCount, max_streams MaxStreams, playlist_location_kind PlaylistLocationKind, guide_location_kind GuideLocationKind,
        refresh_interval_minutes RefreshIntervalMinutes, next_refresh_at NextRefreshAt, last_refresh_at LastRefreshAt,
        last_good_refresh_at LastGoodRefreshAt, last_refresh_ok LastRefreshOk, last_refresh_note LastRefreshNote,
        guide_last_import_at GuideLastImportAt, created_at CreatedAt, updated_at UpdatedAt
        """;

    public Task<IReadOnlyList<LiveTvSource>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvSource>>(connection.Query<LiveTvSource>(
            $"SELECT {SourceFields} FROM live_tv_sources ORDER BY created_at, id;").ToList());
    }

    public Task<LiveTvSource?> FindAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvSource>(
            $"SELECT {SourceFields} FROM live_tv_sources WHERE id = @id;", new { id }));
    }

    public Task<LiveTvSource?> FindByDeviceIdAsync(string deviceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvSource>(
            $"SELECT {SourceFields} FROM live_tv_sources WHERE device_id = @deviceId;", new { deviceId }));
    }

    public Task<int> CountAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int>("SELECT COUNT(*) FROM live_tv_sources;"));
    }

    public Task AddAsync(LiveTvSource source, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            INSERT INTO live_tv_sources(id, kind, name, status, device_id, device_model, device_address, tuner_count, max_streams,
                playlist_location_kind, guide_location_kind, refresh_interval_minutes, next_refresh_at, last_refresh_at,
                last_good_refresh_at, last_refresh_ok, last_refresh_note, guide_last_import_at, created_at, updated_at)
            VALUES(@Id, @Kind, @Name, @Status, @DeviceId, @DeviceModel, @DeviceAddress, @TunerCount, @MaxStreams,
                @PlaylistLocationKind, @GuideLocationKind, @RefreshIntervalMinutes, @NextRefreshAt, @LastRefreshAt,
                @LastGoodRefreshAt, @LastRefreshOk, @LastRefreshNote, @GuideLastImportAt, @CreatedAt, @UpdatedAt);
            """, source, transaction), ct);

    /// <summary>Saves what a person can change on a source: its name, whether it is paused, its stream limit, where its playlist and guide come from, and its schedule.</summary>
    public Task<bool> UpdateAsync(LiveTvSource source, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            UPDATE live_tv_sources
            SET name = @Name, status = @Status, max_streams = @MaxStreams, playlist_location_kind = @PlaylistLocationKind,
                guide_location_kind = @GuideLocationKind, refresh_interval_minutes = @RefreshIntervalMinutes,
                next_refresh_at = @NextRefreshAt, updated_at = @UpdatedAt
            WHERE id = @Id;
            """, source, transaction) == 1, ct);

    /// <summary>Records how a refresh went. A good one also records the time of the last good list; a failed one leaves the list as it was.</summary>
    public Task RecordRefreshAsync(
        Guid id, DateTimeOffset attemptedAt, bool ok, string? note, DateTimeOffset? nextRefreshAt, bool guideImported, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            UPDATE live_tv_sources
            SET last_refresh_at = @attemptedAt, last_refresh_ok = @ok, last_refresh_note = @note,
                last_good_refresh_at = CASE WHEN @ok = 1 THEN @attemptedAt ELSE last_good_refresh_at END,
                guide_last_import_at = CASE WHEN @guideImported = 1 THEN @attemptedAt ELSE guide_last_import_at END,
                next_refresh_at = CASE WHEN refresh_interval_minutes > 0 THEN @nextRefreshAt ELSE NULL END,
                updated_at = @attemptedAt
            WHERE id = @id;
            """, new { id, attemptedAt, ok, note, nextRefreshAt, guideImported }, transaction), ct);

    /// <summary>Sources on a schedule whose next refresh has come, and that are not paused.</summary>
    public Task<IReadOnlyList<LiveTvSource>> ListDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvSource>>(connection.Query<LiveTvSource>(
            $"""
            SELECT {SourceFields} FROM live_tv_sources
            WHERE refresh_interval_minutes > 0 AND status = 'active' AND (next_refresh_at IS NULL OR next_refresh_at <= @now)
            ORDER BY next_refresh_at, id;
            """, new { now }).ToList());
    }

    /// <summary>Moves a source's next scheduled refresh without recording an attempt (used when a refresh has just been queued).</summary>
    public Task SetNextRefreshAsync(Guid id, DateTimeOffset? nextRefreshAt, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            "UPDATE live_tv_sources SET next_refresh_at = @nextRefreshAt WHERE id = @id;", new { id, nextRefreshAt }, transaction), ct);

    /// <summary>Removes a source; its channels, groups and guide go with it.</summary>
    public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            "DELETE FROM live_tv_sources WHERE id = @id;", new { id }, transaction) == 1, ct);

    public Task<IReadOnlyList<LiveTvGroup>> ListGroupsAsync(Guid sourceId, string? search, int limit, int offset, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var pattern = string.IsNullOrWhiteSpace(search) ? null : "%" + EscapeLike(search.Trim()) + "%";
        return Task.FromResult<IReadOnlyList<LiveTvGroup>>(connection.Query<LiveTvGroup>(
            """
            SELECT source_id SourceId, name Name, channel_count ChannelCount, is_enabled IsEnabled
            FROM live_tv_source_groups
            WHERE source_id = @sourceId AND (@pattern IS NULL OR name LIKE @pattern ESCAPE '\')
            ORDER BY name COLLATE NOCASE LIMIT @limit OFFSET @offset;
            """, new { sourceId, pattern, limit, offset }).ToList());
    }

    public Task<int> CountGroupsAsync(Guid sourceId, string? search, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var pattern = string.IsNullOrWhiteSpace(search) ? null : "%" + EscapeLike(search.Trim()) + "%";
        return Task.FromResult(connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM live_tv_source_groups WHERE source_id = @sourceId AND (@pattern IS NULL OR name LIKE @pattern ESCAPE '\\');",
            new { sourceId, pattern }));
    }

    /// <summary>Ticks or unticks groups by name. A name the playlist does not have is ignored. Returns how many groups changed.</summary>
    public Task<int> SetGroupsEnabledAsync(Guid sourceId, IReadOnlyDictionary<string, bool> enabledByName, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            var changed = 0;
            foreach (var (name, enabled) in enabledByName)
            {
                changed += connection.Execute(
                    "UPDATE live_tv_source_groups SET is_enabled = @enabled WHERE source_id = @sourceId AND name = @name AND is_enabled <> @enabled;",
                    new { sourceId, name, enabled }, transaction);
            }

            return changed;
        }, ct);

    internal static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
