using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage;

public sealed record ReleaseCredit(Guid Asset, Guid Person, string Name, string Role);
public sealed record ReleaseGuide(Guid Collection, Guid Source, Guid Target);
public sealed record ReleasePreference(string Category, string Subject, string Choice);

public sealed class ReleaseFacts
{
    public Guid Asset { get; init; }
    public string? Date { get; init; }
    public string? Region { get; init; }
    public string? Chronology { get; init; }
    public string? Recommendation { get; init; }
    public bool Adaptation { get; init; }
    public double Progress { get; init; }
    public int Plays { get; init; }
}

public sealed class ReleaseManifest
{
    public Guid Collection { get; init; }
    public string Series { get; init; } = "";
    public string Qid { get; init; } = "";
    public string? Title { get; init; }
    public string? Media { get; init; }
    public string? Date { get; init; }
    public string Scope { get; init; } = "";
    public string OrderSource { get; init; } = "";
    public double? Ordinal { get; init; }
    public Guid? Linked { get; init; }
    public string Ownership { get; init; } = "";
}

public sealed record ReleaseSources(ReleaseCredit[] Credits, ReleaseFacts[] Facts, ReleaseManifest[] Manifest,
    ReleaseGuide[] Guides, Dictionary<string, string> Roots, Dictionary<(string Area, string Key), bool> Missing);

public sealed record ReleaseStatus(string ItemKey, string? Date, string? PreviousDate, bool Available, bool Released,
    string? Alert, string? ChangedAt);

/// <summary>All reads of titles and people start from current, authorized IDs. This is never a discovery index.</summary>
public sealed class ReleaseRepository(IDatabaseConnection database)
{
    public bool Watches(Guid profile)
    {
        using var db = database.CreateConnection();
        return db.ExecuteScalar<bool>("""
            SELECT EXISTS(SELECT 1 FROM profile_release_choices WHERE profile_id=@profile
                AND choice IN ('Wish','Follow'))
            """, new { profile });
    }

    public ReleaseSources Sources(Guid profile, IEnumerable<Guid> assets, IEnumerable<Guid> collections,
        IEnumerable<string> roots, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var args = new
        {
            profile,
            assets = GuidSql.ToJsonHexArray(assets),
            groups = GuidSql.ToJsonHexArray(collections),
            roots = System.Text.Json.JsonSerializer.Serialize(roots)
        };
        const string scope = "SELECT unhex(value) FROM json_each(@assets)";
        var credits = PersonCreditSql.ScopedCreditsCte("credits", scope, "release_");
        using var grid = db.QueryMultiple(new CommandDefinition($"""
            WITH {credits}
            SELECT DISTINCT media_asset_id,person_id,person_name,credit_key FROM credits
            WHERE person_id IS NOT NULL AND length(trim(person_name))>0;
            SELECT a.id Asset, COALESCE(s.progress_pct,0) Progress, COALESCE(m.play_count,0) Plays,
                (SELECT value FROM (SELECT value, key, CASE entity_id WHEN a.id THEN 0 WHEN e.id THEN 1 ELSE 2 END priority
                    FROM canonical_values WHERE entity_id IN (w.id,e.id,a.id)
                    AND key IN ('publication_date','release_date','premiere_date','edition_release_date','date')
                    AND is_conflicted=0 AND needs_review=0)
                    ORDER BY CASE key WHEN 'edition_release_date' THEN 0 WHEN 'date' THEN 2 ELSE 1 END,key,priority LIMIT 1) Date,
                (SELECT value FROM (SELECT value, CASE entity_id WHEN a.id THEN 0 WHEN e.id THEN 1 ELSE 2 END priority
                    FROM canonical_values WHERE entity_id IN (w.id,e.id,a.id) AND key='release_region'
                    AND is_conflicted=0 AND needs_review=0)
                    ORDER BY priority LIMIT 1) Region,
                (SELECT value FROM canonical_values WHERE entity_id=w.id AND key='chronological_order'
                    AND is_conflicted=0 AND needs_review=0) Chronology,
                (SELECT value FROM canonical_values WHERE entity_id=w.id AND key='recommended_order'
                    AND is_conflicted=0 AND needs_review=0) Recommendation,
                EXISTS(SELECT 1 FROM entity_relationships WHERE subject_qid=w.wikidata_qid
                    AND relationship_type='based_on' AND is_supplemental=0) Adaptation
            FROM media_assets a JOIN editions e ON e.id=a.edition_id JOIN works w ON w.id=e.work_id
            LEFT JOIN user_states s ON s.asset_id=a.id AND s.user_id=@profile AND s.content_hash=a.content_hash
            LEFT JOIN music_play_stats m ON m.work_id=w.id AND m.profile_id=@profile
            -- readiness: these asset IDs come from the current viewer's ready catalogue
            WHERE a.id IN ({scope});
            SELECT collection_id Collection, series_qid Series, item_qid Qid, item_label Title, media_type Media,
                publication_date Date, membership_scope Scope, order_source OrderSource,
                parsed_ordinal Ordinal, linked_work_id Linked, ownership_state Ownership
            FROM series_manifest_items WHERE collection_id IN (SELECT unhex(value) FROM json_each(@groups))
                AND is_collection=0;
            SELECT collection_id,source_work_id,target_work_id FROM profile_collection_guides WHERE profile_id=@profile
                AND enabled=1 AND collection_id IN (SELECT unhex(value) FROM json_each(@groups));
            SELECT qid,label FROM narrative_roots WHERE qid IN (SELECT value FROM json_each(@roots));
            SELECT media_type,container_key,show_missing FROM profile_sequence_preferences WHERE profile_id=@profile;
            """, args, cancellationToken: ct));
        return new(grid.Read<(Guid, Guid, string, string)>().Select(row => new ReleaseCredit(row.Item1, row.Item2, row.Item3, row.Item4)).ToArray(),
            grid.Read<ReleaseFacts>().ToArray(), grid.Read<ReleaseManifest>().ToArray(),
            grid.Read<(Guid, Guid, Guid)>().Select(row => new ReleaseGuide(row.Item1, row.Item2, row.Item3)).ToArray(),
            grid.Read<(string, string)>().ToDictionary(row => row.Item1, row => row.Item2),
            grid.Read<(string, string, bool)>().ToDictionary(row => (row.Item1, row.Item2), row => row.Item3));
    }

