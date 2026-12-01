using System.Data;
using Dapper;

namespace MediaEngine.Storage.Playback;

/// <summary>The saved playback settings of one profile, as stored.</summary>
public sealed class UserPlaybackSettingsRow
{
    public Guid ProfileId { get; set; }
    public string SettingsJson { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
}

/// <summary>
/// Blueprint for a profile's saved playback settings. The caller owns the connection (and the write transaction), so a merge reads
/// the stored settings and writes the row inside one transaction.
/// </summary>
public static class UserPlaybackSettingsStoreRepository
{
    /// <summary>The stored row of one profile; null when none is saved.</summary>
    public static UserPlaybackSettingsRow? QuerySettings(IDbConnection connection, IDbTransaction? transaction, Guid profileId) =>
        connection.QueryFirstOrDefault<UserPlaybackSettingsRow>("""
            SELECT profile_id AS ProfileId,
                   settings_json AS SettingsJson,
                   updated_at AS UpdatedAt
            FROM user_playback_settings
            WHERE profile_id = @profileId
            LIMIT 1;
            """, new { profileId }, transaction);

    /// <summary>Saves a profile's settings (<paramref name="updatedAt"/> is the written time text).</summary>
    public static void UpsertSettings(IDbConnection connection, IDbTransaction transaction, Guid profileId, string json, string updatedAt) =>
        connection.Execute("""
            INSERT INTO user_playback_settings (profile_id, settings_json, updated_at)
            VALUES (@profileId, @json, @updatedAt)
            ON CONFLICT(profile_id) DO UPDATE SET
                settings_json = excluded.settings_json,
                updated_at = excluded.updated_at;
            """, new
        {
            profileId,
            json,
            updatedAt,
        }, transaction);
}
