using System.Globalization;
using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.Playback;

/// <summary>The fixed words for a version's label in <c>media_versions.label</c> (spec mobile-versions-of-films D14, D15).</summary>
public static class MediaVersionLabels
{
    public const string Mobile = "mobile";
    public const string High = "high";
}

/// <summary>The states a version row moves through in <c>media_versions.state</c>.</summary>
public static class MediaVersionStates
{
    public const string Waiting = "waiting";
    public const string Preparing = "preparing";
    public const string Ready = "ready";
    public const string Failed = "failed";
    public const string Removed = "removed";
}

/// <summary>
/// One smaller copy of a film's file (<c>media_versions</c>): its label ("mobile" or "high"), where it stands, where it lives, how big it is and
/// what it holds. <see cref="MakeNowAt"/> is when a person asked for it now (it then goes to the front of the queue). <see cref="RemovedOnPurpose"/> and <see cref="KeepForGood"/> are the person's own choices (a removed extra is not remade by
/// rules; Keep for good stops clean-up).
/// </summary>
public sealed record MediaVersionRow(
    Guid Id,
    Guid AssetId,
    string Label,
    string State,
    string? Path,
    long SizeBytes,
    int ProgressPct,
    string? PictureSummary,
    string? AudioSummary,
    string? SubtitleSummary,
    string? AudioLanguage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? MakeNowAt,
    bool RemovedOnPurpose,
    bool KeepForGood,
    DateTimeOffset? WarnedAt,
    string? LastError,
    int RetryCount);

/// <summary>
/// Counts for one label: <see cref="Done"/> are ready copies, <see cref="Waiting"/> are waiting or being prepared, <see cref="Failed"/> failed.
/// <see cref="ReadyBytes"/> is the space the ready copies take.
/// </summary>
public sealed record MediaVersionLabelSummary(string Label, int Done, int Waiting, int Failed, long ReadyBytes);

/// <summary>A version with the film it belongs to.</summary>
public sealed record MediaVersionWithWork(MediaVersionRow Version, Guid WorkId);

/// <summary>The file that stands for a film and the path it lives at.</summary>
public sealed record MediaVersionFilmFile(Guid AssetId, string FilePath);

/// <summary>A film that is presented but has no Mobile version row yet: its file, where it lives and when it was first shown (used to queue newest first).</summary>
public sealed record MediaVersionFilmCandidate(Guid AssetId, string FilePath, DateTimeOffset PresentedAt);

/// <summary>
/// A presented film with what the Engine learned about its file (<see cref="HeightPx"/> and <see cref="VideoCodec"/> from the Media Asset's probe data,
/// <see cref="DurationSeconds"/> from the playback inspection) and where its High version stands: <see cref="HighState"/> is null when the film has no High row
/// at all, otherwise that row's state; <see cref="HighRemovedOnPurpose"/> says a person removed it (rules never remake it).
/// </summary>
public sealed record MediaVersionFilmFacts(
    Guid WorkId,
    Guid AssetId,
    string FilePath,
    DateTimeOffset PresentedAt,
    int HeightPx,
    string? VideoCodec,
    double? DurationSeconds,
    string? HighState,
    bool HighRemovedOnPurpose);

/// <summary>The total running time of the films still waiting or being prepared for one label, so a time estimate can be made from a measured speed.</summary>
public sealed record MediaVersionPendingDuration(string Label, int Films, int FilmsWithKnownLength, double TotalSeconds);

/// <summary>
/// The smaller copies Library makes beside films (<c>media_versions</c>). Records intent and state only; the files themselves are made and
/// removed by the conversion work.
/// </summary>
public sealed class MediaVersionRepository(IDatabaseConnection database)
{
    private const string Columns = """
        id AS Id, asset_id AS AssetId, label AS Label, state AS State, path AS Path, size_bytes AS SizeBytes,
        progress_pct AS ProgressPct, picture_summary AS PictureSummary, audio_summary AS AudioSummary,
        subtitle_summary AS SubtitleSummary, audio_language AS AudioLanguage, created_at AS CreatedAt,
        last_used_at AS LastUsedAt, make_now_at AS MakeNowAt, removed_on_purpose AS RemovedOnPurpose, keep_for_good AS KeepForGood,
        warned_at AS WarnedAt, last_error AS LastError, retry_count AS RetryCount
        """;

