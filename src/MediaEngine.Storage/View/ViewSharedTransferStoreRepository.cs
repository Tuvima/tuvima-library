using System.Data;
using Dapper;

namespace MediaEngine.Storage.View;

/// <summary>One file of a View item that can be transferred, with whether its folder is Managed or Linked.</summary>
public sealed class ViewTransferFileRow
{
    public Guid FileId { get; init; }
    public string FilePath { get; init; } = "";
    public string ContentHash { get; init; } = "";
    public long ByteSize { get; init; }
    public string Role { get; init; } = "";
    public string StorageMode { get; init; } = "linked";
    public DateTimeOffset ModifiedAt { get; init; }
}

/// <summary>The recorded transfer of one item into the Shared Library.</summary>
public sealed class ViewExistingTransferRow
{
    public Guid Id { get; init; }
    public string Operation { get; init; } = "";
    public string State { get; init; } = "";
    public string? Manifest { get; init; }
}

/// <summary>
/// Query blueprint for moving or copying a View item into the Shared Library: reads take the caller's connection;
/// writes take the caller's connection and transaction, so the service keeps deciding what is published together.
/// </summary>
public static class ViewSharedTransferStoreRepository
{
    /// <summary>The Shared Library of a person's household; null when the person has no household or it has no Shared Library yet.</summary>
    public static Guid? QuerySharedLibraryOfProfile(IDbConnection connection, Guid profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<Guid?>(new CommandDefinition("""
            SELECT sl.library_id
              FROM profiles p
              JOIN view_shared_library sl ON sl.household_id = p.household_id
             WHERE p.id = @profileId;
            """, new { profileId }, cancellationToken: ct));
    }

