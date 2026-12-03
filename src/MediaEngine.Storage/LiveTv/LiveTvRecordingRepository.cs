using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.LiveTv;

/// <summary>
/// The recording side of Live TV (spec live-tv-and-dvr WP4, WP5): where recordings go, who may record, series rules and the recording rows,
/// which are the durable jobs the scheduler works from.
/// </summary>
public sealed class LiveTvRecordingRepository(IDatabaseConnection database)
{
    private const string RuleFields = """
        id Id, profile_id ProfileId, scope Scope, title Title, title_key TitleKey, channel_id ChannelId, channel_name ChannelName, keep_last KeepLast,
        start_early_seconds StartEarlySeconds, end_late_seconds EndLateSeconds, status Status, last_note LastNote, created_at CreatedAt, updated_at UpdatedAt
        """;

    private const string RecordingFields = """
        id Id, rule_id RuleId, profile_id ProfileId, channel_id ChannelId, channel_name ChannelName, source_id SourceId, source_name SourceName, title Title,
        title_key TitleKey, subtitle Subtitle, description Description, season_number SeasonNumber, episode_number EpisodeNumber, content_rating ContentRating,
        program_key ProgramKey, program_starts_at ProgramStartsAt, program_ends_at ProgramEndsAt, starts_at StartsAt, ends_at EndsAt, status Status,
        status_note StatusNote, attempts Attempts, file_path FilePath, file_bytes FileBytes, started_at StartedAt, finished_at FinishedAt,
        handed_to_library_at HandedToLibraryAt, created_at CreatedAt, updated_at UpdatedAt
        """;

    // ---- Settings ----

