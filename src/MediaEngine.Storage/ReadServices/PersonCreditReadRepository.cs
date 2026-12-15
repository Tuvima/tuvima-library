using System.Data;
using Dapper;
using Microsoft.Data.Sqlite;

namespace MediaEngine.Storage.ReadServices;

public sealed class WorkIdentityRow
{
    public Guid WorkId { get; init; }
    public string? WorkQid { get; init; }
    public Guid? RootWorkId { get; init; }
    public string? RootWorkQid { get; init; }
}

public sealed class ExplicitCastRow
{
    public long LinkOrder { get; init; }
    public Guid? ActorPersonId { get; init; }
    public string? ActorName { get; init; }
    public string? ActorQid { get; init; }
    public string? ActorHeadshotUrl { get; init; }
    public string? ActorLocalHeadshotPath { get; init; }
    public Guid CharacterId { get; init; }
    public string? CharacterName { get; init; }
    public string? CharacterQid { get; init; }
    public string? CharacterImageUrl { get; init; }
    public Guid? PortraitId { get; init; }
    public string? PortraitImageUrl { get; init; }
    public string? PortraitLocalImagePath { get; init; }
    public bool PortraitIsDefault { get; init; }
}

public sealed class ActorOnlyRow
{
    public long LinkOrder { get; init; }
    public Guid? ActorPersonId { get; init; }
    public string? ActorName { get; init; }
    public string? ActorQid { get; init; }
    public string? ActorHeadshotUrl { get; init; }
    public string? ActorLocalHeadshotPath { get; init; }
}

public sealed class CastClaimRow
{
    public long RowNumber { get; init; }
    public string ClaimKey { get; init; } = string.Empty;
    public string ClaimValue { get; init; } = string.Empty;
}

public sealed class CanonicalArrayEntryRow
{
    public int Ordinal { get; init; }
    public string Value { get; init; } = string.Empty;
    public string? ValueQid { get; init; }
}

public sealed class PersonGroupMemberRow
{
    public Guid Id { get; init; }
    public string? Name { get; init; }
    public string? DateRange { get; init; }
    public string? HeadshotUrl { get; init; }
    public string? LocalHeadshotPath { get; init; }
}

public sealed class PersonLibraryCreditRow
{
    public Guid WorkId { get; init; }
    public Guid RootWorkId { get; init; }
    public Guid? CollectionId { get; init; }
    public string? MediaType { get; init; }
    public string? CollectionTitle { get; init; }
    public string? CollectionQid { get; init; }
    public string? WorkQid { get; init; }
    public string? RootWorkQid { get; init; }
    public string? Title { get; init; }
    public string? RootTitle { get; init; }
    public string? Year { get; init; }
    public string Role { get; init; } = string.Empty;
    public string AssociationType { get; init; } = "Direct";
    public Guid? ViaGroupId { get; init; }
    public string? ViaGroupName { get; init; }
    public string? MembershipStartDate { get; init; }
    public string? MembershipEndDate { get; init; }
    public bool IsThroughGroup => AssociationType.Equals("ThroughGroup", StringComparison.OrdinalIgnoreCase);
    public Guid? RootCoverAssetId { get; init; }
    public Guid? FirstAssetId { get; init; }
}

public sealed class PersonCreditCharacterRow
{
    public string? WorkQid { get; init; }
    public Guid CharacterId { get; init; }
    public string? CharacterName { get; init; }
    public string? CharacterQid { get; init; }
    public string? CharacterImageUrl { get; init; }
    public Guid? PortraitId { get; init; }
    public string? PortraitImageUrl { get; init; }
    public string? PortraitLocalImagePath { get; init; }
    public bool PortraitIsDefault { get; init; }
}

