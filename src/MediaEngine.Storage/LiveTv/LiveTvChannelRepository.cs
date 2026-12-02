using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.LiveTv;

/// <summary>
/// The channels of Live TV sources (spec live-tv-and-dvr WP1, WP1b): importing a refreshed list while keeping the person's own names,
/// order and hidden choices, rename, reorder, hide, and which guide channel each one is joined to.
/// </summary>
public sealed class LiveTvChannelRepository(IDatabaseConnection database)
{
    private const string Fields = """
        c.id Id, c.source_id SourceId, c.source_channel_key SourceChannelKey, c.provider_channel_id ProviderChannelId,
        c.guide_number GuideNumber, c.original_name OriginalName, c.user_name UserName, c.group_name GroupName,
        c.sort_order SortOrder, c.is_hidden IsHidden, c.stream_url_protected StreamUrlProtected,
        c.guide_channel_id GuideChannelId, c.guide_match GuideMatch, c.missing_since MissingSince,
        c.created_at CreatedAt, c.updated_at UpdatedAt
        """;

    // A channel is on the watching list when it is listed by its source, not hidden, in a ticked group (or in none), and its source is not paused.
    private const string WatchablePredicate = """
        c.missing_since IS NULL AND c.is_hidden = 0 AND s.status = 'active'
        AND (c.group_name IS NULL OR EXISTS (SELECT 1 FROM live_tv_source_groups g WHERE g.source_id = c.source_id AND g.name = c.group_name AND g.is_enabled = 1))
        """;

    // The administrator's list also shows hidden channels, but still only channels in a ticked group.
    private const string ManageablePredicate = """
        c.missing_since IS NULL
        AND (c.group_name IS NULL OR EXISTS (SELECT 1 FROM live_tv_source_groups g WHERE g.source_id = c.source_id AND g.name = c.group_name AND g.is_enabled = 1))
        """;

