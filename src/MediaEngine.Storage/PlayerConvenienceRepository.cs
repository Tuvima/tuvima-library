using System.Globalization;
using Dapper;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

/// <summary>SQLite implementation of <see cref="IPlayerConvenienceRepository"/>, backed by <c>profile_show_playback_choices</c>, <c>profile_subtitle_offsets</c> and <c>profile_track_names</c>.</summary>
public sealed class PlayerConvenienceRepository(IDatabaseConnection db) : IPlayerConvenienceRepository
{
    public Task<ShowPlaybackChoice?> GetShowChoiceAsync(Guid profileId, Guid showId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var row = connection.QuerySingleOrDefault<ChoiceRow>(new CommandDefinition(
            """
            SELECT audio_language AS AudioLanguage, subtitle_language AS SubtitleLanguage, style_json AS StyleJson
              FROM profile_show_playback_choices WHERE profile_id = @profileId AND show_id = @showId;
            """,
            new { profileId, showId }, cancellationToken: ct));
        return Task.FromResult(row is null ? null : new ShowPlaybackChoice(showId, row.AudioLanguage, row.SubtitleLanguage, row.StyleJson));
    }

    public Task SaveShowChoiceAsync(Guid profileId, ShowPlaybackChoice choice, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_show_playback_choices (profile_id, show_id, audio_language, subtitle_language, style_json, updated_at)
                VALUES (@profileId, @showId, @audio, @subtitle, @style, @updatedAt)
                ON CONFLICT(profile_id, show_id) DO UPDATE SET
                    audio_language = excluded.audio_language,
                    subtitle_language = excluded.subtitle_language,
                    style_json = excluded.style_json,
                    updated_at = excluded.updated_at;
                """,
                new { profileId, showId = choice.ShowId, audio = choice.AudioLanguage, subtitle = choice.SubtitleLanguage, style = choice.StyleJson, updatedAt = Iso(now) },
                transaction, cancellationToken: token));
        }, ct);

    public Task<bool> ClearShowChoiceAsync(Guid profileId, Guid showId, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            return connection.Execute(new CommandDefinition(
                "DELETE FROM profile_show_playback_choices WHERE profile_id = @profileId AND show_id = @showId;",
                new { profileId, showId }, transaction, cancellationToken: token)) > 0;
        }, ct);

    public Task<int> GetSubtitleOffsetMillisecondsAsync(Guid profileId, Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        return Task.FromResult(connection.ExecuteScalar<int?>(new CommandDefinition(
            "SELECT offset_ms FROM profile_subtitle_offsets WHERE profile_id = @profileId AND asset_id = @assetId;",
            new { profileId, assetId }, cancellationToken: ct)) ?? 0);
    }

    public Task SaveSubtitleOffsetMillisecondsAsync(Guid profileId, Guid assetId, int milliseconds, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (milliseconds == 0)
            {
                connection.Execute(new CommandDefinition(
                    "DELETE FROM profile_subtitle_offsets WHERE profile_id = @profileId AND asset_id = @assetId;",
                    new { profileId, assetId }, transaction, cancellationToken: token));
                return;
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_subtitle_offsets (profile_id, asset_id, offset_ms, updated_at)
                VALUES (@profileId, @assetId, @milliseconds, @updatedAt)
                ON CONFLICT(profile_id, asset_id) DO UPDATE SET offset_ms = excluded.offset_ms, updated_at = excluded.updated_at;
                """,
                new { profileId, assetId, milliseconds, updatedAt = Iso(now) }, transaction, cancellationToken: token));
        }, ct);

    public Task<IReadOnlyList<TrackNameOverride>> ListTrackNamesAsync(Guid profileId, Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = db.CreateConnection();
        var rows = connection.Query<NameRow>(new CommandDefinition(
            """
            SELECT track_kind AS Kind, track_key AS Key, name AS Name
              FROM profile_track_names WHERE profile_id = @profileId AND asset_id = @assetId
             ORDER BY track_kind, track_key;
            """,
            new { profileId, assetId }, cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<TrackNameOverride>>(rows.Select(row => new TrackNameOverride(row.Kind, row.Key, row.Name)).ToList());
    }

    public Task SaveTrackNameAsync(Guid profileId, Guid assetId, TrackNameOverride name, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(name.Name))
            {
                connection.Execute(new CommandDefinition(
                    "DELETE FROM profile_track_names WHERE profile_id = @profileId AND asset_id = @assetId AND track_kind = @kind AND track_key = @key;",
                    new { profileId, assetId, kind = name.Kind, key = name.Key }, transaction, cancellationToken: token));
                return;
            }

            connection.Execute(new CommandDefinition(
                """
                INSERT INTO profile_track_names (profile_id, asset_id, track_kind, track_key, name, updated_at)
                VALUES (@profileId, @assetId, @kind, @key, @name, @updatedAt)
                ON CONFLICT(profile_id, asset_id, track_kind, track_key) DO UPDATE SET name = excluded.name, updated_at = excluded.updated_at;
                """,
                new { profileId, assetId, kind = name.Kind, key = name.Key, name = name.Name.Trim(), updatedAt = Iso(now) }, transaction, cancellationToken: token));
        }, ct);

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    private sealed class ChoiceRow
    {
        public string? AudioLanguage { get; set; }
        public string? SubtitleLanguage { get; set; }
        public string? StyleJson { get; set; }
    }

    private sealed class NameRow
    {
        public string Kind { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
    }
}
