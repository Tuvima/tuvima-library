using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using MediaEngine.Contracts.Reading;
using MediaEngine.Storage.Contracts;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

/// <summary>The native record remains the sole source for a reader highlight or personal bookmark.</summary>
public sealed partial class NotebookRepository(IDatabaseConnection database)
{
    private sealed class Row
    {
        public Guid Id { get; init; }
        public Guid AssetId { get; init; }
        public string Origin { get; init; } = "";
        public string Kind { get; init; } = "";
        public string Hash { get; init; } = "";
        public string OriginalHash { get; init; } = "";
        public string Saved { get; init; } = "";
        public string? Label { get; init; }
        public string? Note { get; init; }
        public string? Color { get; init; }
        public string? Excerpt { get; init; }
        public string? Locator { get; init; }
        // A mixed UNION can begin with a bookmark's null offsets. Read SQLite's native
        // integers before narrowing so the first row cannot change highlight decoding.
        public long? Chapter { get; init; }
        public long? Start { get; init; }
        public long? End { get; init; }
        public double? Seconds { get; init; }
        public double? Until { get; init; }
        public string? Original { get; init; }
        public string? Overlay { get; init; }
    }

    private static string Digest(object value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));

    private const string PersonalSources = """
        SELECT b.id Id, b.asset_id AssetId, 'bookmark' Origin, b.position_kind Kind,
               a.content_hash Hash, COALESCE(b.notebook_hash,a.content_hash) OriginalHash,
               b.created_at Saved, b.label Label,b.note Note,NULL Color,NULL Excerpt,b.locator Locator,
               b.chapter_index Chapter,NULL AS "Start",NULL AS "End",b.position_seconds Seconds,b.end_seconds Until,
               NULL Original,b.notebook Overlay
        FROM audiobook_bookmarks b JOIN media_assets a ON a.id=b.asset_id
        WHERE b.profile_id=@profile AND b.is_global=0 AND (@id IS NULL OR b.id=@id)
        UNION ALL
        SELECT h.id,h.asset_id,'highlight','text',a.content_hash,COALESCE(h.notebook_hash,a.content_hash),
               h.created_at,NULL,h.note_text,h.color,h.selected_text,h.cfi_range,h.chapter_index,h.start_offset,
               h.end_offset,NULL,NULL,NULL,h.notebook
        FROM reader_highlights h JOIN media_assets a ON a.id=h.asset_id
        WHERE h.user_id=@user AND (@id IS NULL OR h.id=@id)
        UNION ALL
        SELECT n.id,n.asset_id,'annotation','',a.content_hash,n.original_hash,
               n.created_at,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,n.source_json,n.notebook
        FROM notebook_annotations n JOIN media_assets a ON a.id=n.asset_id
        WHERE n.profile_id=@profile AND (@id IS NULL OR n.id=@id)
        """;

    public IReadOnlyList<NotebookItem> List(Guid profile, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        var rows = connection.Query<Row>(new CommandDefinition(PersonalSources,
            new { profile, user = profile.ToString("D"), id = (Guid?)null }, cancellationToken: ct));
        var entries = new List<NotebookItem>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var original = row.Original is null ? Native(row) : JsonSerializer.Deserialize<NotebookSave>(row.Original)!;
            var details = row.Overlay is null ? new NotebookDetails(row.Note, row.Color)
                : JsonSerializer.Deserialize<NotebookDetails>(row.Overlay)!;
            var placed = row.OriginalHash == row.Hash && original.Position is { } position
                ? new NotebookPlacement(row.AssetId, row.Hash, position) : null;
            entries.Add(new(row.Id, row.Origin, row.AssetId, "", "", Guid.Empty, row.OriginalHash, row.Saved,
                original, details, placed, Digest(row), []));
        }
        return entries;
    }

    private static NotebookSave Native(Row row)
    {
        var position = row.Kind switch
        {
            "page" => new NotebookPosition(Page: (int?)row.Seconds),
            "time" => new NotebookPosition(Seconds: row.Seconds, EndSeconds: row.Until),
            _ => new NotebookPosition(Cfi: row.Locator, Chapter: checked((int?)row.Chapter),
                StartOffset: checked((int?)row.Start), EndOffset: checked((int?)row.End)),
        };
        return new(row.Kind, position, row.Label, row.Excerpt, Source: "Library", Reference: row.Locator);
    }

    public async Task<Dictionary<Guid, string[]>> IndexTermsAsync(Guid[] authorizedWorkIds, CancellationToken ct)
    {
        var rows = await new CanonicalValueArrayRepository(database).GetAllByEntitiesAsync(authorizedWorkIds, ct);
        return rows.ToDictionary(pair => pair.Key, pair => pair.Value
            .Where(field => field.Key is "genre" or "author" or "cast_member" or "narrator" or "director"
                or "artist" or "subject" or "main_subject")
            .SelectMany(field => field.Value.Select(value => value.Value)).ToArray());
    }

    public IReadOnlyDictionary<Guid, string> Hashes(IEnumerable<Guid> assets)
    {
        using var connection = database.CreateConnection();
        var results = new Dictionary<Guid, string>();
        foreach (var batch in assets.Distinct().Chunk(400))
        {
            foreach (var row in connection.Query<(Guid AssetId, string Hash)>(
                "SELECT id,content_hash FROM media_assets WHERE id IN @batch", new { batch = batch.Select(GuidSql.ToBlob).ToArray() }))
            {
                results[row.AssetId] = row.Hash;
            }
        }
        return results;
    }

    public Task<int> AddAsync(Guid profile, Guid assetId, NotebookBatch batch, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, token) =>
        {
            if (!Matches(connection, tx, assetId, batch.ContentHash))
            {
                return -1;
            }

            var count = 0;
            foreach (var item in batch.Items)
            {
                token.ThrowIfCancellationRequested();
                // Identity includes source and exact evidence, never just the quoted text.
                // A conflicting revision of an imported note is preserved separately.
                var key = item.ExternalId is null ? null : Digest(item with { ContentHash = item.ContentHash ?? batch.ContentHash });
                count += connection.Execute("""
                    INSERT INTO notebook_annotations(id,profile_id,asset_id,original_hash,source_json,notebook,import_key,created_at)
                    VALUES(@id,@profile,@assetId,@hash,@source,@details,@key,@created)
                    ON CONFLICT(profile_id,asset_id,import_key) DO NOTHING;
                    """, new
                {
                    id = Guid.NewGuid(),
                    profile,
                    assetId,
                    hash = item.ContentHash ?? batch.ContentHash,
                    source = JsonSerializer.Serialize(item with { Details = null }),
                    details = JsonSerializer.Serialize(item.Details ?? new NotebookDetails()),
                    key,
                    created = DateTimeOffset.UtcNow.ToString("O"),
                }, tx);
            }
            return count;
        }, ct);

    public Task<bool> EditAsync(Guid profile, Guid assetId, Guid id, NotebookChange change, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, _) =>
        {
            var current = connection.Query<Row>(PersonalSources, new { profile, id, user = profile.ToString("D") }, tx)
                .SingleOrDefault(row => row.AssetId == assetId && row.Origin == change.Origin);
            if (current is null || Digest(current) != change.Revision)
            {
                return false;
            }
            if (change.Details.Correction is { } placement &&
                (!Matches(connection, tx, placement.AssetId, placement.ContentHash) ||
                    connection.ExecuteScalar<int>("""
                        SELECT COUNT(DISTINCT e.work_id) FROM media_assets a JOIN editions e ON e.id=a.edition_id
                        WHERE a.id IN (@assetId,@target)
                        """, new { assetId, target = placement.AssetId }, tx) != 1))
            {
                return false;
            }

            return StoreDetails(connection, tx, profile, id, current.Origin, change.Details);
        }, ct);

    private static bool StoreDetails(SqliteConnection connection, SqliteTransaction tx, Guid profile, Guid id,
        string origin, NotebookDetails details)
    {
        var sql = origin switch
        {
            "highlight" => """
                UPDATE reader_highlights SET notebook=@json, note_text=json_extract(@json,'$.Note'),
                    color=COALESCE(json_extract(@json,'$.Color'),color)
                WHERE id=@id AND user_id=@user
                """,
            "bookmark" => "UPDATE audiobook_bookmarks SET notebook=@json WHERE id=@id AND profile_id=@profile AND is_global=0",
            _ => "UPDATE notebook_annotations SET notebook=@json WHERE id=@id AND profile_id=@profile",
        };
        return connection.Execute(sql, new
        {
            profile,
            id,
            user = profile.ToString("D"),
            json = JsonSerializer.Serialize(details),
        }, tx) == 1;
    }

    private static bool Matches(SqliteConnection connection, SqliteTransaction tx, Guid asset, string hash) =>
        connection.ExecuteScalar<int>("SELECT COUNT(*) FROM media_assets WHERE id=@asset AND content_hash=@hash",
            new { asset, hash }, tx) == 1;
}
