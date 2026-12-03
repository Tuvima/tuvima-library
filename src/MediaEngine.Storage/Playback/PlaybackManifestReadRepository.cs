using System.Data;
using Dapper;

namespace MediaEngine.Storage.Playback;

/// <summary>The profile's saved place in one file.</summary>
public sealed record PlaybackResumeRow(double ProgressPct, string? LastAccessed, string? ExtendedProperties);

/// <summary>Read blueprint for the facts a playback manifest is built from.</summary>
public static class PlaybackManifestReadRepository
{
    /// <summary>True when the file sits in a Vault library.</summary>
    public static bool IsVaultAsset(IDbConnection connection, Guid assetId) =>
        connection.ExecuteScalar<long>(
            $"SELECT CASE WHEN {VaultSql.NotVaultAsset("@assetId")} THEN 0 ELSE 1 END;",
            new { assetId }) == 1;

    /// <summary>The media type of the Work a file belongs to; null when the file has none.</summary>
    public static string? QueryMediaType(IDbConnection connection, Guid assetId) =>
        connection.QueryFirstOrDefault<string>("""
            SELECT w.media_type
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            WHERE ma.id = @assetId
            LIMIT 1;
            """,
            new { assetId });

    /// <summary>One profile's saved place in one file; null when it has none. Resume is per profile, so a shared file never resumes from another profile's position.</summary>
    public static PlaybackResumeRow? QueryResume(IDbConnection connection, Guid profileId, Guid assetId) =>
        connection.QueryFirstOrDefault<PlaybackResumeRow>("""
            SELECT progress_pct AS ProgressPct,
                   last_accessed AS LastAccessed,
                   extended_properties AS ExtendedProperties
            FROM user_states
            WHERE user_id = @profileId
              AND asset_id = @assetId
            ORDER BY last_accessed DESC
            LIMIT 1;
            """,
            new { profileId, assetId });
}
