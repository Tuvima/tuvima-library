using System.Data;
using Dapper;
using MediaEngine.Domain;

namespace MediaEngine.Storage.Details;

public sealed class AppearanceEvidence
{
    public Guid AssetId { get; init; }
    public string Name { get; init; } = "";
    public string? Identity { get; init; }
}

public sealed class AppearanceCandidate
{
    public Guid AssetId { get; init; }
    public Guid WorkId { get; init; }
    public string Identity { get; init; } = "";
    public string Title { get; init; } = "";
}

/// <summary>Only direct issue and work observations. A volume's character list says nothing about its children.</summary>
public static class AppearanceEvidenceReader
{
    // A shared universe, a series fallback and a supplemental appearance never establish an issue credit.
    private static readonly string GraphLinks = $"""
        FROM fictional_entities character
        JOIN fictional_entity_work_links link ON link.entity_id = character.id
        JOIN works subject ON subject.wikidata_qid = link.work_qid
        JOIN editions edition ON edition.work_id = subject.id
        JOIN media_assets file ON file.edition_id = edition.id
        LEFT JOIN fictional_entity_user_overrides edit ON edit.entity_id = character.id
        WHERE character.entity_sub_type = 'Character' AND COALESCE(edit.is_hidden,0) = 0
          AND link.link_type IN ('appears_in','first_appearance','portrayed_in')
          AND link.is_supplemental = 0 AND link.spoiler_for_work_qid IS NULL
          AND lower(trim(COALESCE(link.appearance_role,''))) NOT IN ('mention','mentioned','cover','cover only','cover-only','uncertain')
          AND subject.match_level = 'work' AND subject.is_catalog_only = 0
          AND {WorkReadinessSql.ReadyMarkPredicate("subject")}
          AND subject.media_type IN ('Books','Audiobooks','Movies','Comics')
          AND NOT EXISTS (SELECT 1 FROM canonical_values scope
              WHERE scope.entity_id IN (file.id, subject.id) AND scope.key='wikidata_qid_scope'
                AND lower(scope.value) IN ('series','volume','run','show'))
        """;

    // The canonical key/value index narrows this to external character aliases. Cross-provider
    // joins require a current unambiguous observation in both directions, never a display name.
    public static IReadOnlyDictionary<string, string> Aliases(IDbConnection db, string[] keys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (keys.Length == 0)
        {
            return new Dictionary<string, string>();
        }

        var rows = db.Query<(string External, string Qid)>(new CommandDefinition("""
            WITH verified AS NOT MATERIALIZED (
                SELECT c.value AS external, f.wikidata_qid AS qid
                FROM canonical_values c
                JOIN fictional_entities f ON f.id=c.entity_id AND f.entity_sub_type='Character'
                WHERE c.key=@key AND c.value GLOB 'cv:[1-9]*'
                  AND c.winning_provider_id=@provider AND c.is_conflicted=0 AND c.needs_review=0
                  AND EXISTS (SELECT 1 FROM metadata_claims m WHERE m.entity_id=f.id AND m.provider_id=@provider
                      AND m.claim_key=@key AND m.is_current=1 AND m.claim_value=c.value)
                  AND NOT EXISTS (SELECT 1 FROM metadata_claims m WHERE m.entity_id=f.id AND m.provider_id=@provider
                      AND m.claim_key=@key AND m.is_current=1 AND m.claim_value<>c.value)
            ), candidates AS (
                SELECT external,qid FROM verified WHERE external IN @keys
                UNION SELECT external,qid FROM verified WHERE qid IN @keys
            )
            SELECT v.external,v.qid FROM candidates v
            WHERE NOT EXISTS (SELECT 1 FROM verified other WHERE other.external=v.external AND other.qid<>v.qid)
              AND NOT EXISTS (SELECT 1 FROM fictional_entities f JOIN fictional_entity_user_overrides o ON f.id=o.entity_id
                  WHERE f.wikidata_qid=v.qid AND o.is_hidden=1)
            """, new { keys, key = MetadataFieldConstants.CharacterAlias, provider = GuidSql.ToBlob(WellKnownProviders.Wikidata) },
            cancellationToken: ct));
        return rows.ToDictionary(x => x.External, x => x.Qid, StringComparer.Ordinal);
    }