    public Task<LiveTvChannel?> FindAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvChannel>(
            $"SELECT {Fields} FROM live_tv_channels c WHERE c.id = @id;", new { id }));
    }

    public Task<LiveTvChannelPage> ListAsync(LiveTvChannelQuery query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var pattern = string.IsNullOrWhiteSpace(query.Search) ? null : "%" + LiveTvSourceRepository.EscapeLike(query.Search.Trim()) + "%";
        var ids = query.ChannelIds is null ? null : GuidSql.ToJsonHexArray(query.ChannelIds);
        var where = $"""
            {(query.WatchableOnly ? WatchablePredicate : ManageablePredicate)}
            AND (@sourceId IS NULL OR c.source_id = @sourceId)
            AND (@ids IS NULL OR c.id IN (SELECT unhex(value) FROM json_each(@ids)))
            AND (@pattern IS NULL OR c.original_name LIKE @pattern ESCAPE '\' OR c.user_name LIKE @pattern ESCAPE '\' OR c.guide_number LIKE @pattern ESCAPE '\')
            """;
        var parameters = new { sourceId = query.SourceId, ids, pattern, limit = query.Limit, offset = query.Offset };
        var total = connection.ExecuteScalar<int>(
            $"SELECT COUNT(*) FROM live_tv_channels c JOIN live_tv_sources s ON s.id = c.source_id WHERE {where};", parameters);
        var items = connection.Query<LiveTvChannel>(
            $"""
            SELECT {Fields} FROM live_tv_channels c JOIN live_tv_sources s ON s.id = c.source_id
            WHERE {where}
            ORDER BY s.created_at, c.sort_order, c.original_name COLLATE NOCASE, c.id
            LIMIT @limit OFFSET @offset;
            """, parameters).ToList();
        return Task.FromResult(new LiveTvChannelPage(items, total));
    }

    /// <summary>The channels of a source that can have a guide: listed by the source and in a ticked group, hidden or not.</summary>
    public Task<IReadOnlyList<LiveTvChannel>> ListForGuideAsync(Guid sourceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvChannel>>(connection.Query<LiveTvChannel>(
            $"""
            SELECT {Fields} FROM live_tv_channels c
            WHERE c.source_id = @sourceId AND {ManageablePredicate}
            ORDER BY c.sort_order, c.id;
            """, new { sourceId }).ToList());
    }

    public Task<IReadOnlyList<LiveTvChannel>> ListUnmatchedAsync(Guid sourceId, int limit, int offset, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvChannel>>(connection.Query<LiveTvChannel>(
            $"""
            SELECT {Fields} FROM live_tv_channels c
            WHERE c.source_id = @sourceId AND c.guide_match = 'unmatched' AND {ManageablePredicate}
            ORDER BY c.sort_order, c.id LIMIT @limit OFFSET @offset;
            """, new { sourceId, limit, offset }).ToList());
    }

    public Task<LiveTvSourceCounts> CountsAsync(Guid sourceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var counts = connection.QuerySingle<(int Channels, int Visible, int Hidden, int Unmatched)>(
            $"""
            SELECT
                COALESCE(SUM(CASE WHEN {ManageablePredicate} THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN {ManageablePredicate} AND c.is_hidden = 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN {ManageablePredicate} AND c.is_hidden = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN {ManageablePredicate} AND c.guide_match = 'unmatched' THEN 1 ELSE 0 END), 0)
            FROM live_tv_channels c WHERE c.source_id = @sourceId;
            """, new { sourceId });
        var groups = connection.QuerySingle<(int Groups, int Enabled)>(
            "SELECT COUNT(*), COALESCE(SUM(is_enabled), 0) FROM live_tv_source_groups WHERE source_id = @sourceId;", new { sourceId });
        return Task.FromResult(new LiveTvSourceCounts(counts.Channels, counts.Visible, counts.Hidden, groups.Groups, groups.Enabled, counts.Unmatched));
    }

    /// <summary>
    /// Applies a refreshed list in one step: new channels are added (after the ones already there, in the list's order), known channels keep
    /// the person's name, order and hidden choice, channels the list no longer holds are marked missing (and removed after
    /// <paramref name="missingRetentionDays"/>), and the groups are brought in line. A group seen for the first time starts ticked unless
    /// <paramref name="newGroupsStartHidden"/> is true (a big playlist). All or nothing, so a failed refresh leaves the last good list.
    /// </summary>
    public Task<RefreshApplyResult> ApplyRefreshAsync(
        Guid sourceId, IReadOnlyList<RefreshedChannel> channels, bool newGroupsStartHidden, DateTimeOffset now, int missingRetentionDays, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            var existing = connection.Query<ExistingRow>(
                "SELECT id Id, source_channel_key [Key], missing_since MissingSince FROM live_tv_channels WHERE source_id = @sourceId;", new { sourceId }, transaction)
                .ToDictionary(row => row.Key, StringComparer.Ordinal);
            var nextOrder = connection.ExecuteScalar<int>(
                "SELECT COALESCE(MAX(sort_order), 0) FROM live_tv_channels WHERE source_id = @sourceId;", new { sourceId }, transaction) + 1;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var added = 0;
            var updated = 0;
            foreach (var channel in channels)
            {
                if (!seen.Add(channel.Key))
                {
                    continue;
                }

                if (existing.TryGetValue(channel.Key, out var known))
                {
                    connection.Execute(
                        """
                        UPDATE live_tv_channels
                        SET provider_channel_id = @ProviderChannelId, guide_number = @GuideNumber, original_name = @Name, group_name = @GroupName,
                            stream_url_protected = @StreamUrlProtected, missing_since = NULL, updated_at = @now
                        WHERE id = @Id;
                        """, new { known.Id, channel.ProviderChannelId, channel.GuideNumber, channel.Name, channel.GroupName, channel.StreamUrlProtected, now }, transaction);
                    updated++;
                }
                else
                {
                    connection.Execute(
                        """
                        INSERT INTO live_tv_channels(id, source_id, source_channel_key, provider_channel_id, guide_number, original_name, group_name,
                            sort_order, is_hidden, stream_url_protected, guide_match, created_at, updated_at)
                        VALUES(@Id, @sourceId, @Key, @ProviderChannelId, @GuideNumber, @Name, @GroupName, @order, 0, @StreamUrlProtected, 'none', @now, @now);
                        """, new { Id = Guid.NewGuid(), sourceId, channel.Key, channel.ProviderChannelId, channel.GuideNumber, channel.Name, channel.GroupName, channel.StreamUrlProtected, order = nextOrder++, now }, transaction);
                    added++;
                }
            }

            var gone = existing.Values.Where(row => !seen.Contains(row.Key) && row.MissingSince is null).Select(row => row.Id).ToList();
            foreach (var id in gone)
            {
                connection.Execute("UPDATE live_tv_channels SET missing_since = @now, updated_at = @now WHERE id = @id;", new { id, now }, transaction);
            }

            connection.Execute(
                "DELETE FROM live_tv_channels WHERE source_id = @sourceId AND missing_since IS NOT NULL AND missing_since < @cutoff;",
                new { sourceId, cutoff = now.AddDays(-Math.Max(0, missingRetentionDays)) }, transaction);

            var groups = channels.Where(channel => channel.GroupName is not null)
                .GroupBy(channel => channel.GroupName!, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Select(channel => channel.Key).Distinct(StringComparer.Ordinal).Count(), StringComparer.Ordinal);
            var knownGroups = connection.Query<string>("SELECT name FROM live_tv_source_groups WHERE source_id = @sourceId;", new { sourceId }, transaction).ToHashSet(StringComparer.Ordinal);
            foreach (var (name, count) in groups)
            {
                if (knownGroups.Contains(name))
                {
                    connection.Execute("UPDATE live_tv_source_groups SET channel_count = @count WHERE source_id = @sourceId AND name = @name;", new { sourceId, name, count }, transaction);
                }
                else
                {
                    connection.Execute(
                        "INSERT INTO live_tv_source_groups(source_id, name, channel_count, is_enabled) VALUES(@sourceId, @name, @count, @enabled);",
                        new { sourceId, name, count, enabled = !newGroupsStartHidden }, transaction);
                }
            }

            foreach (var stale in knownGroups.Where(name => !groups.ContainsKey(name)))
            {
                connection.Execute("DELETE FROM live_tv_source_groups WHERE source_id = @sourceId AND name = @stale;", new { sourceId, stale }, transaction);
            }

            return new RefreshApplyResult(added, updated, gone.Count, groups.Count);
        }, ct);

    /// <summary>Renames and hides or shows channels. Returns how many existed.</summary>
    public Task<int> EditAsync(IReadOnlyList<LiveTvChannelEdit> edits, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            var changed = 0;
            foreach (var edit in edits)
            {
                var name = edit.UserName is null ? null : string.IsNullOrWhiteSpace(edit.UserName) ? string.Empty : edit.UserName.Trim();
                changed += connection.Execute(
                    """
                    UPDATE live_tv_channels
                    SET user_name = CASE WHEN @name IS NULL THEN user_name WHEN @name = '' THEN NULL ELSE @name END,
                        is_hidden = COALESCE(@hidden, is_hidden), updated_at = @now
                    WHERE id = @id;
                    """, new { id = edit.ChannelId, name, hidden = edit.IsHidden, now }, transaction);
            }

            return changed;
        }, ct);

    /// <summary>
    /// Puts the named channels first, in the order given, followed by the source's other channels in the order they had. An id that is not one
    /// of the source's channels is ignored.
    /// </summary>
    public Task SetOrderAsync(Guid sourceId, IReadOnlyList<Guid> orderedIds, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            var current = connection.Query<Guid>(
                "SELECT id FROM live_tv_channels WHERE source_id = @sourceId ORDER BY sort_order, id;", new { sourceId }, transaction).ToList();
            var valid = current.ToHashSet();
            var sequence = orderedIds.Where(valid.Contains).Distinct().ToList();
            var chosen = sequence.ToHashSet();
            sequence.AddRange(current.Where(id => !chosen.Contains(id)));
            for (var position = 0; position < sequence.Count; position++)
            {
                connection.Execute(
                    "UPDATE live_tv_channels SET sort_order = @order, updated_at = @now WHERE id = @id AND sort_order <> @order;",
                    new { id = sequence[position], order = position + 1, now }, transaction);
            }
        }, ct);

    /// <summary>Records which guide channel each channel was joined to. Every channel of the source is reset first, so a channel left out has no guide.</summary>
    public Task SetGuideMatchesAsync(Guid sourceId, IReadOnlyList<(Guid ChannelId, string? GuideChannelId, string Match)> matches, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            connection.Execute(
                "UPDATE live_tv_channels SET guide_channel_id = NULL, guide_match = 'none' WHERE source_id = @sourceId AND (guide_match <> 'none' OR guide_channel_id IS NOT NULL);",
                new { sourceId }, transaction);
            foreach (var (channelId, guideChannelId, match) in matches)
            {
                connection.Execute(
                    "UPDATE live_tv_channels SET guide_channel_id = @guideChannelId, guide_match = @match WHERE id = @channelId AND source_id = @sourceId;",
                    new { channelId, sourceId, guideChannelId, match }, transaction);
            }
        }, ct);

    private sealed class ExistingRow
    {
        public Guid Id { get; set; }
        public string Key { get; set; } = string.Empty;
        public DateTimeOffset? MissingSince { get; set; }
    }
}
