using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.ReadServices;

/// <summary>An item on a profile's overview that the profile has played.</summary>
public sealed record ProfilePlayedItemRow(
    Guid AssetId,
    Guid WorkId,
    string? WorkMediaType,
    double? ProgressPct,
    DateTimeOffset? LastAccessed,
    string? ExtendedPropertiesJson,
    string? CollectionName,
    string? Title,
    string? Subtitle,
    string? MediaType,
    string? CoverUrl,
    string? Genre);

/// <summary>A file recently added to the library, as the profile overview lists it.</summary>
public sealed record ProfileRecentlyAddedRow(
    Guid AssetId,
    Guid WorkId,
    string? MediaType,
    string? Title,
    string? Subtitle,
    string? CoverUrl,
    string? CollectionName,
    string? Genre,
    DateTimeOffset? AddedAt);

/// <summary>Reads what a profile's overview page lists: the items it has played, what was added lately and how many files each media type holds.</summary>
public sealed class ProfileOverviewReadRepository(IDatabaseConnection db)
{
    /// <summary>The items a profile has played, most recently played first. Anything in a Vault library is left out.</summary>
    public List<ProfilePlayedItemRow> ReadPlayedItems(Guid profileId, int limit)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            -- readiness: a profile's own progress rows; they exist only for items that were played
            SELECT
                us.asset_id,
                w.id AS work_id,
                w.media_type,
                us.progress_pct,
                us.last_accessed,
                us.extended_properties,
                h.display_name AS collection_name,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'title' LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key = 'title' LIMIT 1),
                    NULLIF(ma.file_path_root, ''),
                    'Untitled') AS title,
                COALESCE(
                    (SELECT value FROM canonical_value_arrays WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('author', 'album_artist', 'artist', 'narrator') ORDER BY ordinal LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('show_name', 'series') ORDER BY CASE key WHEN 'show_name' THEN 0 ELSE 1 END LIMIT 1),
                    h.display_name) AS subtitle,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'media_type' LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key = 'media_type' LIMIT 1),
                    w.media_type,
                    'Media') AS media_type,
                CASE WHEN w.media_type = 'TV' THEN
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('cover_url_s', 'poster_url_s', 'cover_url', 'poster_url') ORDER BY CASE WHEN key LIKE '%_s' THEN 0 ELSE 1 END LIMIT 1)
                ELSE COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('cover_url', 'cover', 'image_url') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('cover_url', 'cover', 'image_url') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1)) END AS cover_url,
                (SELECT value FROM canonical_value_arrays WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key = 'genre' ORDER BY ordinal LIMIT 1) AS genre
            FROM user_states us
            JOIN media_assets ma ON ma.id = us.asset_id
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works pw ON pw.id = w.parent_work_id
            LEFT JOIN works gpw ON gpw.id = pw.parent_work_id
            LEFT JOIN collections h ON h.id = w.collection_id
            WHERE us.user_id = @profileId
              AND {VaultSql.NotVaultAsset("ma.id")}
            ORDER BY us.last_accessed DESC
            LIMIT @limit;
            """;
        cmd.Parameters.Add("@profileId", SqliteType.Blob).Value = GuidSql.ToBlob(profileId);
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        var items = new List<ProfilePlayedItemRow>();
        while (reader.Read())
        {
            items.Add(new ProfilePlayedItemRow(
                AssetId: GuidSql.FromDb(reader.GetValue(0)),
                WorkId: GuidSql.FromDb(reader.GetValue(1)),
                WorkMediaType: DataRecordReader.ReadString(reader, 2),
                ProgressPct: DataRecordReader.ReadDouble(reader, 3),
                LastAccessed: DataRecordReader.ReadDateTimeOffset(reader, 4),
                ExtendedPropertiesJson: DataRecordReader.ReadString(reader, 5),
                CollectionName: DataRecordReader.ReadString(reader, 6),
                Title: DataRecordReader.ReadString(reader, 7),
                Subtitle: DataRecordReader.ReadString(reader, 8),
                MediaType: DataRecordReader.ReadString(reader, 9),
                CoverUrl: DataRecordReader.ReadString(reader, 10),
                Genre: DataRecordReader.ReadString(reader, 11)));
        }

        return items;
    }

    /// <summary>The newest owned, ready files, newest first. Anything in a Vault library is left out.</summary>
    public List<ProfileRecentlyAddedRow> ReadRecentlyAdded(int limit)
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT
                ma.id AS asset_id,
                w.id AS work_id,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'media_type' LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key = 'media_type' LIMIT 1),
                    w.media_type,
                    'Media') AS media_type,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'title' LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key = 'title' LIMIT 1),
                    NULLIF(ma.file_path_root, ''),
                    'Untitled') AS title,
                COALESCE(
                    (SELECT value FROM canonical_value_arrays WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('author', 'album_artist', 'artist', 'narrator') ORDER BY ordinal LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('show_name', 'series') ORDER BY CASE key WHEN 'show_name' THEN 0 ELSE 1 END LIMIT 1),
                    h.display_name) AS subtitle,
                CASE WHEN w.media_type = 'TV' THEN
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('cover_url_s', 'poster_url_s', 'cover_url', 'poster_url') ORDER BY CASE WHEN key LIKE '%_s' THEN 0 ELSE 1 END LIMIT 1)
                ELSE COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key IN ('cover_url', 'cover', 'image_url') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key IN ('cover_url', 'cover', 'image_url') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 ELSE 2 END LIMIT 1)) END AS cover_url,
                h.display_name AS collection_name,
                (SELECT value FROM canonical_value_arrays WHERE entity_id = COALESCE(gpw.id, pw.id, w.id) AND key = 'genre' ORDER BY ordinal LIMIT 1) AS genre,
                COALESCE(MAX(mc.claimed_at), datetime('now')) AS added_at
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            LEFT JOIN works pw ON pw.id = w.parent_work_id
            LEFT JOIN works gpw ON gpw.id = pw.parent_work_id
            LEFT JOIN collections h ON h.id = w.collection_id
            LEFT JOIN metadata_claims mc ON mc.entity_id IN (ma.id, e.id, w.id, COALESCE(gpw.id, pw.id, w.id))
            WHERE COALESCE(w.ownership, 'Owned') = 'Owned'
              AND {WorkReadinessSql.ReadyWorkPredicate("w")}
              AND {VaultSql.NotVaultAsset("ma.id")}
            GROUP BY ma.id, w.id, w.media_type, ma.file_path_root, h.display_name
            ORDER BY added_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@limit", limit);

        using var reader = cmd.ExecuteReader();
        var items = new List<ProfileRecentlyAddedRow>();
        while (reader.Read())
        {
            items.Add(new ProfileRecentlyAddedRow(
                AssetId: GuidSql.FromDb(reader.GetValue(0)),
                WorkId: GuidSql.FromDb(reader.GetValue(1)),
                MediaType: DataRecordReader.ReadString(reader, 2),
                Title: DataRecordReader.ReadString(reader, 3),
                Subtitle: DataRecordReader.ReadString(reader, 4),
                CoverUrl: DataRecordReader.ReadString(reader, 5),
                CollectionName: DataRecordReader.ReadString(reader, 6),
                Genre: DataRecordReader.ReadString(reader, 7),
                AddedAt: DataRecordReader.ReadDateTimeOffset(reader, 8)));
        }

        return items;
    }

    /// <summary>How many owned, ready files each media type holds, most first. Anything in a Vault library is left out.</summary>
    public Dictionary<string, int> ReadLibraryCounts()
    {
        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = ma.id AND key = 'media_type' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = w.id AND key = 'media_type' LIMIT 1),
                       w.media_type,
                       'Media') AS media_type,
                   COUNT(DISTINCT ma.id) AS total
            FROM media_assets ma
            JOIN editions e ON e.id = ma.edition_id
            JOIN works w ON w.id = e.work_id
            WHERE COALESCE(w.ownership, 'Owned') = 'Owned'
              AND {WorkReadinessSql.ReadyWorkPredicate("w")}
              AND {VaultSql.NotVaultAsset("ma.id")}
            GROUP BY media_type
            ORDER BY total DESC;
            """;

        using var reader = cmd.ExecuteReader();
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            var key = DataRecordReader.ReadString(reader, 0) ?? "Media";
            counts[key] = reader.GetInt32(1);
        }

        return counts;
    }
}
