using Dapper;
using MediaEngine.Domain;

namespace MediaEngine.Storage;

public sealed record TitleReference(string Field, string Item, string Label)
{
    // SQLite reports the computed QID as a blob on an empty result. Let Dapper
    // map actual rows by name without inferring constructor types from that schema.
    private TitleReference() : this("", "", "") { }
}

public sealed partial class PrivateWorldStore
{
    private static readonly string TrustedTitle = $"""
            w.id=@Work AND a.id=@Asset AND a.content_hash=@Hash
              AND w.match_level='work' AND w.work_kind IN ('standalone','child')
              AND w.rejected_at IS NULL AND w.placement_unmatched=0
              AND w.wikidata_qid=identity.value AND identity.is_conflicted=0 AND identity.needs_review=0
              AND w.wikidata_qid GLOB 'Q[1-9]*' AND substr(w.wikidata_qid,2) NOT GLOB '*[^0-9]*'
              AND NOT EXISTS (SELECT 1 FROM canonical_values scope WHERE scope.entity_id IN (a.id,w.id)
                  AND ((scope.key='wikidata_qid_scope' AND lower(trim(scope.value))<>'work')
                    OR (scope.key='edition_qid' AND scope.value=w.wikidata_qid)))
              AND {VaultSql.NotVaultAnyEntity("@Work")}
            """;

    // Corroboration only. Never send the synopsis to the caller or borrow it from another copy.
    public string? BookSynopsis(WorldFile file) =>
        _observer.QueryFirstOrDefault<string>($"""
            SELECT d.value FROM works w JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id
            JOIN canonical_values identity ON identity.entity_id=a.id AND identity.key='wikidata_qid'
            JOIN canonical_values d ON d.entity_id=a.id AND d.key='description'
            WHERE {TrustedTitle} AND w.media_type='Books'
              AND d.is_conflicted=0 AND d.needs_review=0 AND length(d.value) BETWEEN 1 AND 16384
              AND d.winning_provider_id IN (@wiki,@apple)
            LIMIT 1
            """, new { file.Work, file.Asset, file.Hash, wiki = WellKnownProviders.Wikidata, apple = WellKnownProviders.AppleApi });

    // Read only the current title's own assertions, never every entity reachable
    // through its world, related works, a subject, or an enrichment traversal.
    public IReadOnlyList<TitleReference> TitleReferences(WorldFile file) =>
        _observer.Query<TitleReference>($"""
            WITH refs(entity_id,key,ordinal,value,value_qid) AS (
                SELECT entity_id,key,ordinal,value,value_qid
                FROM canonical_value_arrays
                WHERE entity_id=@Work AND key IN ('characters','narrative_location','main_subject',
                    'based_on','derivative_work','genre','fictional_universe','franchise','series','set_in_period')
                UNION ALL
                -- Single-valued relationships keep a separate "QID::label" companion.
                -- A manual rename or a stale companion cannot vouch for the other half.
                SELECT s.entity_id,s.key,0,s.value,substr(q.value,1,instr(q.value,'::')-1)
                FROM canonical_values s JOIN canonical_values q
                  ON q.entity_id=s.entity_id AND q.key=s.key||'_qid'
                WHERE s.entity_id=@Work AND s.key IN ('fictional_universe','franchise','series')
                  AND s.winning_provider_id=@wikidata AND q.winning_provider_id=@wikidata
                  AND s.is_conflicted=0 AND q.is_conflicted=0 AND s.needs_review=0 AND q.needs_review=0
                  AND instr(q.value,'::')>1 AND substr(q.value,instr(q.value,'::')+2)=s.value
            )
            SELECT v.key Field, v.value_qid Item, v.value Label
            FROM works w
            JOIN editions e ON e.work_id=w.id
            JOIN media_assets a ON a.edition_id=e.id
            JOIN canonical_values identity ON identity.entity_id=a.id AND identity.key='wikidata_qid'
            JOIN refs v ON v.entity_id=w.id
            LEFT JOIN fictional_entities f ON f.wikidata_qid=v.value_qid
            LEFT JOIN fictional_entity_user_overrides edit ON edit.entity_id=f.id
            WHERE {TrustedTitle}
              AND v.value_qid GLOB 'Q[1-9]*' AND substr(v.value_qid,2) NOT GLOB '*[^0-9]*'
              AND v.value_qid<>w.wikidata_qid AND coalesce(edit.is_hidden,0)=0
              AND length(trim(v.value)) BETWEEN 1 AND 160
            ORDER BY CASE v.key WHEN 'characters' THEN 1 WHEN 'narrative_location' THEN 2
                       WHEN 'main_subject' THEN 3 WHEN 'genre' THEN 5 ELSE 4 END,
                     v.key, v.ordinal, v.value_qid
            LIMIT 48
            """, new { file.Work, file.Asset, file.Hash, wikidata = WellKnownProviders.Wikidata }).AsList();
}