    /// <summary>
    /// Adds a version, or replaces the one the file already has for this label (a file has at most one copy per label; the existing row
    /// keeps its id and creation time).
    /// </summary>
    public Task UpsertAsync(MediaVersionRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO media_versions(id, asset_id, label, state, path, size_bytes, progress_pct, picture_summary, audio_summary,
                                           subtitle_summary, audio_language, created_at, last_used_at, make_now_at, removed_on_purpose, keep_for_good,
                                           warned_at, last_error, retry_count)
                VALUES (@id, @assetId, @label, @state, @path, @sizeBytes, @progressPct, @pictureSummary, @audioSummary,
                        @subtitleSummary, @audioLanguage, @createdAt, @lastUsedAt, @makeNowAt, @removedOnPurpose, @keepForGood,
                        @warnedAt, @lastError, @retryCount)
                ON CONFLICT(asset_id, label) DO UPDATE SET
                    state = excluded.state,
                    path = excluded.path,
                    size_bytes = excluded.size_bytes,
                    progress_pct = excluded.progress_pct,
                    picture_summary = excluded.picture_summary,
                    audio_summary = excluded.audio_summary,
                    subtitle_summary = excluded.subtitle_summary,
                    audio_language = excluded.audio_language,
                    last_used_at = excluded.last_used_at,
                    make_now_at = excluded.make_now_at,
                    removed_on_purpose = excluded.removed_on_purpose,
                    keep_for_good = excluded.keep_for_good,
                    warned_at = excluded.warned_at,
                    last_error = excluded.last_error,
                    retry_count = excluded.retry_count;
                """,
                new
                {
                    id = row.Id,
                    assetId = row.AssetId,
                    label = row.Label,
                    state = row.State,
                    path = row.Path,
                    sizeBytes = row.SizeBytes,
                    progressPct = row.ProgressPct,
                    pictureSummary = row.PictureSummary,
                    audioSummary = row.AudioSummary,
                    subtitleSummary = row.SubtitleSummary,
                    audioLanguage = row.AudioLanguage,
                    createdAt = ToText(row.CreatedAt),
                    lastUsedAt = ToText(row.LastUsedAt),
                    makeNowAt = ToText(row.MakeNowAt),
                    removedOnPurpose = row.RemovedOnPurpose ? 1 : 0,
                    keepForGood = row.KeepForGood ? 1 : 0,
                    warnedAt = ToText(row.WarnedAt),
                    lastError = row.LastError,
                    retryCount = row.RetryCount,
                }, transaction, cancellationToken: token));
        }, ct);
    }

    /// <summary>Adds a version only when the file has none for this label (a person's own request made in the meantime is never overwritten). True when it was added.</summary>
    public Task<bool> AddIfMissingAsync(MediaVersionRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO media_versions(id, asset_id, label, state, path, size_bytes, progress_pct, picture_summary, audio_summary,
                                           subtitle_summary, audio_language, created_at, last_used_at, make_now_at, removed_on_purpose, keep_for_good,
                                           warned_at, last_error, retry_count)
                VALUES (@id, @assetId, @label, @state, @path, @sizeBytes, @progressPct, @pictureSummary, @audioSummary,
                        @subtitleSummary, @audioLanguage, @createdAt, @lastUsedAt, @makeNowAt, @removedOnPurpose, @keepForGood,
                        @warnedAt, @lastError, @retryCount)
                ON CONFLICT(asset_id, label) DO NOTHING;
                """,
                new
                {
                    id = row.Id,
                    assetId = row.AssetId,
                    label = row.Label,
                    state = row.State,
                    path = row.Path,
                    sizeBytes = row.SizeBytes,
                    progressPct = row.ProgressPct,
                    pictureSummary = row.PictureSummary,
                    audioSummary = row.AudioSummary,
                    subtitleSummary = row.SubtitleSummary,
                    audioLanguage = row.AudioLanguage,
                    createdAt = ToText(row.CreatedAt),
                    lastUsedAt = ToText(row.LastUsedAt),
                    makeNowAt = ToText(row.MakeNowAt),
                    removedOnPurpose = row.RemovedOnPurpose ? 1 : 0,
                    keepForGood = row.KeepForGood ? 1 : 0,
                    warnedAt = ToText(row.WarnedAt),
                    lastError = row.LastError,
                    retryCount = row.RetryCount,
                }, transaction, cancellationToken: token)) > 0, ct);
    }

    public Task<MediaVersionRow?> GetAsync(Guid assetId, string label, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QuerySingleOrDefault<StoredRow>(new CommandDefinition(
            $"SELECT {Columns} FROM media_versions WHERE asset_id = @assetId AND label = @label;",
            new { assetId, label }, cancellationToken: ct));
        return Task.FromResult(row?.ToRow());
    }

    /// <summary>Every version of one file, Mobile first.</summary>
    public Task<IReadOnlyList<MediaVersionRow>> ListByAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StoredRow>(new CommandDefinition(
            $"SELECT {Columns} FROM media_versions WHERE asset_id = @assetId ORDER BY CASE label WHEN 'mobile' THEN 0 ELSE 1 END, created_at;",
            new { assetId }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionRow>>([.. rows.Select(row => row.ToRow())]);
    }

    /// <summary>Every version of every file a Work holds (Mobile first for each file).</summary>
    public Task<IReadOnlyList<MediaVersionRow>> ListByWorkAsync(Guid workId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StoredRow>(new CommandDefinition(
            """
            SELECT v.id AS Id, v.asset_id AS AssetId, v.label AS Label, v.state AS State, v.path AS Path, v.size_bytes AS SizeBytes,
                   v.progress_pct AS ProgressPct, v.picture_summary AS PictureSummary, v.audio_summary AS AudioSummary,
                   v.subtitle_summary AS SubtitleSummary, v.audio_language AS AudioLanguage, v.created_at AS CreatedAt,
                   v.last_used_at AS LastUsedAt, v.make_now_at AS MakeNowAt, v.removed_on_purpose AS RemovedOnPurpose, v.keep_for_good AS KeepForGood,
                   v.warned_at AS WarnedAt, v.last_error AS LastError, v.retry_count AS RetryCount
            FROM media_versions v
            JOIN media_assets ma ON ma.id = v.asset_id
            JOIN editions e ON e.id = ma.edition_id
            WHERE e.work_id = @workId
            ORDER BY v.asset_id, CASE v.label WHEN 'mobile' THEN 0 ELSE 1 END, v.created_at;
            """,
            new { workId }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionRow>>([.. rows.Select(row => row.ToRow())]);
    }

    /// <summary>Versions in one state and/or of one label (either filter may be null), oldest first, at most <paramref name="limit"/>.</summary>
    public Task<IReadOnlyList<MediaVersionRow>> ListAsync(string? state, string? label, int limit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StoredRow>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM media_versions
            WHERE (@state IS NULL OR state = @state) AND (@label IS NULL OR label = @label)
            ORDER BY created_at, id
            LIMIT @limit;
            """,
            new { state, label, limit = Math.Clamp(limit, 1, 100_000) }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionRow>>([.. rows.Select(row => row.ToRow())]);
    }

    /// <summary>
    /// The versions waiting to be made, in the order they should be made: what a person asked for now first (oldest request first), then
    /// Mobile before High, newest first within each.
    /// </summary>
    public Task<IReadOnlyList<MediaVersionRow>> ListQueueAsync(int limit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StoredRow>(new CommandDefinition(
            $"""
            SELECT {Columns} FROM media_versions
            WHERE state = 'waiting'
            ORDER BY CASE WHEN make_now_at IS NULL THEN 1 ELSE 0 END, make_now_at,
                     CASE label WHEN 'mobile' THEN 0 ELSE 1 END, created_at DESC, id
            LIMIT @limit;
            """,
            new { limit = Math.Clamp(limit, 1, 100_000) }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionRow>>([.. rows.Select(row => row.ToRow())]);
    }

    /// <summary>Every ready High version with the film it belongs to, for clean-up planning.</summary>
    public Task<IReadOnlyList<MediaVersionWithWork>> ListReadyExtrasAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<StoredRow>(new CommandDefinition(
            """
            SELECT v.id AS Id, v.asset_id AS AssetId, v.label AS Label, v.state AS State, v.path AS Path, v.size_bytes AS SizeBytes,
                   v.progress_pct AS ProgressPct, v.picture_summary AS PictureSummary, v.audio_summary AS AudioSummary,
                   v.subtitle_summary AS SubtitleSummary, v.audio_language AS AudioLanguage, v.created_at AS CreatedAt,
                   v.last_used_at AS LastUsedAt, v.make_now_at AS MakeNowAt, v.removed_on_purpose AS RemovedOnPurpose, v.keep_for_good AS KeepForGood,
                   v.warned_at AS WarnedAt, v.last_error AS LastError, v.retry_count AS RetryCount, e.work_id AS WorkId
            FROM media_versions v
            JOIN media_assets ma ON ma.id = v.asset_id
            JOIN editions e ON e.id = ma.edition_id
            WHERE v.state = 'ready' AND v.label = 'high'
            ORDER BY v.created_at, v.id;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionWithWork>>([.. rows.Select(row => new MediaVersionWithWork(row.ToRow(), row.WorkId))]);
    }

    /// <summary>
    /// The one file that stands for a film: its first file (the lowest asset id, as the editor chooses it) and where it lives. Null when the Work
    /// is neither a movie nor a TV episode, or holds no file.
    /// </summary>
    public Task<MediaVersionFilmFile?> FindFilmFileAsync(Guid workId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var file = connection.QuerySingleOrDefault<MediaVersionFilmFile>(new CommandDefinition(
            $"""
            SELECT ma.id AS AssetId, ma.file_path_root AS FilePath
            FROM works w
            JOIN media_assets ma ON ma.id = {EditorFirstFileRule.FirstAssetIdOfWork("w.id")}
            WHERE w.id = @workId AND (w.media_type = 'Movies' OR (w.media_type = 'TV' AND w.work_kind = 'child'));
            """,
            new { workId }, cancellationToken: ct));
        return Task.FromResult<MediaVersionFilmFile?>(file);
    }

    /// <summary>
    /// Presented films (Works of media type Movies, their first file) that have no Mobile version row at all, newest first, so a freshly
    /// identified film is found at once and the older library behind it. A film whose copy was removed on purpose keeps its row and is not listed.
    /// </summary>
    public Task<IReadOnlyList<MediaVersionFilmCandidate>> ListFilmsWithoutMobileVersionAsync(int offset, int limit, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<(Guid AssetId, string FilePath, string PresentedAt)>(new CommandDefinition(
            $"""
            SELECT ma.id AS AssetId, ma.file_path_root AS FilePath, ma.presented_at AS PresentedAt
            FROM works w
            JOIN media_assets ma ON ma.id = {EditorFirstFileRule.FirstAssetIdOfWork("w.id")}
            WHERE w.media_type = 'Movies'
              AND ma.status = 'Normal'
              AND ma.is_orphaned = 0
              AND ma.presented_at IS NOT NULL
              AND ma.rendition_purpose = 'Original'
              AND NOT EXISTS (SELECT 1 FROM media_versions v WHERE v.asset_id = ma.id AND v.label = 'mobile')
            ORDER BY ma.presented_at DESC, ma.id DESC
            LIMIT @limit OFFSET @offset;
            """,
            new { offset = Math.Max(0, offset), limit = Math.Clamp(limit, 1, 1000) }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionFilmCandidate>>(
            [.. rows.Select(row => new MediaVersionFilmCandidate(row.AssetId, row.FilePath, ParseOptional(row.PresentedAt) ?? DateTimeOffset.MinValue))]);
    }

    /// <summary>The film whose file lives at this path (compared without regard to letter case), or null when no film file is there.</summary>
    public Task<MediaVersionFilmFile?> FindFilmFileByPathAsync(string filePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var file = connection.QueryFirstOrDefault<MediaVersionFilmFile>(new CommandDefinition(
            $"""
            SELECT ma.id AS AssetId, ma.file_path_root AS FilePath
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            WHERE ma.file_path_root = @filePath COLLATE NOCASE
              AND w.media_type = 'Movies'
              AND ma.id = {EditorFirstFileRule.FirstAssetIdOfWork("w.id")};
            """,
            new { filePath }, cancellationToken: ct));
        return Task.FromResult<MediaVersionFilmFile?>(file);
    }

    /// <summary>Puts every version a stopped Engine left in "preparing" back to "waiting" (its finished pieces stay on disk). Returns how many.</summary>
    public Task<int> PutInterruptedBackAsync(CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET state = 'waiting' WHERE state = 'preparing';",
                transaction: transaction, cancellationToken: token)), ct);

    /// <summary>A version is finished: it is ready at <paramref name="path"/>, with what it holds. Clears any earlier error and the retry count.</summary>
    public Task<bool> MarkReadyAsync(
        Guid assetId, string label, string path, long sizeBytes, string? pictureSummary, string? audioSummary, string? subtitleSummary,
        string? audioLanguage, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                """
                UPDATE media_versions
                SET state = 'ready', path = @path, size_bytes = @sizeBytes, progress_pct = 100, picture_summary = @pictureSummary,
                    audio_summary = @audioSummary, subtitle_summary = @subtitleSummary, audio_language = @audioLanguage,
                    last_error = NULL, retry_count = 0, removed_on_purpose = 0
                WHERE asset_id = @assetId AND label = @label;
                """,
                new { assetId, label, path, sizeBytes, pictureSummary, audioSummary, subtitleSummary, audioLanguage }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>
    /// A try failed. The version goes to <paramref name="state"/> (waiting to try again, or failed), keeps the plain reason and counts one more
    /// try. Returns the new try count, or null when the version does not exist.
    /// </summary>
    public Task<int?> RecordFailureAsync(Guid assetId, string label, string state, string reason, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            var changed = connection.Execute(new CommandDefinition(
                """
                UPDATE media_versions
                SET state = @state, last_error = @reason, retry_count = retry_count + 1, progress_pct = 0
                WHERE asset_id = @assetId AND label = @label;
                """,
                new { assetId, label, state, reason }, transaction, cancellationToken: token));
            return changed == 0
                ? (int?)null
                : connection.ExecuteScalar<int>(new CommandDefinition(
                    "SELECT retry_count FROM media_versions WHERE asset_id = @assetId AND label = @label;",
                    new { assetId, label }, transaction, cancellationToken: token));
        }, ct);

    /// <summary>Notes that a version was streamed or downloaded now. Does nothing for a version that does not exist.</summary>
    public Task MarkUsedAsync(Guid assetId, string label, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET last_used_at = @now WHERE asset_id = @assetId AND label = @label;",
                new { assetId, label, now = ToText(now) }, transaction, cancellationToken: token)), ct);

    /// <summary>Notes that the version whose file lives at <paramref name="path"/> was downloaded now (compared without regard to letter case). Does nothing when no version lives there.</summary>
    public Task MarkUsedByPathAsync(string path, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET last_used_at = @now WHERE path = @path COLLATE NOCASE AND state = 'ready';",
                new { path, now = ToText(now) }, transaction, cancellationToken: token)), ct);

    /// <summary>
    /// A person asked for a version that is still waiting (a phone download of a film): it goes to the front of the queue. Does nothing for a
    /// version that is already being made, finished, failed or removed, or that was already asked for. True when it was moved up.
    /// </summary>
    public Task<bool> SetMakeNowAsync(Guid assetId, string label, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET make_now_at = @now WHERE asset_id = @assetId AND label = @label AND state = 'waiting' AND make_now_at IS NULL;",
                new { assetId, label, now = ToText(now) }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>
    /// The versions a connected device holds right now: a ready version whose file is the one an offline download on a device's list points at.
    /// Clean-up counts such a version as in use (spec D16).
    /// </summary>
    public Task<IReadOnlyList<(Guid AssetId, string Label)>> ListOnConnectedDeviceAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<(Guid AssetId, string Label)>(new CommandDefinition(
            """
            SELECT DISTINCT v.asset_id AS AssetId, v.label AS Label
            FROM media_versions v
            JOIN offline_variants ov ON ov.asset_id = v.asset_id AND ov.output_path = v.path COLLATE NOCASE
            JOIN device_downloads d ON d.variant_id = ov.id
            WHERE v.state = 'ready' AND v.path IS NOT NULL
            ORDER BY v.asset_id, v.label;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<(Guid AssetId, string Label)>>([.. rows]);
    }

    /// <summary>Sets "Keep for good" on a version (clean-up never removes it). Returns false when the version does not exist.</summary>
    public Task<bool> SetKeepForGoodAsync(Guid assetId, string label, bool keep, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET keep_for_good = @keep WHERE asset_id = @assetId AND label = @label;",
                new { assetId, label, keep = keep ? 1 : 0 }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>
    /// Marks a version removed. <paramref name="onPurpose"/> is true when a person asked for it (rules then never remake it); the file's path is
    /// kept so the work that deletes the file can find it (see <see cref="ClearFileAsync"/>). Returns false when the version does not exist.
    /// </summary>
    public Task<bool> SetRemovedAsync(Guid assetId, string label, bool onPurpose, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                """
                UPDATE media_versions
                SET state = 'removed', progress_pct = 0, removed_on_purpose = @onPurpose
                WHERE asset_id = @assetId AND label = @label;
                """,
                new { assetId, label, onPurpose = onPurpose ? 1 : 0 }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>
    /// Forgets the file of a removed version once the file has been deleted: its path and size are cleared, so the version no longer shows a size.
    /// Only a removed version is touched. Returns false when there was no such removed version.
    /// </summary>
    public Task<bool> ClearFileAsync(Guid assetId, string label, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                """
                UPDATE media_versions
                SET path = NULL, size_bytes = 0
                WHERE asset_id = @assetId AND label = @label AND state = 'removed';
                """,
                new { assetId, label }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>Moves a version to a new state with its progress and, for a failure, the plain reason. Returns false when the version does not exist.</summary>
    public Task<bool> SetStateAsync(Guid assetId, string label, string state, int progressPct, string? lastError, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                """
                UPDATE media_versions
                SET state = @state, progress_pct = @progressPct, last_error = @lastError
                WHERE asset_id = @assetId AND label = @label;
                """,
                new { assetId, label, state, progressPct = Math.Clamp(progressPct, 0, 100), lastError }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>Per label: how many copies are done, waiting (or being prepared) and failed, and the space the ready ones take. Removed copies count in none.</summary>
    public Task<IReadOnlyList<MediaVersionLabelSummary>> GetSummaryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<(string Label, long Done, long Waiting, long Failed, long ReadyBytes)>(new CommandDefinition(
            """
            SELECT label AS Label,
                   COALESCE(SUM(CASE WHEN state = 'ready' THEN 1 ELSE 0 END), 0) AS Done,
                   COALESCE(SUM(CASE WHEN state IN ('waiting', 'preparing') THEN 1 ELSE 0 END), 0) AS Waiting,
                   COALESCE(SUM(CASE WHEN state = 'failed' THEN 1 ELSE 0 END), 0) AS Failed,
                   COALESCE(SUM(CASE WHEN state = 'ready' THEN size_bytes ELSE 0 END), 0) AS ReadyBytes
            FROM media_versions
            GROUP BY label
            ORDER BY label;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionLabelSummary>>(
            [.. rows.Select(row => new MediaVersionLabelSummary(row.Label, (int)row.Done, (int)row.Waiting, (int)row.Failed, row.ReadyBytes))]);
    }

    /// <summary>Per label: the running time of the films still waiting or being prepared, from what the Engine already learned about each file.</summary>
    public Task<IReadOnlyList<MediaVersionPendingDuration>> GetPendingDurationsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<(string Label, long Films, long Known, double Seconds)>(new CommandDefinition(
            """
            SELECT v.label AS Label,
                   COUNT(1) AS Films,
                   COALESCE(SUM(CASE WHEN d.seconds IS NOT NULL THEN 1 ELSE 0 END), 0) AS Known,
                   COALESCE(SUM(d.seconds), 0) AS Seconds
            FROM media_versions v
            LEFT JOIN (
                SELECT asset_id, MAX(duration_secs) AS seconds
                FROM playback_inspection_cache
                WHERE duration_secs IS NOT NULL AND duration_secs > 0
                GROUP BY asset_id
            ) d ON d.asset_id = v.asset_id
            WHERE v.state IN ('waiting', 'preparing')
            GROUP BY v.label
            ORDER BY v.label;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionPendingDuration>>(
            [.. rows.Select(row => new MediaVersionPendingDuration(row.Label, (int)row.Films, (int)row.Known, row.Seconds))]);
    }

    private const string FilmFactsSelect = """
        SELECT w.id AS WorkId, ma.id AS AssetId, ma.file_path_root AS FilePath, ma.presented_at AS PresentedAt,
               COALESCE((SELECT CAST(cv.value AS INTEGER) FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'video_height' LIMIT 1), 0) AS HeightPx,
               (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = ma.id AND cv.key = 'video_codec' LIMIT 1) AS VideoCodec,
               (SELECT MAX(pic.duration_secs) FROM playback_inspection_cache pic WHERE pic.asset_id = ma.id AND pic.duration_secs > 0) AS DurationSeconds,
               (SELECT v.state FROM media_versions v WHERE v.asset_id = ma.id AND v.label = 'high') AS HighState,
               COALESCE((SELECT v.removed_on_purpose FROM media_versions v WHERE v.asset_id = ma.id AND v.label = 'high'), 0) AS HighRemovedOnPurpose
        """;

    /// <summary>
    /// Every presented film (Works of media type Movies, their first file) with its picture facts and where its High version stands, newest first.
    /// The rules for High and the estimate before saving read this list.
    /// </summary>
    public Task<IReadOnlyList<MediaVersionFilmFacts>> ListFilmFactsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<FilmFactsRow>(new CommandDefinition(
            $"""
            {FilmFactsSelect}
            FROM works w
            JOIN media_assets ma ON ma.id = {EditorFirstFileRule.FirstAssetIdOfWork("w.id")}
            WHERE w.media_type = 'Movies'
              AND ma.status = 'Normal'
              AND ma.is_orphaned = 0
              AND ma.presented_at IS NOT NULL
              AND ma.rendition_purpose = 'Original'
            ORDER BY ma.presented_at DESC, ma.id DESC;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<MediaVersionFilmFacts>>([.. rows.Select(row => row.ToFacts())]);
    }

    /// <summary>The picture facts and High state of the film whose file this is, or null when it is not a film file.</summary>
    public Task<MediaVersionFilmFacts?> GetFilmFactsAsync(Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QueryFirstOrDefault<FilmFactsRow>(new CommandDefinition(
            $"""
            {FilmFactsSelect}
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            WHERE ma.id = @assetId AND (w.media_type = 'Movies' OR (w.media_type = 'TV' AND w.work_kind = 'child'));
            """,
            new { assetId }, cancellationToken: ct));
        return Task.FromResult(row?.ToFacts());
    }

    /// <summary>The title of each film (its own title, else the one on its file), for the words of planned removals and the activity lines. Films without a title are left out.</summary>
    public Task<IReadOnlyDictionary<Guid, string>> GetFilmTitlesAsync(IReadOnlyCollection<Guid> workIds, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (workIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
        }

        using var connection = database.CreateConnection();
        var rows = connection.Query<(Guid WorkId, string? Title)>(new CommandDefinition(
            """
            SELECT w.id AS WorkId,
                   COALESCE(
                       (SELECT cv.value FROM canonical_values cv WHERE cv.entity_id = w.id AND cv.key = 'title' AND NULLIF(TRIM(cv.value), '') IS NOT NULL LIMIT 1),
                       (SELECT cv.value FROM editions e JOIN media_assets ma ON ma.edition_id = e.id
                          JOIN canonical_values cv ON cv.entity_id = ma.id AND cv.key = 'title'
                         WHERE e.work_id = w.id AND NULLIF(TRIM(cv.value), '') IS NOT NULL LIMIT 1)) AS Title
            FROM works w
            WHERE w.id IN @ids;
            """,
            new { ids = workIds.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
            rows.Where(row => !string.IsNullOrWhiteSpace(row.Title)).ToDictionary(row => row.WorkId, row => row.Title!));
    }

    /// <summary>
    /// Notes the first time each of these versions was listed as a planned removal (the start of its warning period). A version that already has a time keeps it.
    /// </summary>
    public Task SetWarnedAsync(IReadOnlyCollection<Guid> versionIds, DateTimeOffset when, CancellationToken ct = default)
    {
        if (versionIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET warned_at = @when WHERE id IN @ids AND warned_at IS NULL;",
                new { when = ToText(when), ids = versionIds.Select(GuidSql.ToBlob).ToArray() }, transaction, cancellationToken: token)), ct);
    }

    /// <summary>Clears the warning time of these versions (storage went back under the warning level, so a later warning starts its waiting period afresh).</summary>
    public Task ClearWarnedAsync(IReadOnlyCollection<Guid> versionIds, CancellationToken ct = default)
    {
        if (versionIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET warned_at = NULL WHERE id IN @ids AND warned_at IS NOT NULL;",
                new { ids = versionIds.Select(GuidSql.ToBlob).ToArray() }, transaction, cancellationToken: token)), ct);
    }

    /// <summary>
    /// "Keep": the version counts as used now and its warning is cleared, so clean-up leaves it for the whole unused period again. Returns false when the
    /// version does not exist.
    /// </summary>
    public Task<bool> KeepAsync(Guid versionId, DateTimeOffset now, CancellationToken ct = default) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
            connection.Execute(new CommandDefinition(
                "UPDATE media_versions SET last_used_at = @now, warned_at = NULL WHERE id = @versionId;",
                new { versionId, now = ToText(now) }, transaction, cancellationToken: token)) > 0, ct);

    /// <summary>The version with this id and the film it belongs to, or null.</summary>
    public Task<MediaVersionWithWork?> GetWithWorkAsync(Guid versionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QueryFirstOrDefault<StoredRow>(new CommandDefinition(
            """
            SELECT v.id AS Id, v.asset_id AS AssetId, v.label AS Label, v.state AS State, v.path AS Path, v.size_bytes AS SizeBytes,
                   v.progress_pct AS ProgressPct, v.picture_summary AS PictureSummary, v.audio_summary AS AudioSummary,
                   v.subtitle_summary AS SubtitleSummary, v.audio_language AS AudioLanguage, v.created_at AS CreatedAt,
                   v.last_used_at AS LastUsedAt, v.make_now_at AS MakeNowAt, v.removed_on_purpose AS RemovedOnPurpose, v.keep_for_good AS KeepForGood,
                   v.warned_at AS WarnedAt, v.last_error AS LastError, v.retry_count AS RetryCount, e.work_id AS WorkId
            FROM media_versions v
            JOIN media_assets ma ON ma.id = v.asset_id
            JOIN editions e ON e.id = ma.edition_id
            WHERE v.id = @versionId;
            """,
            new { versionId }, cancellationToken: ct));
        return Task.FromResult(row is null ? null : new MediaVersionWithWork(row.ToRow(), row.WorkId));
    }

    private static string? ToText(DateTimeOffset? value) =>
        value?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseOptional(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private sealed class FilmFactsRow
    {
        public Guid WorkId { get; init; }
        public Guid AssetId { get; init; }
        public string FilePath { get; init; } = string.Empty;
        public string? PresentedAt { get; init; }
        public long HeightPx { get; init; }
        public string? VideoCodec { get; init; }
        public double? DurationSeconds { get; init; }
        public string? HighState { get; init; }
        public long HighRemovedOnPurpose { get; init; }

        public MediaVersionFilmFacts ToFacts() => new(
            WorkId, AssetId, FilePath, ParseOptional(PresentedAt) ?? DateTimeOffset.MinValue, (int)Math.Clamp(HeightPx, 0, int.MaxValue), VideoCodec,
            DurationSeconds, HighState, HighRemovedOnPurpose == 1);
    }

    private sealed class StoredRow
    {
        public Guid Id { get; init; }
        public Guid AssetId { get; init; }
        public Guid WorkId { get; init; }
        public string Label { get; init; } = string.Empty;
        public string State { get; init; } = string.Empty;
        public string? Path { get; init; }
        public long SizeBytes { get; init; }
        public int ProgressPct { get; init; }
        public string? PictureSummary { get; init; }
        public string? AudioSummary { get; init; }
        public string? SubtitleSummary { get; init; }
        public string? AudioLanguage { get; init; }
        public string CreatedAt { get; init; } = string.Empty;
        public string? LastUsedAt { get; init; }
        public string? MakeNowAt { get; init; }
        public int RemovedOnPurpose { get; init; }
        public int KeepForGood { get; init; }
        public string? WarnedAt { get; init; }
        public string? LastError { get; init; }
        public int RetryCount { get; init; }

        public MediaVersionRow ToRow() => new(
            Id, AssetId, Label, State, Path, SizeBytes, ProgressPct, PictureSummary, AudioSummary, SubtitleSummary, AudioLanguage,
            ParseOptional(CreatedAt) ?? DateTimeOffset.MinValue, ParseOptional(LastUsedAt), ParseOptional(MakeNowAt), RemovedOnPurpose == 1, KeepForGood == 1,
            ParseOptional(WarnedAt), LastError, RetryCount);
    }
}

