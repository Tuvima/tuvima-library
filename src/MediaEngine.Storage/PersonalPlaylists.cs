using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Storage;

public sealed partial class PlaylistRepository
{
    private sealed class PlaylistHeader
    {
        public string Name { get; init; } = "";
        public string? RuleJson { get; init; }
        public string? RuleHash { get; init; }
        public string? Modified { get; init; }
        public bool Enabled { get; init; }
    }

    private sealed class Entry
    {
        public Guid Id { get; init; }
        public Guid WorkId { get; init; }
    }

    public Task<PersonalPlaylistResult> EditPersonalAsync(Guid profileId, Guid id, string action, string? revision,
        PersonalPlaylist? desired, IReadOnlyDictionary<Guid, string> songs, CancellationToken ct = default)
    {
        return _db.ExecuteWriteAsync((conn, tx, token) =>
        {
            token.ThrowIfCancellationRequested();
            var header = conn.QuerySingleOrDefault<PlaylistHeader>(
                """
                SELECT display_name AS Name, rule_json AS RuleJson, rule_hash AS RuleHash,
                       modified_at AS Modified, is_enabled AS Enabled
                FROM collections WHERE id=@id AND profile_id=@profileId AND scope='user'
                  AND owner_kind='Profile' AND audience='Private' AND collection_type='Playlist'
                  AND positions_json IS NULL AND (
                    (membership_mode='Manual' AND resolution='materialized' AND rule_json IS NULL) OR
                    (membership_mode='Smart' AND resolution='query' AND rule_json IS NOT NULL))
                """, new { id, profileId }, tx);
            if (header is null && (action != "create" || desired is null ||
                conn.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM collections WHERE id=@id)", new { id }, tx)))
            {
                return new PersonalPlaylistResult();
            }

            var entries = conn.Query<Entry>(
                "SELECT id AS Id, work_id AS WorkId FROM collection_items WHERE collection_id=@id ORDER BY sort_order, rowid",
                new { id }, tx).ToList();
            // Never replace a list based on a partial view of its contents.
            if (entries.Any(entry => !songs.ContainsKey(entry.WorkId)) ||
                (desired is not null && desired.WorkIds.Any(work => !songs.ContainsKey(work))))
            {
                return new PersonalPlaylistResult();
            }

            string Version(PersonalPlaylist list, string? modified, bool deleted) =>
                Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { id, profileId, list, modified, deleted })));

            var now = DateTimeOffset.UtcNow.ToString("o");
            if (header is not null)
            {
                var current = new PersonalPlaylist(header.Name, header.RuleJson, header.RuleHash, entries.Select(e => e.WorkId).ToArray());
                var version = Version(current, header.Modified, !header.Enabled);
                var result = new PersonalPlaylistResult(current, version, !header.Enabled);
                if (!header.Enabled)
                {
                    // Delete keeps the old timestamp so a lost response can be replayed using its exact precondition.
                    if (action == "delete" && revision == Version(current, header.Modified, false))
                    {
                        return result;
                    }
                    if (action != "restore" || revision != version)
                    {
                        return new PersonalPlaylistResult();
                    }
                }
                else if (action == "load" || action == "restore" ||
                    (desired is not null && desired.Name == current.Name && desired.RuleJson == current.RuleJson &&
                     desired.WorkIds.SequenceEqual(current.WorkIds)))
                {
                    return result;
                }

                if (revision != version || action == "create")
                {
                    return new PersonalPlaylistResult(Conflict: true);
                }
                if (action is "delete" or "restore")
                {
                    var deleted = action == "delete";
                    var modified = deleted ? header.Modified : now;
                    conn.Execute("UPDATE collections SET is_enabled=@enabled, modified_at=@modified WHERE id=@id",
                        new { enabled = !deleted, modified, id }, tx);
                    return new PersonalPlaylistResult(current, Version(current, modified, deleted), deleted);
                }
                if (action != "save" || desired is null || (current.RuleJson is null) != (desired.RuleJson is null))
                {
                    return new PersonalPlaylistResult();
                }
                conn.Execute(
                    """
                    UPDATE collections SET display_name=@Name, modified_at=@now, rule_json=@RuleJson,
                        rule_hash=@RuleHash WHERE id=@id
                    """, new { id, desired.Name, now, desired.RuleJson, desired.RuleHash }, tx);
            }
            else
            {
                var smart = desired!.RuleJson is not null;
                conn.Execute(
                    """
                    INSERT INTO collections(id,display_name,collection_type,scope,profile_id,membership_mode,
                        primary_area,owner_kind,audience,is_enabled,rule_json,resolution,rule_hash,created_at,modified_at)
                    VALUES (@id,@Name,'Playlist','user',@profileId,@mode,'Listen','Profile','Private',1,
                        @RuleJson,@resolution,@RuleHash,@now,@now)
                    """, new
                    {
                        id,
                        desired.Name,
                        profileId,
                        mode = smart ? "Smart" : "Manual",
                        desired.RuleJson,
                        resolution = smart ? "query" : "materialized",
                        desired.RuleHash,
                        now
                    }, tx);
            }

            // Match repeated works in order. Moves retain the existing row, progress and date added.
            var remaining = entries.GroupBy(e => e.WorkId).ToDictionary(g => g.Key, g => new Queue<Entry>(g));
            var position = 0;
            foreach (var work in desired.WorkIds)
            {
                token.ThrowIfCancellationRequested();
                position++;
                if (remaining.TryGetValue(work, out var queue) && queue.TryDequeue(out var entry))
                {
                    conn.Execute("UPDATE collection_items SET sort_order=@position WHERE id=@Id AND sort_order<>@position",
                        new { position, entry.Id }, tx);
                    continue;
                }
                var inserted = conn.Execute(
                    $"""
                    INSERT INTO collection_items(id,collection_id,work_id,sort_order,progress_state,added_at)
                    SELECT @entryId,@id,@work,@position,'not_started',@now WHERE {VaultSql.NotVaultEntity("@work")}
                    """, new { entryId = Guid.NewGuid(), id, work, position, now }, tx);
                if (inserted != 1)
                {
                    throw new InvalidOperationException("The playlist membership changed during this edit.");
                }
            }
            foreach (var entry in remaining.Values.SelectMany(queue => queue))
            {
                conn.Execute("DELETE FROM collection_items WHERE id=@Id", new { entry.Id }, tx);
            }

            return new PersonalPlaylistResult(desired, Version(desired, now, false));
        }, ct);
    }
}
