using System.Data;
using Dapper;

namespace MediaEngine.Storage.Artwork;

/// <summary>The media file an artwork write-back is about.</summary>
public sealed class ArtworkWritebackAsset
{
    public Guid AssetId { get; set; }
    public Guid WorkId { get; set; }
    public string MediaType { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
}

/// <summary>The stored write-back state of one media file.</summary>
public sealed class ArtworkWritebackState
{
    public Guid DesiredArtworkAssetId { get; set; }
    public string? DesiredVersion { get; set; }
    public Guid? EmbeddedArtworkAssetId { get; set; }
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public string? FileModifiedUtc { get; set; }
    public long? FileSizeBytes { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
}

/// <summary>The stored files of one artwork image.</summary>
public sealed class ArtworkWritebackPaths
{
    public string? MediumPath { get; set; }
    public string? OriginalPath { get; set; }
}

/// <summary>
/// Blueprint for the artwork file write-back: the media files the sweep walks, the state it keeps for each, and the paths of the
/// picture to embed. Every method takes the caller's connection, opens none and begins no transaction; the one write takes the
/// transaction <c>ArtworkWritebackService</c> opens through the write queue. What the state means is decided by the service, never here.
/// </summary>
public static class ArtworkWritebackRepository
{
    /// <summary>The next music and audiobook files after the cursor, in id order, up to <paramref name="limit"/>.</summary>
    public static List<Guid> QueryMusicAssetIdsAfter(IDbConnection connection, Guid? cursor, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition("""
            SELECT ma.id FROM media_assets ma
            INNER JOIN editions e ON e.id = ma.edition_id
            INNER JOIN works w ON w.id = e.work_id
            WHERE w.media_type IN ('Music','Audiobooks')
              AND (@cursor IS NULL OR ma.id > @cursor)
            ORDER BY ma.id LIMIT @limit;
            """, new { cursor, limit }, cancellationToken: ct)).ToList();
    }

    /// <summary>Stores the write-back state of a file: inserts it, or updates the one already there (counting the attempt when asked).</summary>
    public static void UpsertState(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid mediaAssetId,
        Guid? desiredArtworkAssetId,
        string? desiredVersion,
        Guid? embeddedArtworkAssetId,
        string state,
        int attempts,
        int incrementAttempt,
        string? error,
        string? fileModifiedUtc,
        long? fileSizeBytes,
        string updatedAt)
    {
        connection.Execute("""
            INSERT INTO media_artwork_writeback (
                media_asset_id, desired_artwork_asset_id, desired_version, embedded_artwork_asset_id,
                status, attempts, last_error, file_modified_utc, file_size_bytes, updated_at)
            VALUES (@mediaAssetId, @desiredArtworkAssetId, @desiredVersion, @embeddedArtworkAssetId,
                @state, @attempts, @error, @fileModifiedUtc, @fileSizeBytes, @updatedAt)
            ON CONFLICT(media_asset_id) DO UPDATE SET
                desired_artwork_asset_id = excluded.desired_artwork_asset_id,
                desired_version = excluded.desired_version,
                embedded_artwork_asset_id = excluded.embedded_artwork_asset_id,
                status = excluded.status,
                attempts = media_artwork_writeback.attempts + @incrementAttempt,
                last_error = excluded.last_error,
                file_modified_utc = excluded.file_modified_utc,
                file_size_bytes = excluded.file_size_bytes,
                updated_at = excluded.updated_at;
            """, new
        {
            mediaAssetId,
            desiredArtworkAssetId,
            desiredVersion,
            embeddedArtworkAssetId,
            state,
            attempts,
            incrementAttempt,
            error,
            fileModifiedUtc,
            fileSizeBytes,
            updatedAt,
        }, transaction);
    }

    /// <summary>The media file with this id and the media type of its work, or null.</summary>
    public static ArtworkWritebackAsset? QueryAsset(IDbConnection connection, Guid id)
    {
        return connection.QueryFirstOrDefault<ArtworkWritebackAsset>("""
            SELECT ma.id AS AssetId, ma.file_path_root AS FilePath,
                   e.work_id AS WorkId, w.media_type AS MediaType
            FROM media_assets ma
            INNER JOIN editions e ON e.id = ma.edition_id
            INNER JOIN works w ON w.id = e.work_id
            WHERE ma.id = @id LIMIT 1;
            """, new { id });
    }

    /// <summary>The stored write-back state of the file, or null.</summary>
    public static ArtworkWritebackState? QueryState(IDbConnection connection, Guid id)
    {
        return connection.QueryFirstOrDefault<ArtworkWritebackState>("""
            SELECT desired_artwork_asset_id AS DesiredArtworkAssetId,
                   desired_version AS DesiredVersion,
                   embedded_artwork_asset_id AS EmbeddedArtworkAssetId,
                   status AS Status, attempts AS Attempts, last_error AS LastError,
                   file_modified_utc AS FileModifiedUtc, file_size_bytes AS FileSizeBytes,
                   updated_at AS UpdatedAt
            FROM media_artwork_writeback WHERE media_asset_id = @id LIMIT 1;
            """, new { id });
    }

    /// <summary>The medium and original files of the artwork image, or null when it is not stored.</summary>
    public static ArtworkWritebackPaths? QueryArtworkPaths(IDbConnection connection, Guid id)
    {
        return connection.QueryFirstOrDefault<ArtworkWritebackPaths>("""
            SELECT medium_path AS MediumPath, original_path AS OriginalPath
            FROM artwork_assets WHERE id = @id LIMIT 1;
            """, new { id });
    }
}
