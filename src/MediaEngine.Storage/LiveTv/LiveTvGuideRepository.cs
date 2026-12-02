using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.LiveTv;

/// <summary>The Live TV guide, a rolling window of programs per channel (spec live-tv-and-dvr WP2).</summary>
public sealed class LiveTvGuideRepository(IDatabaseConnection database)
{
    private const string Fields = """
        id Id, channel_id ChannelId, source_id SourceId, origin Origin, starts_at StartsAt, ends_at EndsAt, title Title, subtitle Subtitle,
        description Description, category Category, content_rating ContentRating, season_number SeasonNumber, episode_number EpisodeNumber
        """;

    /// <summary>
    /// Replaces everything one source holds from one origin with <paramref name="entries"/>, all or nothing, so a failed import leaves the
    /// last good guide. An entry whose channel and start repeat one already in the set is dropped. Returns how many were stored.
    /// </summary>
    public Task<int> ReplaceAsync(Guid sourceId, string origin, IEnumerable<LiveTvGuideEntry> entries, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            connection.Execute("DELETE FROM live_tv_guide_entries WHERE source_id = @sourceId AND origin = @origin;", new { sourceId, origin }, transaction);
            var stored = 0;
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                stored += connection.Execute(
                    """
                    INSERT OR IGNORE INTO live_tv_guide_entries(channel_id, source_id, origin, starts_at, ends_at, title, subtitle, description,
                        category, content_rating, season_number, episode_number)
                    VALUES(@ChannelId, @SourceId, @Origin, @StartsAt, @EndsAt, @Title, @Subtitle, @Description, @Category, @ContentRating, @SeasonNumber, @EpisodeNumber);
                    """,
                    new
                    {
                        entry.ChannelId,
                        SourceId = sourceId,
                        Origin = origin,
                        StartsAt = entry.StartsAt.ToUniversalTime(),
                        EndsAt = entry.EndsAt.ToUniversalTime(),
                        entry.Title,
                        entry.Subtitle,
                        entry.Description,
                        entry.Category,
                        entry.ContentRating,
                        entry.SeasonNumber,
                        entry.EpisodeNumber,
                    }, transaction);
            }

            return stored;
        }, ct);

    /// <summary>Drops what has left the window: programs that ended before <paramref name="keepFrom"/> and programs that start after <paramref name="keepUntil"/>.</summary>
    public Task<int> PruneAsync(DateTimeOffset keepFrom, DateTimeOffset keepUntil, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            "DELETE FROM live_tv_guide_entries WHERE ends_at < @keepFrom OR starts_at > @keepUntil;",
            new { keepFrom = keepFrom.ToUniversalTime(), keepUntil = keepUntil.ToUniversalTime() }, transaction), ct);

    /// <summary>
    /// For each given channel and origin, the program on now and the next one: the first two programs that have not ended by
    /// <paramref name="at"/>, earliest first. The caller picks the origin to trust.
    /// </summary>
    public Task<IReadOnlyList<LiveTvGuideEntry>> ListNowAndNextAsync(IReadOnlyList<Guid> channelIds, DateTimeOffset at, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (channelIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<LiveTvGuideEntry>>([]);
        }

        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvGuideEntry>>(connection.Query<LiveTvGuideEntry>(
            $"""
            SELECT {Fields} FROM (
                SELECT e.*, ROW_NUMBER() OVER (PARTITION BY e.channel_id, e.origin ORDER BY e.starts_at) AS position
                FROM live_tv_guide_entries e
                WHERE e.channel_id IN (SELECT unhex(value) FROM json_each(@ids)) AND e.ends_at > @at
            ) WHERE position <= 2
            ORDER BY channel_id, starts_at;
            """, new { ids = GuidSql.ToJsonHexArray(channelIds), at = at.ToUniversalTime() }).ToList());
    }

    /// <summary>One guide entry by its id, or null when it has left the window.</summary>
    public Task<LiveTvGuideEntry?> FindEntryAsync(long id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvGuideEntry>($"SELECT {Fields} FROM live_tv_guide_entries WHERE id = @id;", new { id }));
    }

    /// <summary>Every program of the given channels that starts in a time span, earliest first, from both origins (the caller picks the origin to trust).</summary>
    public Task<IReadOnlyList<LiveTvGuideEntry>> ListStartingBetweenAsync(IReadOnlyList<Guid> channelIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (channelIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<LiveTvGuideEntry>>([]);
        }

        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvGuideEntry>>(connection.Query<LiveTvGuideEntry>(
            $"""
            SELECT {Fields} FROM live_tv_guide_entries
            WHERE channel_id IN (SELECT unhex(value) FROM json_each(@ids)) AND starts_at >= @from AND starts_at < @to
            ORDER BY starts_at, id;
            """, new { ids = GuidSql.ToJsonHexArray(channelIds), from = from.ToUniversalTime(), to = to.ToUniversalTime() }).ToList());
    }

    /// <summary>The program on a channel at a moment (the tuner's own guide first, as everywhere), or null when the guide has nothing for it.</summary>
    public Task<LiveTvGuideEntry?> FindOnAtAsync(Guid channelId, DateTimeOffset at, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QueryFirstOrDefault<LiveTvGuideEntry>(
            $"""
            SELECT {Fields} FROM live_tv_guide_entries
            WHERE channel_id = @channelId AND starts_at <= @at AND ends_at > @at
            ORDER BY CASE origin WHEN 'tuner' THEN 0 ELSE 1 END, starts_at DESC, id LIMIT 1;
            """, new { channelId, at = at.ToUniversalTime() }));
    }

    public Task<int> CountAsync(Guid sourceId, string origin, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM live_tv_guide_entries WHERE source_id = @sourceId AND origin = @origin;", new { sourceId, origin }));
    }
}