/// <summary>
/// The query text behind the cast and library credits of a Work or a person. Callers pass the connection of
/// their own unit of work.
/// </summary>
public static class PersonCreditReadRepository
{
    public static Task<WorkIdentityRow?> FindWorkIdentityAsync(IDbConnection conn, Guid workId) =>
        Task.FromResult(conn.QueryFirstOrDefault<WorkIdentityRow>(
            """
            -- readiness: credit context of one work, looked up by id
            SELECT w.id AS WorkId,
                   COALESCE(
                       NULLIF(TRIM(w.wikidata_qid), ''),
                       (SELECT cv.value
                        FROM editions e
                        INNER JOIN media_assets ma ON ma.edition_id = e.id
                        INNER JOIN canonical_values cv ON cv.entity_id = ma.id
                        WHERE e.work_id = w.id AND cv.key = 'wikidata_qid'
                        LIMIT 1),
                       (SELECT cv.value
                        FROM canonical_values cv
                        WHERE cv.entity_id = w.id AND cv.key = 'wikidata_qid'
                        LIMIT 1),
                       (SELECT ij.resolved_qid
                        FROM editions e
                        INNER JOIN media_assets ma ON ma.edition_id = e.id
                        INNER JOIN identity_jobs ij ON ij.entity_id = ma.id
                        WHERE e.work_id = w.id
                          AND ij.resolved_qid IS NOT NULL
                          AND TRIM(ij.resolved_qid) <> ''
                        ORDER BY ij.updated_at DESC, ij.created_at DESC
                        LIMIT 1)
                   ) AS WorkQid,
                   COALESCE(gp.id, p.id, w.id) AS RootWorkId,
                   COALESCE(
                       NULLIF(TRIM(root.wikidata_qid), ''),
                       (SELECT cv.value
                        FROM canonical_values cv
                        WHERE cv.entity_id = root.id AND cv.key = 'wikidata_qid'
                        LIMIT 1),
                       (SELECT cv.value
                        FROM editions e
                        INNER JOIN media_assets ma ON ma.edition_id = e.id
                        INNER JOIN canonical_values cv ON cv.entity_id = ma.id
                        WHERE e.work_id = root.id AND cv.key = 'wikidata_qid'
                        LIMIT 1)
                   ) AS RootWorkQid
            FROM works w
            LEFT JOIN works p
                ON p.id = w.parent_work_id
            LEFT JOIN works gp
                ON gp.id = p.parent_work_id
            LEFT JOIN works root
                ON root.id = COALESCE(gp.id, p.id, w.id)
            WHERE w.id = @workId
            LIMIT 1;
            """,
            new { workId }));

    public static Task<List<ExplicitCastRow>> QueryExplicitCastRowsAsync(IDbConnection conn, string workQid) => Task.FromResult<List<ExplicitCastRow>>((conn.Query<ExplicitCastRow>(
            """
            SELECT cpl.rowid             AS LinkOrder,
                   p.id                  AS ActorPersonId,
                   p.name                AS ActorName,
                   p.wikidata_qid        AS ActorQid,
                   p.headshot_url        AS ActorHeadshotUrl,
                   p.local_headshot_path AS ActorLocalHeadshotPath,
                   fe.id                 AS CharacterId,
                   fe.label              AS CharacterName,
                   fe.wikidata_qid       AS CharacterQid,
                   fe.image_url          AS CharacterImageUrl,
                   cp.id                 AS PortraitId,
                   cp.image_url          AS PortraitImageUrl,
                   cp.local_image_path   AS PortraitLocalImagePath,
                   cp.is_default         AS PortraitIsDefault
            FROM character_performer_links cpl
            INNER JOIN persons p
                ON p.id = cpl.person_id
            LEFT JOIN fictional_entities fe
                ON fe.id = cpl.fictional_entity_id
            LEFT JOIN character_portraits cp
                ON cp.fictional_entity_id = fe.id
               AND cp.person_id = p.id
            WHERE cpl.work_qid = @workQid
            ORDER BY cpl.rowid, fe.label, cp.is_default DESC;
            """,
            new { workQid })).ToList());

