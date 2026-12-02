using System.Data;
using Dapper;

namespace MediaEngine.Storage.Upkeep;

/// <summary>A cached image row the maintenance run may purge.</summary>
public sealed class ImageCacheRow
{
    public string ContentHash { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public int IsUserOverride { get; set; }
    public string DownloadedAt { get; set; } = string.Empty;
}

/// <summary>
/// Blueprint for the storage maintenance run: what it counts and what it purges. Every method takes the caller's connection, opens none
/// and begins no transaction; the run holds the write lock around them and decides, from the counts, whether to apply (a dry run only
/// counts). Which cached files may be deleted from disk is decided by <c>StorageMaintenanceService</c>, never here.
/// </summary>
public static class StorageMaintenanceRepository
{
    /// <summary>The number of provider responses that have expired.</summary>
    public static int CountExpiredProviderResponses(IDbConnection conn, string now) =>
        conn.ExecuteScalar<int>("SELECT COUNT(*) FROM provider_response_cache WHERE expires_at <= @now;", new { now });

    /// <summary>Deletes the provider responses that have expired.</summary>
    public static void DeleteExpiredProviderResponses(IDbConnection conn, string now) =>
        conn.Execute("DELETE FROM provider_response_cache WHERE expires_at <= @now;", new { now });

    /// <summary>The number of search results older than the cutoff.</summary>
    public static int CountStaleSearchResults(IDbConnection conn, string cutoff) =>
        conn.ExecuteScalar<int>("SELECT COUNT(*) FROM search_results_cache WHERE searched_at < @cutoff;", new { cutoff });

    /// <summary>Deletes the search results older than the cutoff.</summary>
    public static void DeleteStaleSearchResults(IDbConnection conn, string cutoff) =>
        conn.Execute("DELETE FROM search_results_cache WHERE searched_at < @cutoff;", new { cutoff });

    /// <summary>The cached images downloaded before the cutoff that the user did not choose.</summary>
    public static List<ImageCacheRow> QueryExpiredImageCacheRows(IDbConnection conn, string cutoff)
    {
        return conn.Query<ImageCacheRow>("""
            SELECT content_hash AS ContentHash,
                   file_path AS FilePath,
                   COALESCE(is_user_override, 0) AS IsUserOverride,
                   downloaded_at AS DownloadedAt
            FROM image_cache
            WHERE COALESCE(is_user_override, 0) = 0
              AND downloaded_at < @cutoff;
            """, new { cutoff }).AsList();
    }

    /// <summary>Every image path any entity asset still refers to.</summary>
    public static List<string> QueryReferencedImagePaths(IDbConnection conn)
    {
        string[] candidates =
        [
            "local_image_path",
            "local_image_path_t",
            "local_image_path_s",
            "local_image_path_m",
            "local_image_path_l",
        ];

        var selects = candidates
            .Select(column => $"SELECT {column} FROM entity_assets WHERE {column} IS NOT NULL AND TRIM({column}) <> ''")
            .ToList();

        return conn.Query<string>(string.Join(" UNION ALL ", selects)).AsList();
    }

    /// <summary>Deletes one cached image row.</summary>
    public static void DeleteImageCacheRow(IDbConnection conn, string contentHash) =>
        conn.Execute(
            "DELETE FROM image_cache WHERE content_hash = @contentHash;",
            new { contentHash });

    /// <summary>
    /// The number of exact duplicate claims left by repeated observations, up to <paramref name="limit"/>. Only copies from an older
    /// observation, or superseded copies, count: every claim of the newest observation stays.
    /// </summary>
    public static int CountDuplicateClaims(IDbConnection conn, int limit) =>
        conn.ExecuteScalar<int>(DuplicateClaims + "SELECT COUNT(*) FROM duplicate_claims;", new { limit });

    /// <summary>Deletes those duplicate claims, up to <paramref name="limit"/>.</summary>
    public static void DeleteDuplicateClaims(IDbConnection conn, int limit) =>
        conn.Execute(
            DuplicateClaims + "DELETE FROM metadata_claims WHERE rowid IN (SELECT rowid FROM duplicate_claims);",
            new { limit });

    /// <summary>The number of cached UI settings scopes.</summary>
    public static int CountUiSettingsCacheRows(IDbConnection conn) =>
        conn.ExecuteScalar<int>("SELECT COUNT(*) FROM ui_settings_cache;");

    private const string DuplicateClaims = """
            WITH duplicate_claims AS (
                SELECT rowid
                FROM (
                    SELECT rowid,
                           claimed_at,
                           is_current,
                           MAX(claimed_at) OVER (
                               PARTITION BY entity_id, provider_id, claim_key, claim_value, confidence
                           ) AS newest_claimed_at,
                           ROW_NUMBER() OVER (
                               PARTITION BY entity_id, provider_id, claim_key, claim_value, confidence
                               ORDER BY claimed_at DESC, rowid DESC
                           ) AS duplicate_rank
                    FROM metadata_claims
                    WHERE COALESCE(is_user_locked, 0) = 0
                )
                WHERE duplicate_rank > 1
                  AND (claimed_at < newest_claimed_at OR COALESCE(is_current, 1) = 0)
                LIMIT @limit
            )
            """;
}