    /// <summary>True when the item is a Shared Library item or the original of one.</summary>
    public static bool IsInSharedAssets(IDbConnection connection, Guid itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.ExecuteScalar<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM view_shared_assets WHERE item_id=@itemId OR origin_item_id=@itemId;",
            new { itemId }, cancellationToken: ct)) > 0;
    }

    /// <summary>The files of an item with the folder kind they sit in, best copy of each file first.</summary>
    public static List<ViewTransferFileRow> QueryTransferFiles(IDbConnection connection, Guid itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ViewTransferFileRow>(new CommandDefinition("""
            SELECT lf.id AS FileId, lfs.file_path AS FilePath, lf.content_hash AS ContentHash,
                   lf.byte_size AS ByteSize, lif.role AS Role, lfs.modified_at AS ModifiedAt,
                   COALESCE(vs.storage_mode, 'linked') AS StorageMode
              FROM local_item_files lif
              JOIN local_files lf ON lf.id = lif.file_id
              JOIN local_items li ON li.id = lif.item_id
              JOIN local_file_sources lfs ON lfs.file_id = lf.id AND lfs.library_id = li.library_id
              LEFT JOIN view_sources vs ON vs.id = lfs.source_id
             WHERE lif.item_id = @itemId
             ORDER BY CASE COALESCE(vs.storage_mode, 'linked') WHEN 'managed' THEN 0 ELSE 1 END,
                      lif.position, lfs.indexed_at DESC;
            """, new { itemId }, cancellationToken: ct)).ToList();
    }

    /// <summary>The recorded transfer of an item; null when none was started.</summary>
    public static ViewExistingTransferRow? QueryExistingTransfer(IDbConnection connection, Guid itemId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<ViewExistingTransferRow>(new CommandDefinition("""
            SELECT id AS Id, operation AS Operation, state AS State,
                   destination_manifest_json AS Manifest
              FROM view_shared_transfers WHERE item_id = @itemId;
            """, new { itemId }, cancellationToken: ct));
    }

    /// <summary>The household a person belongs to; null when they have none.</summary>
    public static Guid? QueryHouseholdOfProfile(IDbConnection connection, Guid owner, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<Guid?>(new CommandDefinition(
            "SELECT household_id FROM profiles WHERE id = @owner;", new { owner }, cancellationToken: ct));
    }

    /// <summary>The household that owns the server's own Shared library; null when no household exists.</summary>
    public static Guid? QueryServerHousehold(IDbConnection connection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<Guid?>(new CommandDefinition(
            $"SELECT {ViewSharedLibraryRepository.ServerHouseholdSql};", cancellationToken: ct));
    }

    /// <summary>The library file source (folder) of a personal original, by its path; null when none is recorded.</summary>
    public static Guid? QuerySourceOfFilePath(IDbConnection connection, Guid libraryId, string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QueryFirstOrDefault<Guid?>(new CommandDefinition(
            "SELECT source_id FROM local_file_sources WHERE library_id = @LibraryId AND file_path = @path;",
            new { LibraryId = libraryId, path }, cancellationToken: ct));
    }

    /// <summary>Plans (or re-plans) the one transfer of an item.</summary>
    public static int UpsertPlannedTransfer(
        IDbConnection connection, IDbTransaction transaction, Guid transferId, Guid itemId, Guid? contributionItemId,
        string operation, string sourceManifest, string destinationManifest, DateTimeOffset now) =>
        connection.Execute("""
            INSERT INTO view_shared_transfers
                (id, item_id, contribution_item_id, operation, state, source_manifest_json, destination_manifest_json,
                 error, created_at, updated_at, completed_at)
            VALUES (@transferId, @itemId, @contributionItemId, @operation, 'planned', @sourceManifest,
                    @destinationManifest, NULL, @now, @now, NULL)
            ON CONFLICT(item_id) DO UPDATE SET
                operation = excluded.operation,
                contribution_item_id = excluded.contribution_item_id,
                state = excluded.state,
                source_manifest_json = excluded.source_manifest_json,
                destination_manifest_json = excluded.destination_manifest_json,
                error = NULL,
                updated_at = excluded.updated_at,
                completed_at = NULL;
            """, new
        {
            transferId,
            itemId,
            contributionItemId,
            operation,
            sourceManifest,
            destinationManifest,
            now,
        }, transaction);

    /// <summary>The household a person belongs to, read inside the publishing transaction.</summary>
    public static Guid? QueryHouseholdOfProfile(IDbConnection connection, IDbTransaction transaction, Guid profileId) =>
        connection.QuerySingleOrDefault<Guid?>(
            "SELECT household_id FROM profiles WHERE id=@profileId;", new { profileId }, transaction);

    /// <summary>The Shared folder source with this key in a Shared library; null when it does not exist yet.</summary>
    public static Guid? QuerySharedSourceId(
        IDbConnection connection, IDbTransaction transaction, Guid sharedLibraryId, string sourceKey) =>
        connection.QuerySingleOrDefault<Guid?>("""
            SELECT id FROM view_sources
             WHERE scope_kind='shared' AND library_id=@sharedLibraryId AND source_key=@sourceKey;
            """, new { sharedLibraryId, sourceKey }, transaction);

    /// <summary>Adds a Managed Shared folder source.</summary>
    public static void InsertSharedSource(
        IDbConnection connection, IDbTransaction transaction, Guid sourceId, Guid sharedLibraryId, string sourceKey,
        string name, string relativePath, DateTimeOffset now) =>
        connection.Execute("""
            INSERT INTO view_sources
                (id,scope_kind,personal_space_id,library_id,source_type,name,source_key,
                 storage_mode,relative_path,external_path,include_subdirectories,enabled,
                 last_activity_at,created_at,updated_at)
            VALUES (@sourceId,'shared',NULL,@sharedLibraryId,'folder',@name,@sourceKey,
                    'managed',@relativePath,NULL,1,1,@now,@now,@now);
            """, new
        {
            sourceId,
            sharedLibraryId,
            sourceKey,
            name,
            relativePath,
            now,
        }, transaction);

    /// <summary>The Shared item already made from this original; null when there is none.</summary>
    public static Guid? QuerySharedItemOfOrigin(IDbConnection connection, IDbTransaction transaction, Guid itemId) =>
        connection.QuerySingleOrDefault<Guid?>(
            "SELECT item_id FROM view_shared_assets WHERE origin_item_id=@itemId;",
            new { itemId }, transaction);

    /// <summary>Who contributed a contribution item: its original profile, else the contribution's submitter.</summary>
    public static Guid? QueryContributor(IDbConnection connection, IDbTransaction transaction, Guid contributionItem) =>
        connection.QuerySingleOrDefault<Guid?>("""
            SELECT COALESCE(ci.original_profile_id, c.submitted_by_profile_id)
              FROM view_shared_contribution_items ci
              JOIN view_shared_contributions c ON c.id = ci.contribution_id
             WHERE ci.id = @contributionItem;
            """, new { contributionItem }, transaction);

    /// <summary>Makes the Shared item as a copy of the original: its facts, files, tags and document details.</summary>
    public static void CopyItemToShared(
        IDbConnection connection, IDbTransaction transaction, Guid sharedItemId, Guid sharedLibraryId, Guid itemId,
        Guid addedBy, DateTimeOffset now) =>
        connection.Execute("""
            INSERT OR IGNORE INTO local_items
                (id,scope_kind,personal_space_id,owner_profile_id,library_id,media_kind,content_kind,
                 added_by_profile_id,title,
                 primary_file_name,primary_mime_type,captured_at,created_at,updated_at,
                 favorite,hidden,archived_at,trashed_at)
            SELECT @sharedItemId,'shared',NULL,NULL,@sharedLibraryId,media_kind,content_kind,
                   @addedBy,title,
                   primary_file_name,primary_mime_type,captured_at,@now,@now,0,0,NULL,NULL
              FROM local_items WHERE id=@itemId;
            INSERT OR IGNORE INTO local_item_metadata
                (item_id,width,height,duration_seconds,page_count,device_make,device_model,
                 latitude,longitude,location_name,document_text,text_source,metadata_json,updated_at)
            SELECT @sharedItemId,width,height,duration_seconds,page_count,device_make,device_model,
                   latitude,longitude,location_name,document_text,text_source,metadata_json,@now
              FROM local_item_metadata WHERE item_id=@itemId;
            INSERT OR IGNORE INTO local_item_files(item_id,file_id,role,derivative_kind,position,added_at)
            SELECT @sharedItemId,file_id,role,derivative_kind,position,@now
              FROM local_item_files WHERE item_id=@itemId;
            INSERT OR IGNORE INTO local_item_tag_links(item_id,tag_id,added_at)
            SELECT @sharedItemId,tag_id,@now FROM local_item_tag_links WHERE item_id=@itemId;
            INSERT OR IGNORE INTO doc_item_details
                (item_id,document_date,correspondent_id,doc_type_id,archive_number,notes,filing_state,updated_at)
            SELECT @sharedItemId,document_date,correspondent_id,doc_type_id,archive_number,notes,'filed',@now
              FROM doc_item_details WHERE item_id=@itemId;
            INSERT OR IGNORE INTO doc_field_values
                (item_id,field_id,text_value,number_value,date_value,bool_value)
            SELECT @sharedItemId,field_id,text_value,number_value,date_value,bool_value
              FROM doc_field_values WHERE item_id=@itemId;
            INSERT OR IGNORE INTO doc_item_field_sources(item_id,slot,field_id,set_by)
            SELECT @sharedItemId,slot,field_id,set_by
              FROM doc_item_field_sources WHERE item_id=@itemId;
            """, new { sharedItemId, sharedLibraryId, itemId, addedBy, now }, transaction);

    /// <summary>Records where a file of the Shared item is indexed.</summary>
    public static void InsertSharedFileSource(
        IDbConnection connection, IDbTransaction transaction, Guid fileId, Guid sharedLibraryId, Guid? sourceId,
        string destination, DateTimeOffset modifiedAt, DateTimeOffset now) =>
        connection.Execute("""
            INSERT INTO local_file_sources
                (id, file_id, library_id, source_id, device_id, file_path, modified_at, indexed_at)
            VALUES (@id, @FileId, @sharedLibraryId, @sourceId, NULL, @Destination,
                    @ModifiedAt, @now)
            ON CONFLICT(library_id, file_path) DO NOTHING;
            """, new
        {
            id = Guid.NewGuid(),
            FileId = fileId,
            sharedLibraryId,
            sourceId,
            Destination = destination,
            ModifiedAt = modifiedAt,
            now,
        }, transaction);

    /// <summary>Links the Shared item to the original it was made from.</summary>
    public static void InsertSharedAsset(
        IDbConnection connection, IDbTransaction transaction, Guid itemId, Guid sharedItemId, Guid? ownerProfileId,
        string kind, string? label, Guid actorProfileId, DateTimeOffset now) =>
        connection.Execute("""
            INSERT INTO view_shared_assets
                (item_id, origin_item_id, original_profile_id, destination_kind, destination_label,
                 promoted_by_profile_id, promoted_at)
            VALUES (@sharedItemId, @itemId, @OwnerProfileId, @kind, @label, @actorProfileId, @now)
            ON CONFLICT(item_id) DO NOTHING;
            """, new
        {
            itemId,
            sharedItemId,
            OwnerProfileId = ownerProfileId,
            kind,
            label,
            actorProfileId,
            now,
        }, transaction);

    /// <summary>Marks the transfer as published (completed, or waiting for the original to be cleaned up).</summary>
    public static void UpdatePublishedTransfer(
        IDbConnection connection, IDbTransaction transaction, Guid itemId, string state, string destinationManifest,
        DateTimeOffset now, DateTimeOffset? completedAt) =>
        connection.Execute("""
            UPDATE view_shared_transfers
               SET state = @state, destination_manifest_json = @destinationManifest,
                   updated_at = @now, completed_at = @completedAt, error = NULL
             WHERE item_id = @itemId;
            """, new
        {
            itemId,
            state,
            destinationManifest,
            now,
            completedAt,
        }, transaction);

    /// <summary>Forgets where a removed original was indexed.</summary>
    public static void DeleteFileSource(
        IDbConnection connection, IDbTransaction transaction, Guid fileId, Guid libraryId, string source) =>
        connection.Execute("""
            DELETE FROM local_file_sources
             WHERE file_id = @FileId AND library_id = @LibraryId AND file_path = @Source;
            """, new { FileId = fileId, LibraryId = libraryId, Source = source }, transaction);

    /// <summary>Records how far the cleanup of the originals got.</summary>
    public static void UpdateCleanupTransfer(
        IDbConnection connection, IDbTransaction transaction, Guid itemId, string state, string manifest, string? error,
        DateTimeOffset now, bool cleanupPending) =>
        connection.Execute("""
            UPDATE view_shared_transfers
               SET state = @state, destination_manifest_json = @manifest,
                   error = @error, updated_at = @now,
                   completed_at = CASE WHEN @cleanupPending = 0 THEN @now ELSE NULL END
             WHERE item_id = @itemId;
            """, new
        {
            itemId,
            state,
            manifest,
            error,
            now,
            cleanupPending,
        }, transaction);

    /// <summary>Sets the state (and error) of an item's transfer.</summary>
    public static int UpdateTransferState(
        IDbConnection connection, IDbTransaction transaction, Guid itemId, string state, string? error, DateTimeOffset now) =>
        connection.Execute("""
            UPDATE view_shared_transfers SET state = @state, error = @error, updated_at = @now
             WHERE item_id = @itemId;
            """, new { itemId, state, error, now }, transaction);
}