    public static Task<List<ActorOnlyRow>> QueryActorOnlyRowsAsync(IDbConnection conn, Guid workId)
    {
        // A show's page asks for the show's own work, which holds no files itself: its seasons' and episodes' files count too, so the
        // show's cast is each person once. Credits are worked out for those files only. Filtering the whole-library credit view by work still
        // built every file's credits first: about 1 s per movie, episode or show page at 4,000 works (B29).
        var workCreditsCte = PersonCreditSql.ScopedCreditsCte(
            "work_credits",
            """
            -- readiness: the files of one show's own works, looked up by the show's id
            SELECT ma.id
            FROM media_assets ma
            INNER JOIN editions e ON e.id = ma.edition_id
            INNER JOIN works w ON w.id = e.work_id
            LEFT JOIN works p ON p.id = w.parent_work_id
            WHERE w.id = @workId
               OR w.parent_work_id = @workId
               OR p.parent_work_id = @workId
            """,
            "actor_");
        return Task.FromResult<List<ActorOnlyRow>>((conn.Query<ActorOnlyRow>(
            $"""
            WITH {workCreditsCte}
            SELECT MIN(primary_credit.billing_order) AS LinkOrder,
                   p.id                  AS ActorPersonId,
                   p.name                AS ActorName,
                   p.wikidata_qid        AS ActorQid,
                   p.headshot_url        AS ActorHeadshotUrl,
                   p.local_headshot_path AS ActorLocalHeadshotPath
            FROM work_credits primary_credit
            INNER JOIN persons p
                ON p.id = primary_credit.person_id
            WHERE primary_credit.role = 'Actor'
            GROUP BY p.id, p.name, p.wikidata_qid, p.headshot_url, p.local_headshot_path
            ORDER BY MIN(primary_credit.billing_order);
            """,
            new { workId })).ToList());
    }

