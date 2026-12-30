using Dapper;

namespace MediaEngine.Storage;

public sealed record TitleReference(string Field, string Item, string Label);

public sealed partial class PrivateWorldStore
{
    // Read only the current title's own assertions, never every entity reachable
    // through its world, related works, a subject, or an enrichment traversal.
    public IReadOnlyList<TitleReference> TitleReferences(WorldFile file) =>
        _observer.Query<TitleReference>($"""
            SELECT v.key Field, v.value_qid Item, v.value Label
            FROM works w
            JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id
            JOIN canonical_values identity ON identity.entity_id=a.id AND identity.key='wikidata_qid'
            JOIN canonical_value_arrays v ON v.entity_id=w.id
            LEFT JOIN fictional_entities f ON f.wikidata_qid=v.value_qid
            LEFT JOIN fictional_entity_user_overrides edit ON edit.entity_id=f.id
            WHERE w.id=@Work AND a.id=@Asset AND a.content_hash=@Hash
              AND w.match_level='work' AND w.work_kind IN ('standalone','child')
              AND w.rejected_at IS NULL AND w.placement_unmatched=0
              AND w.wikidata_qid=identity.value AND identity.is_conflicted=0 AND identity.needs_review=0
              AND w.wikidata_qid GLOB 'Q[1-9]*' AND substr(w.wikidata_qid,2) NOT GLOB '*[^0-9]*'
              AND NOT EXISTS (SELECT 1 FROM canonical_values scope WHERE scope.entity_id IN (a.id,w.id)
                  AND ((scope.key='wikidata_qid_scope' AND lower(trim(scope.value))<>'work')
                    OR (scope.key='edition_qid' AND scope.value=w.wikidata_qid)))
              AND {VaultSql.NotVaultAnyEntity("@Work")}
              AND v.key IN ('characters','narrative_location','main_subject')
              AND v.value_qid GLOB 'Q[1-9]*' AND substr(v.value_qid,2) NOT GLOB '*[^0-9]*'
              AND v.value_qid<>w.wikidata_qid AND coalesce(edit.is_hidden,0)=0
              AND length(trim(v.value)) BETWEEN 1 AND 160
            ORDER BY CASE v.key WHEN 'characters' THEN 1 WHEN 'narrative_location' THEN 2 ELSE 3 END,
                     v.ordinal, v.value_qid
            LIMIT 48
            """, new { file.Work, file.Asset, file.Hash }).AsList();
}
