using System.Data;
using Dapper;

namespace MediaEngine.Storage.View;

/// <summary>The owner, library and hidden flag of one View item.</summary>
public sealed class ViewItemOwnerRow
{
    public Guid Id { get; init; }
    public Guid? OwnerProfileId { get; init; }
    public Guid LibraryId { get; init; }
    public bool Hidden { get; init; }
}

/// <summary>The file a person may open for one View item, with where it was indexed.</summary>
public sealed class ViewAuthorizedContentRow
{
    public Guid ItemId { get; init; }
    public Guid FileId { get; init; }
    public Guid LibraryId { get; init; }
    public Guid? OwnerProfileId { get; init; }
    public Guid? SourceId { get; init; }
    public Guid? DeviceId { get; init; }
    public string FilePath { get; init; } = "";
    public string MimeType { get; init; } = "";
    public long ByteSize { get; init; }
    public string ContentHash { get; init; } = "";
    public string Role { get; init; } = "";
    public string? DerivativeKind { get; init; }
}

/// <summary>Read blueprint for the View scope and resource stores (who owns an item, which file serves it).</summary>
public static class ViewPersistenceReadRepository
{
    /// <summary>How many households exist (none until the first account is created).</summary>
    public static int CountHouseholds(IDbConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM households;", cancellationToken: ct));
    }

    /// <summary>True when the item belongs to a household's Shared library: moved or contributed in, or read from one of its folders.</summary>
    public static bool IsSharedLibraryAsset(IDbConnection connection, Guid itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<int>(new CommandDefinition(
            """
            SELECT COUNT(*) FROM local_items li
             WHERE li.id = @itemId AND li.scope_kind = 'shared'
               AND EXISTS (SELECT 1 FROM view_shared_library vsl WHERE vsl.library_id = li.library_id);
            """,
            new { itemId }, cancellationToken: ct)) > 0;
    }

    /// <summary>The owner, library and hidden flag of each listed item that exists.</summary>
    public static List<ViewItemOwnerRow> QueryItemOwners(IDbConnection connection, IReadOnlyList<Guid> itemIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = itemIds.Select(GuidSql.ToBlob).ToArray();
        return connection.Query<ViewItemOwnerRow>(new CommandDefinition(
            """
            SELECT id AS Id, owner_profile_id AS OwnerProfileId, library_id AS LibraryId, hidden AS Hidden
              FROM local_items WHERE id IN @ids;
            """, new { ids }, cancellationToken: ct)).ToList();
    }

    /// <summary>Which of the listed items belong to a household's Shared library.</summary>
    public static IEnumerable<Guid> QuerySharedLibraryItems(IDbConnection connection, IReadOnlyList<Guid> itemIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = itemIds.Select(GuidSql.ToBlob).ToArray();
        return connection.Query<Guid>(new CommandDefinition(
            """
            SELECT li.id FROM local_items li
             WHERE li.id IN @ids AND li.scope_kind = 'shared'
               AND EXISTS (SELECT 1 FROM view_shared_library vsl WHERE vsl.library_id = li.library_id);
            """,
            new { ids }, cancellationToken: ct));
    }

    /// <summary>Which of the listed items have a readable file of the given role, by the same source rules as <see cref="QueryAuthorizedContent"/>.</summary>
    public static IEnumerable<Guid> QueryItemsWithContent(
        IDbConnection connection, IReadOnlyList<Guid> itemIds, string role, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<Guid>(new CommandDefinition("""
            SELECT DISTINCT li.id
              FROM local_items li
              JOIN local_item_files lif ON lif.item_id=li.id AND lif.role=@role
              JOIN local_files lf ON lf.id=lif.file_id
              JOIN local_file_sources lfs ON lfs.file_id=lf.id AND lfs.library_id=li.library_id
              JOIN view_sources vs ON vs.id=lfs.source_id AND vs.library_id=li.library_id
             WHERE li.id IN @ids
               AND ((li.scope_kind='shared' AND vs.scope_kind='shared' AND vs.personal_space_id IS NULL)
                 OR (li.scope_kind='personal' AND vs.scope_kind='personal'
                     AND vs.personal_space_id=li.personal_space_id));
            """, new { role, ids = itemIds.Select(GuidSql.ToBlob).ToArray() }, cancellationToken: ct));
    }

    /// <summary>The newest indexed file of the given role for one item of one library; null when there is none.</summary>
    public static ViewAuthorizedContentRow? QueryAuthorizedContent(
        IDbConnection connection, Guid itemId, string role, Guid libraryId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<ViewAuthorizedContentRow>(new CommandDefinition("""
            SELECT li.id AS ItemId, lf.id AS FileId, li.library_id AS LibraryId,
                   li.owner_profile_id AS OwnerProfileId, lfs.source_id AS SourceId,
                   lfs.device_id AS DeviceId, lfs.file_path AS FilePath,
                   lf.mime_type AS MimeType, lf.byte_size AS ByteSize,
                   lf.content_hash AS ContentHash, lif.role AS Role,
                   lif.derivative_kind AS DerivativeKind
              FROM local_items li
              JOIN local_item_files lif ON lif.item_id=li.id AND lif.role=@role
              JOIN local_files lf ON lf.id=lif.file_id
              JOIN local_file_sources lfs ON lfs.file_id=lf.id AND lfs.library_id=li.library_id
              JOIN view_sources vs ON vs.id=lfs.source_id AND vs.library_id=li.library_id
             WHERE li.id=@itemId AND li.library_id=@libraryId
               AND ((li.scope_kind='shared' AND vs.scope_kind='shared' AND vs.personal_space_id IS NULL)
                 OR (li.scope_kind='personal' AND vs.scope_kind='personal'
                     AND vs.personal_space_id=li.personal_space_id))
             ORDER BY lfs.indexed_at DESC, lfs.id LIMIT 1;
            """, new { itemId, role, libraryId }, cancellationToken: ct));
    }
}