    /// <summary>The cast claims of one entity, with the character claims, in claim order.</summary>
    public static Task<List<CastClaimRow>> QueryCastClaimRowsAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<List<CastClaimRow>>((conn.Query<CastClaimRow>(new CommandDefinition(
            """
            SELECT mc.rowid       AS RowNumber,
                   mc.claim_key   AS ClaimKey,
                   mc.claim_value AS ClaimValue
            FROM metadata_claims mc
            WHERE mc.entity_id = @workId
              AND mc.is_current = 1
              AND mc.claim_key IN ('cast_member', 'cast_member_qid', 'cast_member_character')
              AND NULLIF(mc.claim_value, '') IS NOT NULL
            ORDER BY mc.rowid;
            """,
            new { workId },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The cast array entries on the files of one Work, in order.</summary>
    public static Task<List<CanonicalArrayEntryRow>> QueryAssetCastEntriesAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<List<CanonicalArrayEntryRow>>((conn.Query<CanonicalArrayEntryRow>(new CommandDefinition(
            """
            SELECT cva.ordinal   AS Ordinal,
                   cva.value     AS Value,
                   cva.value_qid AS ValueQid
            FROM editions e
            INNER JOIN media_assets ma
                ON ma.edition_id = e.id
            INNER JOIN canonical_value_arrays cva
                ON cva.entity_id = ma.id
               AND cva.key = 'cast_member'
            WHERE e.work_id = @workId
            ORDER BY cva.ordinal ASC;
            """,
            new { workId },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The cast claims on the files of one Work, in claim order.</summary>
    public static Task<List<CastClaimRow>> QueryAssetCastClaimRowsAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<List<CastClaimRow>>((conn.Query<CastClaimRow>(new CommandDefinition(
            """
            SELECT mc.rowid       AS RowNumber,
                   mc.claim_key   AS ClaimKey,
                   mc.claim_value AS ClaimValue
            FROM editions e
            INNER JOIN media_assets ma
                ON ma.edition_id = e.id
            INNER JOIN metadata_claims mc
                ON mc.entity_id = ma.id
            WHERE e.work_id = @workId
              AND mc.claim_key IN ('cast_member', 'cast_member_qid')
              AND NULLIF(mc.claim_value, '') IS NOT NULL
            ORDER BY mc.rowid;
            """,
            new { workId },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The cast and cast-id claims of one entity, in claim order (the ranking source).</summary>
    public static Task<List<CastClaimRow>> QueryCastRankClaimRowsAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<List<CastClaimRow>>((conn.Query<CastClaimRow>(new CommandDefinition(
            """
            SELECT mc.rowid       AS RowNumber,
                   mc.claim_key   AS ClaimKey,
                   mc.claim_value AS ClaimValue
            FROM metadata_claims mc
            WHERE mc.entity_id = @workId
              AND mc.claim_key IN ('cast_member', 'cast_member_qid')
              AND NULLIF(mc.claim_value, '') IS NOT NULL
            ORDER BY mc.rowid;
            """,
            new { workId },
            cancellationToken: ct))).ToList());
    }

    /// <summary>The members of a group (when the person is a group) or the groups the person belongs to.</summary>
    public static Task<List<PersonGroupMemberRow>> QueryGroupMembersAsync(IDbConnection conn, Guid personId, bool isGroup) => Task.FromResult<List<PersonGroupMemberRow>>((conn.Query<PersonGroupMemberRow>(
            isGroup
                ? """
                  SELECT p.id AS Id,
                         p.name AS Name,
                         p.headshot_url AS HeadshotUrl,
                         p.local_headshot_path AS LocalHeadshotPath,
                         CASE
                             WHEN pgm.start_date IS NOT NULL AND pgm.end_date IS NOT NULL THEN pgm.start_date || ' - ' || pgm.end_date
                             WHEN pgm.start_date IS NOT NULL THEN pgm.start_date || ' - present'
                             WHEN pgm.end_date IS NOT NULL THEN 'Until ' || pgm.end_date
                             ELSE NULL
                         END AS DateRange
                  FROM person_group_members pgm
                  INNER JOIN persons p ON p.id = pgm.member_id
                  WHERE pgm.group_id = @personId
                  ORDER BY p.name;
                  """
                : """
                  SELECT p.id AS Id,
                         p.name AS Name,
                         p.headshot_url AS HeadshotUrl,
                         p.local_headshot_path AS LocalHeadshotPath,
                         CASE
                             WHEN pgm.start_date IS NOT NULL AND pgm.end_date IS NOT NULL THEN pgm.start_date || ' - ' || pgm.end_date
                             WHEN pgm.start_date IS NOT NULL THEN pgm.start_date || ' - present'
                             WHEN pgm.end_date IS NOT NULL THEN 'Until ' || pgm.end_date
                             ELSE NULL
                         END AS DateRange
                  FROM person_group_members pgm
                  INNER JOIN persons p ON p.id = pgm.group_id
                  WHERE pgm.member_id = @personId
                  ORDER BY p.name;
                  """,
            new { personId })).ToList());

    public static Task<List<PersonLibraryCreditRow>> QueryLibraryCreditRowsAsync(SqliteConnection conn, Guid personId, CancellationToken ct)
    {
        // Preparing the combined credit and borrowed-year query is expensive even for a person with no works.
        // Pass only the resolved file/person/role triples between the two statements, in one read snapshot.
        // Keep co-credits too: the collective pseudonym check below needs them.
        ct.ThrowIfCancellationRequested();
        var candidateAssetsCte = PersonCreditSql.CandidateAssetsCte(
            "credit_candidate_assets",
            """
            SELECT id, name, wikidata_qid FROM persons WHERE id = @personId
            UNION
            SELECT group_person.id, group_person.name, group_person.wikidata_qid
            FROM person_group_members membership
            INNER JOIN persons group_person ON group_person.id = membership.group_id
            WHERE membership.member_id = @personId
            """,
            "cc_");
        var scopedCreditsCte = PersonCreditSql.ScopedCreditsCte(
            "credit_rows",
            "SELECT asset_id FROM credit_candidate_assets",
            "cr_");
        using var snapshot = conn.BeginTransaction(deferred: true);
        var credits = conn.ExecuteScalar<string>(new CommandDefinition(
            $"""
            WITH {candidateAssetsCte}, {scopedCreditsCte}
            SELECT json_group_array(json_array(hex(media_asset_id), hex(person_id), role))
            FROM credit_rows WHERE person_id IS NOT NULL;
            """, new { personId }, snapshot, cancellationToken: ct));
        if (credits is null or "[]")
        {
            return Task.FromResult(new List<PersonLibraryCreditRow>());
        }

        ct.ThrowIfCancellationRequested();
        // The borrowed audiobook year is worked out once for the person's audiobooks, not once per row.
        var relatedBookYearCte = MediaDateSql.RelatedBookOriginalYearCte(
            "credit_related_book_year",
            """
            -- readiness: candidates for the borrowed year only; the read's own rows carry the Ready filter
            SELECT credit_work.id AS work_id, credit_asset.id AS asset_id
            FROM effective_credit candidate_credit
            INNER JOIN media_assets credit_asset ON credit_asset.id = candidate_credit.media_asset_id
            INNER JOIN editions credit_edition ON credit_edition.id = credit_asset.edition_id
            INNER JOIN works credit_work ON credit_work.id = credit_edition.work_id
            WHERE LOWER(COALESCE(credit_work.media_type, '')) LIKE '%audio%'
            """,
            "rby_");
        var displayYearSql = MediaDateSql.DisplayOriginalYear(
            "w.id",
            "COALESCE(gp.id, p.id, w.id)",
            "ma.id",
            "w.media_type",
            MediaDateSql.RelatedBookYearLookup("credit_related_book_year", "w.id", "ma.id"));
        var rows = conn.Query<PersonLibraryCreditRow>(new CommandDefinition(
            $"""
            WITH person_media_credits AS MATERIALIZED (
                SELECT unhex(value ->> 0) AS media_asset_id, unhex(value ->> 1) AS person_id, value ->> 2 AS role
                FROM json_each(@credits)
            ),
            effective_credit AS MATERIALIZED (
                SELECT direct_credit.media_asset_id,
                       direct_credit.person_id,
                       direct_credit.role,
                       'Direct' AS association_type,
                       NULL AS via_group_id,
                       NULL AS via_group_name,
                       NULL AS membership_start_date,
                       NULL AS membership_end_date
                FROM person_media_credits direct_credit
                WHERE direct_credit.person_id = @personId

                UNION ALL

                SELECT group_credit.media_asset_id,
                       membership.member_id AS person_id,
                       group_credit.role,
                       'ThroughGroup' AS association_type,
                       membership.group_id AS via_group_id,
                       group_person.name AS via_group_name,
                       membership.start_date AS membership_start_date,
                       membership.end_date AS membership_end_date
                FROM person_media_credits group_credit
                INNER JOIN person_group_members membership
                    ON membership.group_id = group_credit.person_id
                INNER JOIN persons group_person
                    ON group_person.id = membership.group_id
                WHERE membership.member_id = @personId
            ),
            {relatedBookYearCte}
            SELECT w.id                                   AS WorkId,
                   COALESCE(gp.id, p.id, w.id)             AS RootWorkId,
                   -- An episode whose own row has no Series still belongs to its show: take the Series from its season or show, so a
                   -- person page lists the show once and never each episode (spec: People presence counts distinct top-level works).
                   CASE WHEN LOWER(COALESCE(w.media_type, '')) LIKE '%tv%'
                        THEN COALESCE(w.collection_id, p.collection_id, gp.collection_id)
                        ELSE w.collection_id END           AS CollectionId,
                   w.media_type                           AS MediaType,
                   c.display_name                         AS CollectionTitle,
                   c.wikidata_qid                         AS CollectionQid,
                   COALESCE(
                       NULLIF(TRIM(w.wikidata_qid), ''),
                       (SELECT cvq.value
                        FROM canonical_values cvq
                        WHERE cvq.entity_id = ma.id AND cvq.key = 'wikidata_qid'
                        LIMIT 1),
                       (SELECT cvq.value
                        FROM canonical_values cvq
                        WHERE cvq.entity_id = w.id AND cvq.key = 'wikidata_qid'
                        LIMIT 1),
                       (SELECT ij.resolved_qid
                        FROM identity_jobs ij
                        WHERE ij.entity_id = ma.id
                          AND ij.resolved_qid IS NOT NULL
                          AND TRIM(ij.resolved_qid) <> ''
                        ORDER BY ij.updated_at DESC, ij.created_at DESC
                       LIMIT 1)
                   )                                      AS WorkQid,
                   COALESCE(
                       NULLIF(TRIM(COALESCE(gp.wikidata_qid, p.wikidata_qid, w.wikidata_qid)), ''),
                       (SELECT root_qid.value
                        FROM canonical_values root_qid
                        WHERE root_qid.entity_id = COALESCE(gp.id, p.id, w.id)
                          AND root_qid.key = 'wikidata_qid'
                        LIMIT 1)
                   )                                      AS RootWorkQid,
                   COALESCE(
                       MAX(CASE WHEN cv.key = 'title' THEN cv.value END),
                       (SELECT asset_title.value
                        FROM editions asset_edition
                        INNER JOIN media_assets title_asset
                            ON title_asset.edition_id = asset_edition.id
                        INNER JOIN canonical_values asset_title
                            ON asset_title.entity_id = title_asset.id
                           AND asset_title.key = 'title'
                        WHERE asset_edition.work_id = w.id
                        ORDER BY title_asset.id, asset_title.last_scored_at DESC
                        LIMIT 1),
                       c.display_name,
                       'Untitled'
                   )                                      AS Title,
                   (SELECT root_title.value
                    FROM canonical_values root_title
                    WHERE root_title.entity_id = COALESCE(gp.id, p.id, w.id)
                      AND root_title.key = 'title'
                    ORDER BY root_title.last_scored_at DESC
                    LIMIT 1)                              AS RootTitle,
                   {displayYearSql}                       AS Year,
                   primary_credit.role                    AS Role,
                   primary_credit.association_type        AS AssociationType,
                   primary_credit.via_group_id            AS ViaGroupId,
                   primary_credit.via_group_name          AS ViaGroupName,
                   primary_credit.membership_start_date   AS MembershipStartDate,
                   primary_credit.membership_end_date     AS MembershipEndDate,
                   (SELECT root_cover.id
                    FROM entity_assets root_cover
                    WHERE root_cover.entity_id = COALESCE(gp.id, p.id, w.id)
                      AND root_cover.entity_type = 'Work'
                      AND root_cover.asset_type = 'CoverArt'
                    ORDER BY root_cover.is_preferred DESC,
                             root_cover.is_user_override DESC,
                             root_cover.created_at DESC
                    LIMIT 1)                              AS RootCoverAssetId,
                   MIN(ma.id)                             AS FirstAssetId
            FROM effective_credit primary_credit
            INNER JOIN media_assets ma
                ON ma.id = primary_credit.media_asset_id
            INNER JOIN editions e
                ON e.id = ma.edition_id
            INNER JOIN works w
                ON w.id = e.work_id
            LEFT JOIN works p
                ON p.id = w.parent_work_id
            LEFT JOIN works gp
                ON gp.id = p.parent_work_id
            LEFT JOIN collections c
                ON c.id = CASE WHEN LOWER(COALESCE(w.media_type, '')) LIKE '%tv%'
                               THEN COALESCE(w.collection_id, p.collection_id, gp.collection_id)
                               ELSE w.collection_id END
            LEFT JOIN canonical_values cv
                ON cv.entity_id = w.id
               AND cv.key = 'title'
            WHERE primary_credit.person_id = @personId
              AND {WorkReadinessSql.ReadyWorkPredicate("w")}
              AND (primary_credit.role != 'Author' OR NOT EXISTS (
                  SELECT 1
                  FROM person_media_credits collective_credit
                  INNER JOIN persons collective_person ON collective_person.id = collective_credit.person_id
                  WHERE collective_credit.media_asset_id = primary_credit.media_asset_id
                    AND collective_credit.role = primary_credit.role
                    AND collective_person.is_pseudonym = 1
                    AND collective_credit.person_id != primary_credit.person_id
              ))
            GROUP BY w.id, COALESCE(gp.id, p.id, w.id), w.collection_id, w.media_type, w.wikidata_qid,
                     c.display_name, primary_credit.role, primary_credit.association_type,
                     primary_credit.via_group_id, primary_credit.via_group_name,
                     primary_credit.membership_start_date, primary_credit.membership_end_date
            ORDER BY Year DESC, Title, primary_credit.role, w.id;
            """,
            new { personId, credits }, snapshot, cancellationToken: ct)).AsList();
        return Task.FromResult(rows);
    }

    public static Task<List<PersonCreditCharacterRow>> QueryCharacterRowsAsync(
        IDbConnection conn, Guid personId, IReadOnlyCollection<string> workQids) => Task.FromResult<List<PersonCreditCharacterRow>>((conn.Query<PersonCreditCharacterRow>(
            """
            SELECT cpl.work_qid           AS WorkQid,
                   fe.id                  AS CharacterId,
                   fe.label               AS CharacterName,
                   fe.wikidata_qid        AS CharacterQid,
                   fe.image_url           AS CharacterImageUrl,
                   cp.id                  AS PortraitId,
                   cp.image_url           AS PortraitImageUrl,
                   cp.local_image_path    AS PortraitLocalImagePath,
                   cp.is_default          AS PortraitIsDefault
            FROM character_performer_links cpl
            INNER JOIN fictional_entities fe
                ON fe.id = cpl.fictional_entity_id
            LEFT JOIN character_portraits cp
                ON cp.fictional_entity_id = fe.id
               AND cp.person_id = @personId
            WHERE cpl.person_id = @personId
              AND cpl.work_qid IN @workQids
            ORDER BY cpl.work_qid, fe.label, cp.is_default DESC;
            """,
            new { personId, workQids })).ToList());
}
