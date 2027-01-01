using Dapper;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage;

/// <summary>Resolve book identity across the files of a work, independently of playback order.</summary>
internal static class UniverseEvidence
{
    // Re-evaluate only the affected works on ingestion. The identical statement can be run for a
    // whole catalogue during maintenance. Never supersede a curated, rejected or edition identity.
    internal const string BookIdentitySql = """
        WITH affected AS (
            SELECT e.work_id FROM media_assets a JOIN editions e ON e.id=a.edition_id WHERE a.id=@asset
            UNION
            SELECT work_id FROM editions WHERE @asset IS NULL
        ), candidates AS (
            SELECT w.id, w.wikidata_qid old_qid,
                CASE WHEN count(DISTINCT trim(q.value))=1
                    AND max(q.is_conflicted)=0 AND max(q.needs_review)=0
                    AND max(CASE WHEN scope.value IS NOT NULL AND lower(scope.value)<>'work' THEN 1 ELSE 0 END)=0
                    AND max(CASE WHEN edition.value=q.value OR e.wikidata_qid=q.value THEN 1 ELSE 0 END)=0
                    AND max(CASE WHEN wc.value IS NOT NULL AND wc.value<>q.value THEN 1 ELSE 0 END)=0
                    AND max(CASE WHEN instr(upper(coalesce(w.wikidata_rejected_qids_json,'')), '"'||upper(q.value)||'"')>0 THEN 1 ELSE 0 END)=0
                    AND min(trim(q.value)) GLOB 'Q[1-9]*' AND substr(min(trim(q.value)),2) NOT GLOB '*[^0-9]*'
                    THEN min(trim(q.value)) END AS resolved
            FROM affected JOIN works w ON w.id=affected.work_id
            JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id AND a.is_orphaned=0 AND a.status='Normal'
            LEFT JOIN canonical_values q ON q.entity_id=a.id AND q.key='wikidata_qid'
            LEFT JOIN canonical_values scope ON scope.entity_id=a.id AND scope.key='wikidata_qid_scope'
            LEFT JOIN canonical_values edition ON edition.entity_id=a.id AND edition.key='edition_qid'
            LEFT JOIN canonical_values wc ON wc.entity_id=w.id AND wc.key='wikidata_qid'
            WHERE w.media_type IN ('Books','Audiobooks') AND w.work_kind IN ('standalone','child')
              AND w.is_catalog_only=0 AND w.ownership='Owned' AND w.wikidata_match_locked=0
              AND w.match_level='work' AND w.rejected_at IS NULL AND w.placement_unmatched=0
              AND (w.wikidata_match_source='asset_consensus' OR
                  (nullif(trim(w.wikidata_qid),'') IS NULL AND nullif(trim(w.wikidata_match_source),'') IS NULL))
            GROUP BY w.id
        )
        UPDATE works SET wikidata_qid=c.resolved,
            wikidata_match_source=CASE WHEN c.resolved IS NOT NULL THEN 'asset_consensus' END
        FROM candidates c WHERE works.id=c.id AND c.old_qid IS NOT c.resolved;
        """;

    internal static void RefreshBook(SqliteConnection connection, SqliteTransaction transaction, Guid asset)
        => connection.Execute(BookIdentitySql, new { asset }, transaction);

    // Prefer P31 class IDs. Keep ambiguous evidence unchanged. Positions and literary
    // series are contextual facts, never characters or story events.
    internal const string ClassifySql = """
        WITH RECURSIVE types(id,part,rest) AS (
            SELECT entity_id,'',value||';' FROM canonical_values
            WHERE key='instance_of_qid' AND entity_id=@entity
              AND is_conflicted=0 AND needs_review=0
            UNION ALL
            SELECT entity_id,'',value||';' FROM canonical_values
            WHERE key='instance_of_qid' AND @entity IS NULL
              AND is_conflicted=0 AND needs_review=0
            UNION ALL
            SELECT id,trim(substr(rest,1,instr(rest,';')-1)),substr(rest,instr(rest,';')+1)
            FROM types WHERE rest<>''
        ), evidence AS (
            SELECT id, CASE substr(part,1,instr(part||'::','::')-1)
              WHEN 'Q1145276' THEN 'Location' WHEN 'Q17199338' THEN 'Location'
              WHEN 'Q3624078' THEN 'Location' WHEN 'Q3024240' THEN 'Location'
              WHEN 'Q4835091' THEN 'Location' WHEN 'Q5107' THEN 'Location'
              WHEN 'Q9430' THEN 'Location' WHEN 'Q515' THEN 'Location'
              WHEN 'Q14514600' THEN 'Organization' WHEN 'Q43229' THEN 'Organization'
              WHEN 'Q1127126' THEN 'Organization' WHEN 'Q15690029' THEN 'Organization'
              WHEN 'Q14136353' THEN 'Event' WHEN 'Q17198419' THEN 'Event'
              WHEN 'Q15632617' THEN 'Character' WHEN 'Q95074' THEN 'Character'
              WHEN 'Q136649946' THEN 'Concept' WHEN 'Q4164871' THEN 'Concept'
              WHEN 'Q1667921' THEN 'Concept'
            END kind FROM types
        ), classified AS (
            SELECT id,min(kind) kind FROM evidence GROUP BY id HAVING count(distinct kind)=1
            UNION ALL
            -- A relationship target can arrive as an organization before its own
            -- enrichment. For an unknown class require two independent personal facts.
            SELECT f.id,'Character' FROM fictional_entities f
            WHERE f.id=@entity AND f.entity_sub_type='Organization'
              AND EXISTS (SELECT 1 FROM types WHERE id=f.id AND part GLOB 'Q[1-9]*')
              AND NOT EXISTS (SELECT 1 FROM evidence WHERE id=f.id AND kind IS NOT NULL)
              AND EXISTS (SELECT 1 FROM canonical_values WHERE entity_id=f.id AND key='gender_qid'
                          AND value GLOB 'Q[1-9]*' AND is_conflicted=0 AND needs_review=0)
              AND EXISTS (SELECT 1 FROM canonical_values WHERE entity_id=f.id
                          AND key IN ('father_qid','mother_qid','sibling_qid','spouse_qid','child_qid')
                          AND value GLOB 'Q[1-9]*' AND is_conflicted=0 AND needs_review=0)
        )
        UPDATE fictional_entities AS f SET entity_sub_type=c.kind FROM classified c
        WHERE f.id=c.id AND f.added_by_user=0 AND f.entity_sub_type<>c.kind;
        """;

    internal static void RefreshType(SqliteConnection connection, SqliteTransaction transaction, Guid entity)
        => connection.Execute(ClassifySql, new { entity }, transaction);
}
