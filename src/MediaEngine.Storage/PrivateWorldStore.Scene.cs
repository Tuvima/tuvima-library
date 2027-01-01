using Dapper;

namespace MediaEngine.Storage;

public sealed record LensCastRow(string Qid, string Name, string? Performer, Guid? Portrait)
{
    private LensCastRow() : this("", "", null, null) { }
}
public sealed record LensRelationRow(string Subject, string Kind, string Object, string Label)
{
    private LensRelationRow() : this("", "", "", "") { }
}
public sealed record LensCueRow(long Start, long End, string Text)
{
    private LensCueRow() : this(0, 0, "") { }
}

public sealed partial class PrivateWorldStore
{
    // The durable subtitle index is filled by SubtitleIndexHostedService. Never probe the
    // file or contact a provider while a viewer is seeking. Never combine translations.
    private const string LensTrack = """
            WITH track AS (
                SELECT t.id FROM subtitle_index_tracks t
                LEFT JOIN text_tracks s ON t.text_track_id=s.id
                WHERE t.asset_id=@Asset AND t.lens_source_hash=@Hash AND t.state='Indexed'
                  AND (t.source_kind='Embedded' OR (s.asset_id=@Asset AND s.kind='Subtitles'
                    AND t.source_stamp=COALESCE(s.updated_at,s.created_at)||'|'||s.local_path))
                ORDER BY CASE WHEN lower(t.language) IN ('eng','en') THEN 0 ELSE 1 END,
                         CASE WHEN t.source_kind='Embedded' THEN 0 ELSE 1 END, t.line_count DESC, t.id LIMIT 1
            )
            """;

    public IReadOnlyList<LensCueRow> Dialogue(WorldFile file, double seconds) =>
        _observer.Query<LensCueRow>(LensTrack + """

            SELECT l.start_ms Start,l.end_ms End,l.text Text
            FROM subtitle_lines l JOIN track t ON l.track_id=t.id
            WHERE l.end_ms<=@through AND l.end_ms>=l.start_ms AND length(l.text) BETWEEN 1 AND 600
            ORDER BY l.end_ms DESC,l.line_index DESC LIMIT 5000
            """, new { file.Asset, file.Hash, through = Math.Floor(seconds * 1000) }).AsList();

    private const string SceneScope = """
        WITH RECURSIVE titles(id,parent,qid) AS (
            SELECT w.id,w.parent_work_id,coalesce(w.wikidata_qid,(
                SELECT value FROM canonical_values WHERE entity_id=@Asset AND key='wikidata_qid'
                    AND is_conflicted=0 AND needs_review=0))
            FROM works w WHERE w.id=@Work AND w.rejected_at IS NULL
            UNION
            SELECT w.id,w.parent_work_id,w.wikidata_qid FROM works w JOIN titles t ON t.parent=w.id
            WHERE w.rejected_at IS NULL
        ), people AS (
            SELECT DISTINCT f.id,coalesce(f.wikidata_qid,'') wikidata_qid,f.label
            FROM fictional_entities f
            LEFT JOIN fictional_entity_user_overrides u ON u.entity_id=f.id
            WHERE coalesce(u.is_hidden,0)=0 AND length(f.label) BETWEEN 2 AND 120
            AND NOT EXISTS (SELECT 1 FROM fictional_entity_work_links blocked WHERE blocked.entity_id=f.id
                AND blocked.spoiler_for_work_qid IS NOT NULL)
            AND (f.id IN (SELECT fictional_entity_id FROM character_performer_links WHERE work_qid IN (SELECT qid FROM titles))
              OR (lower(f.entity_sub_type) IN ('character','person','human','fictional character') AND
                f.id IN (SELECT entity_id FROM fictional_entity_work_links WHERE work_qid IN (SELECT qid FROM titles))))
        )

        """;

    public IReadOnlyList<LensCastRow> SceneCast(WorldFile file) =>
        _observer.Query<LensCastRow>(SceneScope + """
            SELECT DISTINCT f.wikidata_qid Qid,f.label Name,p.name Performer,CASE WHEN p.local_headshot_path IS NOT NULL THEN p.id END Portrait
            FROM people f LEFT JOIN character_performer_links c ON c.fictional_entity_id=f.id
                AND c.work_qid IN (SELECT qid FROM titles)
            LEFT JOIN persons p ON p.id=c.person_id
            UNION
            -- Only adjacent name/role claims in the same current provider observation.
            -- A character without a confirmed entity can support dialogue, never a graph edge.
            SELECT '',role.claim_value,actor.claim_value,
                CASE WHEN count(distinct p.id)=1 AND p.local_headshot_path IS NOT NULL THEN p.id END
            FROM metadata_claims actor
            JOIN metadata_claims role ON role.rowid=actor.rowid+1 AND role.entity_id=actor.entity_id
              AND role.provider_id=actor.provider_id AND role.observation_set_id IS actor.observation_set_id
              AND role.claim_key='cast_member_character' AND role.is_current=1
            LEFT JOIN persons p ON p.name=actor.claim_value
            WHERE (actor.entity_id=@Asset OR actor.entity_id IN (SELECT id FROM titles))
              AND actor.claim_key='cast_member' AND actor.is_current=1
              AND length(role.claim_value) BETWEEN 2 AND 120
              AND NOT EXISTS (SELECT 1 FROM fictional_entity_user_overrides u JOIN fictional_entities f
                  ON u.entity_id=f.id WHERE f.label=role.claim_value AND u.is_hidden=1)
              AND NOT EXISTS (SELECT 1 FROM fictional_entity_work_links blocked JOIN fictional_entities f
                  ON blocked.entity_id=f.id WHERE f.label=role.claim_value AND blocked.spoiler_for_work_qid IS NOT NULL)
            GROUP BY actor.claim_value,role.claim_value
            """, new { file.Work, file.Asset }).AsList();

    public IReadOnlyList<LensRelationRow> SceneRelations(WorldFile file) =>
        _observer.Query<LensRelationRow>(SceneScope + """
            SELECT DISTINCT r.subject_qid Subject,r.relationship_type Kind,r.object_qid Object,b.label Label
            FROM entity_relationships r
            JOIN people a ON a.wikidata_qid=r.subject_qid
            JOIN fictional_entities b ON b.wikidata_qid=r.object_qid
            LEFT JOIN fictional_entity_user_overrides edit ON edit.entity_id=b.id
            WHERE r.relationship_type IN ('sibling','child','spouse')
              AND (r.context_work_qid IS NULL OR r.context_work_qid IN (SELECT qid FROM titles))
              AND NOT EXISTS (SELECT 1 FROM fictional_entity_work_links blocked WHERE blocked.entity_id=b.id
                  AND blocked.spoiler_for_work_qid IS NOT NULL)
              AND r.source_provider='wikidata' AND coalesce(edit.is_hidden,0)=0
            """, new { file.Work, file.Asset }).AsList();
}
