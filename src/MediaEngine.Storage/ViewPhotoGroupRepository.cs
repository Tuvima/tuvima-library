using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed class ViewPhotoGroupRepository(IDatabaseConnection database) : IViewPhotoGroupRepository
{
    // Same eligibility for the scoped report, SQL cover fallback, and the transactional membership check.
    internal const string Eligible = """
        li.scope_kind = 'personal' AND li.media_kind = 'image'
        AND (li.content_kind IS NULL OR li.content_kind = 'photos')
        AND li.hidden = 0 AND li.trashed_at IS NULL AND li.archived_at IS NULL AND li.missing_since IS NULL
        AND NOT EXISTS (SELECT 1 FROM vault_image_items vx WHERE vx.item_id = li.id)
        AND EXISTS (
            SELECT 1 FROM local_item_files files
            JOIN local_file_sources sources ON sources.file_id = files.file_id AND sources.library_id = li.library_id
            LEFT JOIN view_sources vs ON vs.id = sources.source_id
            LEFT JOIN view_source_policies policy ON policy.source_id = vs.id
            WHERE files.item_id = li.id AND COALESCE(policy.include_in_timeline, vs.source_type = 'browser_upload') = 1)
        """;

    private const string Scoped = "li.owner_profile_id = @owner AND li.library_id = @library AND " + Eligible;

    public IReadOnlyList<PhotoGroupMember> Read(Guid owner, Guid library, bool duplicates, Guid? stack, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        // Compare identical originals throughout the space plus a bounded sample of recent photos for visual matches.
        var pick = duplicates
            ? $"""
              AND li.photo_stack_id IS NULL
              AND (li.id IN (
                  SELECT li.id FROM local_items li WHERE {Scoped}
                   AND li.photo_stack_id IS NULL ORDER BY COALESCE(li.captured_at, li.created_at) DESC, li.id LIMIT 128)
                   OR EXISTS (SELECT 1 FROM local_item_files other JOIN local_items copy ON copy.id = other.item_id
                         WHERE other.file_id = f.id AND other.role = 'primary' AND other.item_id <> li.id
                         AND copy.library_id = @library AND copy.owner_profile_id = @owner))
              """
            : "AND li.photo_stack_id IS NOT NULL AND (@stack IS NULL OR li.photo_stack_id = @stack)";
        return connection.Query<PhotoGroupMember>(new CommandDefinition($"""
            SELECT li.id AS Id, li.library_id AS LibraryId, li.primary_file_name AS FileName,
                   f.byte_size AS ByteSize, f.id AS FileId, li.photo_stack_id AS StackId, li.photo_keep_with AS KeepWith
            FROM local_items li
            JOIN local_item_files files ON files.item_id = li.id AND files.role = 'primary'
            JOIN local_files f ON f.id = files.file_id
            WHERE {Scoped}
            {pick}
            ORDER BY li.photo_stack_id, li.photo_stack_order, COALESCE(li.captured_at, li.created_at) DESC, li.id
            """, new { owner, library, stack }, cancellationToken: ct)).AsList();
    }

    public Task<bool> ChangeAsync(Guid owner, Guid library, string action, Guid[] ids, Guid? stack, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, transaction, token) =>
        {
            token.ThrowIfCancellationRequested();
            var blobs = ids.Select(GuidSql.ToBlob).ToArray();
            var members = connection.Query<Guid>(new CommandDefinition($"""
                SELECT li.id FROM local_items li WHERE {Scoped}
                AND ((@stack IS NULL AND li.id IN @ids AND li.photo_stack_id IS NULL)
                      OR (@stack IS NOT NULL AND li.photo_stack_id = @stack))
                """, new { owner, library, stack, ids = blobs }, transaction, cancellationToken: token)).AsList();
            if (members.Count != ids.Length || !members.ToHashSet().SetEquals(ids))
            {
                return false;
            }

            if (action is "keep" or "reopen" && ids.Length == 2 && stack is null)
            {
                connection.Execute("""
                    UPDATE local_items SET photo_keep_with = CASE WHEN @clear THEN NULL WHEN id = @first THEN @second ELSE @first END
                     WHERE id IN @ids;
                    """, new { ids = blobs, first = ids[0], second = ids[1], clear = action == "reopen" }, transaction);
                return true;
            }
            if (action == "unstack" && stack is not null)
            {
                connection.Execute("UPDATE local_items SET photo_stack_id = NULL, photo_stack_order = NULL WHERE id IN @ids;",
                    new { ids = blobs }, transaction);
                return true;
            }
            if ((action == "create" && stack is null && ids.Length >= 2) || (action == "cover" && stack is not null))
            {
                var key = stack ?? Guid.NewGuid();
                for (var i = 0; i < ids.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    connection.Execute("UPDATE local_items SET photo_stack_id = @key, photo_stack_order = @i WHERE id = @id;",
                        new { key, i, id = ids[i] }, transaction);
                }
                return true;
            }
            return false;
        }, ct);
}
