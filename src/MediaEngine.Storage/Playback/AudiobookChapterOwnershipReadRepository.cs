using System.Data;
using Dapper;

namespace MediaEngine.Storage.Playback;

/// <summary>Read blueprint for whether a file belongs to an audiobook.</summary>
public static class AudiobookChapterOwnershipReadRepository
{
    /// <summary>True when the file is one of the audiobook's own files.</summary>
    public static Task<bool> OwnsAudiobookAssetAsync(IDbConnection connection, Guid workId, Guid assetId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(connection.ExecuteScalar<bool>(new CommandDefinition(
            """
            SELECT EXISTS (
                SELECT 1
                FROM works w
                INNER JOIN editions e ON e.work_id = w.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                WHERE w.id = @workId
                  AND ma.id = @assetId
                  AND LOWER(w.media_type) IN ('audiobook', 'audiobooks', 'audio')
            );
            """,
            new { workId, assetId },
            cancellationToken: ct)));
    }
}