/// <summary>One stored conversion speed: how many times faster than a film's running time one conversion ran on this computer, encoder and quality.</summary>
public sealed record ConversionSpeedMeasurementRow(
    string HardwareFingerprint,
    string Encoder,
    string Quality,
    double TimesRealTime,
    DateTimeOffset MeasuredAt);

/// <summary>The stored conversion speed measurements (<c>conversion_speed_measurements</c>); the newest per computer, encoder and quality.</summary>
public sealed class ConversionSpeedMeasurementRepository(IDatabaseConnection database)
{
    public Task SaveAsync(ConversionSpeedMeasurementRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO conversion_speed_measurements(hardware_fingerprint, encoder, quality, times_real_time, measured_at)
                VALUES (@hardwareFingerprint, @encoder, @quality, @timesRealTime, @measuredAt)
                ON CONFLICT(hardware_fingerprint, encoder, quality) DO UPDATE SET
                    times_real_time = excluded.times_real_time,
                    measured_at = excluded.measured_at;
                """,
                new
                {
                    hardwareFingerprint = row.HardwareFingerprint,
                    encoder = row.Encoder,
                    quality = row.Quality,
                    timesRealTime = row.TimesRealTime,
                    measuredAt = row.MeasuredAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                }, transaction, cancellationToken: token));
        }, ct);
    }

    /// <summary>Every stored measurement, newest first.</summary>
    public Task<IReadOnlyList<ConversionSpeedMeasurementRow>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var rows = connection.Query<(string Fingerprint, string Encoder, string Quality, double Speed, string MeasuredAt)>(new CommandDefinition(
            """
            SELECT hardware_fingerprint AS Fingerprint, encoder AS Encoder, quality AS Quality, times_real_time AS Speed, measured_at AS MeasuredAt
            FROM conversion_speed_measurements
            ORDER BY measured_at DESC, hardware_fingerprint, encoder, quality;
            """, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<ConversionSpeedMeasurementRow>>([.. rows.Select(row => new ConversionSpeedMeasurementRow(
            row.Fingerprint, row.Encoder, row.Quality, row.Speed,
            DateTimeOffset.Parse(row.MeasuredAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)))]);
    }
}