    public Task<LiveTvRecordingSettings?> GetSettingsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvRecordingSettings>(
            """
            SELECT recordings_folder RecordingsFolder, destination_library_id DestinationLibraryId, destination_source_id DestinationSourceId, updated_at UpdatedAt
            FROM live_tv_recording_settings WHERE id = 1;
            """));
    }

    public Task SaveSettingsAsync(LiveTvRecordingSettings settings, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            INSERT INTO live_tv_recording_settings(id, recordings_folder, destination_library_id, destination_source_id, updated_at)
            VALUES(1, @RecordingsFolder, @DestinationLibraryId, @DestinationSourceId, @UpdatedAt)
            ON CONFLICT(id) DO UPDATE SET recordings_folder = excluded.recordings_folder, destination_library_id = excluded.destination_library_id,
                destination_source_id = excluded.destination_source_id, updated_at = excluded.updated_at;
            """, settings, transaction), ct);

    // ---- Permissions ----

    public Task<IReadOnlyList<LiveTvRecordingPermission>> ListPermissionsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecordingPermission>>([.. connection.Query<PermissionRow>(
            "SELECT profile_id ProfileId, allowed Allowed FROM live_tv_recording_permissions;").Select(row => new LiveTvRecordingPermission(row.ProfileId, row.Allowed))]);
    }

    /// <summary>The stored choice for a profile, or null when the administrator has not chosen (the default applies).</summary>
    public Task<bool?> FindPermissionAsync(Guid profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int?>(
            "SELECT allowed FROM live_tv_recording_permissions WHERE profile_id = @profileId;", new { profileId }) is { } allowed ? allowed == 1 : (bool?)null);
    }

    /// <summary>Sets the choice for a profile; a null choice goes back to the default.</summary>
    public Task SetPermissionAsync(Guid profileId, bool? allowed, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) =>
        {
            if (allowed is null)
            {
                return connection.Execute("DELETE FROM live_tv_recording_permissions WHERE profile_id = @profileId;", new { profileId }, transaction);
            }

            return connection.Execute(
                """
                INSERT INTO live_tv_recording_permissions(profile_id, allowed, updated_at) VALUES(@profileId, @allowed, @now)
                ON CONFLICT(profile_id) DO UPDATE SET allowed = excluded.allowed, updated_at = excluded.updated_at;
                """, new { profileId, allowed, now = now.ToUniversalTime() }, transaction);
        }, ct);

    // ---- Rules ----

    public Task AddRuleAsync(LiveTvRecordingRule rule, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            INSERT INTO live_tv_recording_rules(id, profile_id, scope, title, title_key, channel_id, channel_name, keep_last, start_early_seconds,
                end_late_seconds, status, last_note, created_at, updated_at)
            VALUES(@Id, @ProfileId, @Scope, @Title, @TitleKey, @ChannelId, @ChannelName, @KeepLast, @StartEarlySeconds,
                @EndLateSeconds, @Status, @LastNote, @CreatedAt, @UpdatedAt);
            """, rule, transaction), ct);

    public Task<LiveTvRecordingRule?> FindRuleAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvRecordingRule>(
            $"SELECT {RuleFields} FROM live_tv_recording_rules WHERE id = @id;", new { id }));
    }

    /// <summary>Every rule, or one profile's, oldest first.</summary>
    public Task<IReadOnlyList<LiveTvRecordingRule>> ListRulesAsync(Guid? profileId, bool activeOnly = false, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecordingRule>>(connection.Query<LiveTvRecordingRule>(
            $"""
            SELECT {RuleFields} FROM live_tv_recording_rules
            WHERE (@profileId IS NULL OR profile_id = @profileId) AND (@activeOnly = 0 OR status = 'active')
            ORDER BY created_at, id;
            """, new { profileId, activeOnly }).ToList());
    }

    public Task<int> CountRulesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int>("SELECT COUNT(*) FROM live_tv_recording_rules;"));
    }

    /// <summary>Saves what a person can change on a rule.</summary>
    public Task<bool> UpdateRuleAsync(LiveTvRecordingRule rule, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            UPDATE live_tv_recording_rules
            SET scope = @Scope, keep_last = @KeepLast, start_early_seconds = @StartEarlySeconds, end_late_seconds = @EndLateSeconds,
                status = @Status, last_note = @LastNote, updated_at = @UpdatedAt
            WHERE id = @Id;
            """, rule, transaction) == 1, ct);

    public Task SetRuleNoteAsync(Guid id, string? note, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            "UPDATE live_tv_recording_rules SET last_note = @note, updated_at = @now WHERE id = @id AND IFNULL(last_note, '') <> IFNULL(@note, '');",
            new { id, note, now = now.ToUniversalTime() }, transaction), ct);

    /// <summary>Removes a rule. Its recordings stay, no longer tied to it.</summary>
    public Task<bool> DeleteRuleAsync(Guid id, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            "DELETE FROM live_tv_recording_rules WHERE id = @id;", new { id }, transaction) == 1, ct);

    // ---- Recordings ----

    public Task AddAsync(LiveTvRecording recording, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            INSERT INTO live_tv_recordings(id, rule_id, profile_id, channel_id, channel_name, source_id, source_name, title, title_key, subtitle, description,
                season_number, episode_number, content_rating, program_key, program_starts_at, program_ends_at, starts_at, ends_at, status, status_note,
                attempts, file_path, file_bytes, started_at, finished_at, handed_to_library_at, created_at, updated_at)
            VALUES(@Id, @RuleId, @ProfileId, @ChannelId, @ChannelName, @SourceId, @SourceName, @Title, @TitleKey, @Subtitle, @Description,
                @SeasonNumber, @EpisodeNumber, @ContentRating, @ProgramKey, @ProgramStartsAt, @ProgramEndsAt, @StartsAt, @EndsAt, @Status, @StatusNote,
                @Attempts, @FilePath, @FileBytes, @StartedAt, @FinishedAt, @HandedToLibraryAt, @CreatedAt, @UpdatedAt);
            """, Parameters(recording), transaction), ct);

    public Task<LiveTvRecording?> FindAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<LiveTvRecording>(
            $"SELECT {RecordingFields} FROM live_tv_recordings WHERE id = @id;", new { id }));
    }

    public Task<LiveTvRecordingPage> ListAsync(LiveTvRecordingQuery query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var statuses = query.Statuses is { Count: > 0 } ? System.Text.Json.JsonSerializer.Serialize(query.Statuses) : null;
        var where = """
            (@statuses IS NULL OR status IN (SELECT value FROM json_each(@statuses)))
            AND (@profileId IS NULL OR profile_id = @profileId)
            AND (@titleKey IS NULL OR title_key = @titleKey)
            AND (@ruleId IS NULL OR rule_id = @ruleId)
            """;
        var parameters = new { statuses, profileId = query.ProfileId, titleKey = query.TitleKey, ruleId = query.RuleId, limit = query.Limit, offset = query.Offset };
        var total = connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM live_tv_recordings WHERE {where};", parameters);
        var order = query.NewestFirst ? "starts_at DESC, id" : "starts_at, id";
        var items = connection.Query<LiveTvRecording>(
            $"SELECT {RecordingFields} FROM live_tv_recordings WHERE {where} ORDER BY {order} LIMIT @limit OFFSET @offset;", parameters).ToList();
        return Task.FromResult(new LiveTvRecordingPage(items, total));
    }

    /// <summary>The recordings in the given states, soonest first. For the scheduler, which works through all of them.</summary>
    public Task<IReadOnlyList<LiveTvRecording>> ListByStatusAsync(IReadOnlyList<string> statuses, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecording>>(connection.Query<LiveTvRecording>(
            $"SELECT {RecordingFields} FROM live_tv_recordings WHERE status IN (SELECT value FROM json_each(@statuses)) ORDER BY starts_at, created_at, id;",
            new { statuses = System.Text.Json.JsonSerializer.Serialize(statuses) }).ToList());
    }

    /// <summary>The recordings of one source that hold or will hold a stream at some point in a time span (scheduled or recording).</summary>
    public Task<IReadOnlyList<LiveTvRecording>> ListBookedOverlappingAsync(Guid sourceId, DateTimeOffset from, DateTimeOffset to, Guid? exceptId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecording>>(connection.Query<LiveTvRecording>(
            $"""
            SELECT {RecordingFields} FROM live_tv_recordings
            WHERE source_id = @sourceId AND status IN ('scheduled', 'recording') AND starts_at < @to AND ends_at > @from
                AND (@exceptId IS NULL OR id <> @exceptId)
            ORDER BY starts_at, created_at, id;
            """, new { sourceId, from = from.ToUniversalTime(), to = to.ToUniversalTime(), exceptId }).ToList());
    }

    /// <summary>
    /// True when a recording of this program is already booked or made and still counts: on the same channel at the same time (any status except
    /// cancelled, failed and missed), or, when <paramref name="programKey"/> is given, an episode with that key anywhere in a counting state.
    /// </summary>
    public Task<bool> ExistsAsync(Guid channelId, DateTimeOffset programStartsAt, string? titleKey, string? programKey, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int>(
            """
            SELECT EXISTS(
                SELECT 1 FROM live_tv_recordings
                WHERE (channel_id = @channelId AND program_starts_at = @programStartsAt AND status NOT IN ('cancelled', 'failed', 'missed'))
                   OR (@programKey IS NOT NULL AND title_key = @titleKey AND program_key = @programKey AND status IN ('scheduled', 'conflict', 'recording', 'recorded', 'partial')));
            """, new { channelId, programStartsAt = programStartsAt.ToUniversalTime(), titleKey, programKey }) == 1);
    }

    /// <summary>The recording of a program on a channel that still counts (anything but cancelled, failed and missed), or null.</summary>
    public Task<LiveTvRecording?> FindForProgramAsync(Guid channelId, DateTimeOffset programStartsAt, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QueryFirstOrDefault<LiveTvRecording>(
            $"""
            SELECT {RecordingFields} FROM live_tv_recordings
            WHERE channel_id = @channelId AND program_starts_at = @programStartsAt AND status NOT IN ('cancelled', 'failed', 'missed')
            ORDER BY created_at LIMIT 1;
            """, new { channelId, programStartsAt = programStartsAt.ToUniversalTime() }));
    }

    /// <summary>Saves what the scheduler and the recorder change on a row: its state and note, its file, its times and its tries.</summary>
    public Task<bool> UpdateAsync(LiveTvRecording recording, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            UPDATE live_tv_recordings
            SET status = @Status, status_note = @StatusNote, attempts = @Attempts, file_path = @FilePath, file_bytes = @FileBytes,
                started_at = @StartedAt, finished_at = @FinishedAt, handed_to_library_at = @HandedToLibraryAt,
                starts_at = @StartsAt, ends_at = @EndsAt, updated_at = @UpdatedAt
            WHERE id = @Id;
            """, Parameters(recording), transaction) == 1, ct);

    /// <summary>Moves a scheduled recording to recording, once. False when something else already did, so one recording is never started twice.</summary>
    public Task<bool> TryClaimAsync(Guid id, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            """
            UPDATE live_tv_recordings SET status = 'recording', started_at = COALESCE(started_at, @now), attempts = attempts + 1, updated_at = @now
            WHERE id = @id AND status = 'scheduled';
            """, new { id, now = now.ToUniversalTime() }, transaction) == 1, ct);

    /// <summary>Removes a finished row (cancelled, missed or failed) the person cleared. A booked or running one is never removed here.</summary>
    public Task<bool> DeleteFinishedAsync(Guid id, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, _) => connection.Execute(
            "DELETE FROM live_tv_recordings WHERE id = @id AND status IN ('cancelled', 'missed', 'failed', 'conflict');", new { id }, transaction) == 1, ct);

    public Task<int> CountAsync(IReadOnlyList<string> statuses, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM live_tv_recordings WHERE status IN (SELECT value FROM json_each(@statuses));",
            new { statuses = System.Text.Json.JsonSerializer.Serialize(statuses) }));
    }

    /// <summary>Bytes the recordings have written, for "space used".</summary>
    public Task<long> SumBytesAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<long>(
            "SELECT IFNULL(SUM(file_bytes), 0) FROM live_tv_recordings WHERE status IN ('recording', 'recorded', 'partial');"));
    }

    /// <summary>The shows among the finished recordings, for the Recorded list grouped by show.</summary>
    public Task<IReadOnlyList<LiveTvRecordedShow>> ListRecordedShowsAsync(Guid? profileId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecordedShow>>([.. connection.Query<ShowRow>(
            """
            SELECT title_key TitleKey, MIN(title) Title, COUNT(*) Recordings, IFNULL(SUM(file_bytes), 0) TotalBytes, MAX(program_starts_at) LatestProgramStartsAt
            FROM live_tv_recordings
            WHERE status IN ('recorded', 'partial') AND (@profileId IS NULL OR profile_id = @profileId)
            GROUP BY title_key ORDER BY MIN(title) COLLATE NOCASE, title_key;
            """, new { profileId }).Select(row => new LiveTvRecordedShow(row.TitleKey, row.Title, row.Recordings, row.TotalBytes, ParseTime(row.LatestProgramStartsAt)))]);
    }

    /// <summary>A rule's finished recordings, oldest program first, so "keep last N" can see which are beyond the newest N.</summary>
    public Task<IReadOnlyList<LiveTvRecording>> ListRecordedForRuleAsync(Guid ruleId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecording>>(connection.Query<LiveTvRecording>(
            $"SELECT {RecordingFields} FROM live_tv_recordings WHERE rule_id = @ruleId AND status IN ('recorded', 'partial') ORDER BY program_starts_at, id;",
            new { ruleId }).ToList());
    }

    /// <summary>Finished recordings with a file that were not yet handed to the library.</summary>
    public Task<IReadOnlyList<LiveTvRecording>> ListNotHandedToLibraryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult<IReadOnlyList<LiveTvRecording>>(connection.Query<LiveTvRecording>(
            $"""
            SELECT {RecordingFields} FROM live_tv_recordings
            WHERE status IN ('recorded', 'partial') AND handed_to_library_at IS NULL AND file_path IS NOT NULL
            ORDER BY finished_at, id;
            """).ToList());
    }

    // Rows read before they are shaped: Dapper fills settable properties, and the aggregate columns come back as plain text and numbers.
    private sealed class PermissionRow
    {
        public Guid ProfileId { get; set; }
        public bool Allowed { get; set; }
    }

    private sealed class ShowRow
    {
        public string TitleKey { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public int Recordings { get; set; }
        public long TotalBytes { get; set; }
        public string LatestProgramStartsAt { get; set; } = string.Empty;
    }

    private static DateTimeOffset ParseTime(string value) =>
        DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);

    private static object Parameters(LiveTvRecording recording) => new
    {
        recording.Id,
        recording.RuleId,
        recording.ProfileId,
        recording.ChannelId,
        recording.ChannelName,
        recording.SourceId,
        recording.SourceName,
        recording.Title,
        recording.TitleKey,
        recording.Subtitle,
        recording.Description,
        recording.SeasonNumber,
        recording.EpisodeNumber,
        recording.ContentRating,
        recording.ProgramKey,
        ProgramStartsAt = recording.ProgramStartsAt.ToUniversalTime(),
        ProgramEndsAt = recording.ProgramEndsAt.ToUniversalTime(),
        StartsAt = recording.StartsAt.ToUniversalTime(),
        EndsAt = recording.EndsAt.ToUniversalTime(),
        recording.Status,
        recording.StatusNote,
        recording.Attempts,
        recording.FilePath,
        recording.FileBytes,
        StartedAt = recording.StartedAt?.ToUniversalTime(),
        FinishedAt = recording.FinishedAt?.ToUniversalTime(),
        HandedToLibraryAt = recording.HandedToLibraryAt?.ToUniversalTime(),
        CreatedAt = recording.CreatedAt.ToUniversalTime(),
        UpdatedAt = recording.UpdatedAt.ToUniversalTime(),
    };
}