    public Task<T> UpdateAsync<T>(Guid profile, ReleasePreference[] changes, Func<ReleasePreference[], ReleaseStatus[],
        (T Result, ReleaseStatus[] Status)> project, CancellationToken ct) =>
        database.ExecuteWriteAsync((connection, tx, token) =>
        {
            var choices = connection.Query<(string, string, string)>("""
                SELECT category,subject,choice FROM profile_release_choices WHERE profile_id=@profile
                """, new { profile }, tx).Select(row => new ReleasePreference(row.Item1, row.Item2, row.Item3)).ToArray();
            var status = connection.Query<(string, string?, string?, bool, bool, string?, string?)>("""
                SELECT item_key,release_date,previous_date,available,released,alert,changed_at FROM profile_release_status
                WHERE profile_id=@profile
                """, new { profile }, tx).Select(row =>
                    new ReleaseStatus(row.Item1, row.Item2, row.Item3, row.Item4, row.Item5, row.Item6, row.Item7)).ToArray();
            var result = project(choices, status);
            foreach (var change in changes)
            {
                token.ThrowIfCancellationRequested();
                var args = new { profile, change.Category, change.Subject, change.Choice };
                connection.Execute(change.Choice == ""
                    ? "DELETE FROM profile_release_choices WHERE profile_id=@profile AND category=@Category AND subject=@Subject"
                    : """
                      INSERT INTO profile_release_choices(profile_id,category,subject,choice)
                      VALUES(@profile,@Category,@Subject,@Choice)
                      ON CONFLICT(profile_id,category,subject) DO UPDATE SET choice=excluded.choice
                      """, args, tx);
            }
            foreach (var row in result.Status)
            {
                token.ThrowIfCancellationRequested();
                connection.Execute("""
                    INSERT INTO profile_release_status(profile_id,item_key,release_date,previous_date,available,released,alert,changed_at)
                    VALUES(@profile,@ItemKey,@Date,@PreviousDate,@Available,@Released,@Alert,@ChangedAt)
                    ON CONFLICT(profile_id,item_key) DO UPDATE SET release_date=excluded.release_date,
                        previous_date=excluded.previous_date,available=excluded.available,released=excluded.released,
                        alert=excluded.alert,changed_at=excluded.changed_at
                    """, new { profile, row.ItemKey, row.Date, row.PreviousDate, row.Available, row.Released, row.Alert, row.ChangedAt }, tx);
            }
            return result.Result;
        }, ct);
}