    public static IEnumerable<AppearanceEvidence> Read(IDbConnection db, Guid[] assets, CancellationToken ct)
    {
        if (assets.Length == 0)
        {
            return [];
        }

        ct.ThrowIfCancellationRequested();
        return db.Query<AppearanceEvidence>(new CommandDefinition($"""
            SELECT entity_id AS AssetId, claim_value AS Name, NULL AS Identity
            FROM metadata_claims WHERE entity_id IN @assets AND is_current = 1
              AND provider_id IN (@local, @comic) AND claim_key = 'characters'
            UNION ALL
            SELECT entity_id, substr(claim_value,instr(claim_value,'|')+1),
                   'cv:' || substr(claim_value,1,instr(claim_value,'|')-1)
            FROM metadata_claims WHERE entity_id IN @assets AND is_current = 1
              AND provider_id = @comic AND claim_key = 'comicvine_character' AND instr(claim_value,'|') > 1
            UNION ALL
            SELECT a.entity_id, a.value, a.value_qid FROM canonical_value_arrays a
            WHERE a.entity_id IN @assets AND a.key = 'characters' AND a.value_qid IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM canonical_values s WHERE s.entity_id=a.entity_id
                  AND s.key='wikidata_qid_scope' AND s.value='series')
              AND NOT EXISTS (SELECT 1 FROM fictional_entities c JOIN fictional_entity_user_overrides o
                  ON o.entity_id=c.id WHERE c.wikidata_qid=a.value_qid AND o.is_hidden=1)
            UNION ALL
            SELECT file.id, COALESCE(NULLIF(edit.label,''),character.label), character.wikidata_qid
            {GraphLinks} AND file.id IN @assets
            """, new { assets = assets.Select(GuidSql.ToBlob).ToArray(), local = GuidSql.ToBlob(WellKnownProviders.LocalProcessor), comic = GuidSql.ToBlob(WellKnownProviders.ComicVine) }, cancellationToken: ct));
    }

    public static IEnumerable<AppearanceCandidate> Find(IDbConnection db, string[] ids, CancellationToken ct)
    {
        if (ids.Length == 0)
        {
            return [];
        }

        ct.ThrowIfCancellationRequested();
        return db.Query<AppearanceCandidate>(new CommandDefinition($"""
            WITH evidence(asset, identity) AS (
              SELECT entity_id, value_qid FROM canonical_value_arrays
              WHERE key='characters' AND value_qid IN @ids
              UNION ALL
              SELECT file.id, character.wikidata_qid
              {GraphLinks} AND character.wikidata_qid IN @ids
              UNION ALL
              SELECT entity_id, 'cv:' || substr(claim_value,1,instr(claim_value,'|')-1)
              FROM metadata_claims WHERE provider_id=@comic AND is_current=1 AND claim_key='comicvine_character'
                AND 'cv:' || substr(claim_value,1,instr(claim_value,'|')-1) IN @ids
            )
            SELECT ma.id AS AssetId, w.id AS WorkId, e.identity AS Identity, COALESCE(NULLIF(t.value,''),wt.value) AS Title
            FROM evidence e JOIN media_assets ma ON ma.id=e.asset
              JOIN editions ed ON ed.id=ma.edition_id JOIN works w ON w.id=ed.work_id
              LEFT JOIN canonical_values t ON t.entity_id=ma.id AND t.key='title'
              LEFT JOIN canonical_values wt ON wt.entity_id=w.id AND wt.key='title'
            WHERE {WorkReadinessSql.ReadyMarkPredicate("w")}
              AND COALESCE(NULLIF(t.value,''),NULLIF(wt.value,'')) IS NOT NULL
              AND (e.identity LIKE 'cv:%' OR NOT EXISTS (
                  SELECT 1 FROM canonical_values s WHERE s.entity_id=ma.id
                    AND s.key='wikidata_qid_scope' AND s.value='series'))
            """, new { ids, comic = GuidSql.ToBlob(WellKnownProviders.ComicVine) }, cancellationToken: ct));
    }
}
