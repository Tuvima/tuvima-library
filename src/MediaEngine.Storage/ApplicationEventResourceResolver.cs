using Dapper;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Events;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class ApplicationEventResourceResolver(IDatabaseConnection database) : IApplicationEventResourceResolver
{
    /// <summary>
    /// Which library and area an item sits in. Senders pass whichever id they hold: a file's id (a new file) or the title's Work id
    /// (a manual save, a retail match, a reclassification). A Work answers with the first of its files that has a library; a title kept in
    /// two libraries is judged by that one, as the audience check and the event's own library field both take a single answer. A Vault
    /// library always wins that choice, so a title with a copy in the Vault (a Move to Vault in progress) is treated as Vault and never reported (Videos spec D17).
    /// </summary>
    public Task<ApplicationEventResourceProvenance?> ResolveAsync(Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var row = connection.QuerySingleOrDefault<Row>("""
            SELECT a.library_id AS LibraryId, w.media_type AS MediaType
            FROM media_assets a
            JOIN editions e ON e.id=a.edition_id
            JOIN works w ON w.id=e.work_id
            WHERE a.id=@assetId;
            """, new { assetId })
            ?? connection.QueryFirstOrDefault<Row>("""
            SELECT a.library_id AS LibraryId, w.media_type AS MediaType
            FROM works w
            JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id
            WHERE w.id=@assetId AND a.library_id IS NOT NULL
            ORDER BY (a.library_id IN (SELECT library_id FROM vault_libraries)) DESC, a.library_id, a.id
            LIMIT 1;
            """, new { assetId });
        if (row is null || !Guid.TryParse(row.LibraryId, out var libraryId) || libraryId == Guid.Empty)
        {
            return Task.FromResult<ApplicationEventResourceProvenance?>(null);
        }

        var feature = row.MediaType switch
        {
            "Books" or "Comics" => AccountFeatureId.Read,
            "Movies" or "TV" => AccountFeatureId.Watch,
            "Audiobooks" or "Music" => AccountFeatureId.Listen,
            _ => (AccountFeatureId?)null,
        };
        return Task.FromResult(feature is null ? null : new ApplicationEventResourceProvenance(libraryId, feature.Value));
    }

    public Task<bool> HoldsFilesAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var found = connection.ExecuteScalar<long>("""
            SELECT EXISTS(SELECT 1 FROM media_assets WHERE id=@id)
                OR EXISTS(SELECT 1 FROM editions e JOIN media_assets a ON a.edition_id=e.id WHERE e.work_id=@id);
            """, new { id });
        return Task.FromResult(found != 0);
    }

    private sealed record Row(string? LibraryId, string? MediaType);
}
