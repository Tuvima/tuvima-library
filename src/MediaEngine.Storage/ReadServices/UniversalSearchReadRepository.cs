using System.Data;
using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>A person the search matched.</summary>
public sealed class PersonSearchRow
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Biography { get; init; }
    public string? Occupation { get; init; }
    public string? DateOfBirth { get; init; }
    public string? LocalHeadshotPath { get; init; }
    public string? Roles { get; init; }
    public string? MatchedCharacters { get; init; }
}

/// <summary>A collection the search matched.</summary>
public sealed class UniversalSearchCollectionRow
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? CollectionType { get; init; }
    public string? Description { get; init; }
    public string? CoverArtworkPath { get; init; }
    public string? WikidataQid { get; init; }
    // A root Universe this profile may open (the same access rule as the Universe page).
    public int IsRoot { get; init; }
    public int ItemCount { get; init; }
}

/// <summary>A Work that belongs to a collection.</summary>
public sealed class UniversalSearchCollectionMemberRow
{
    public Guid CollectionId { get; init; }
    public Guid WorkId { get; init; }
}

/// <summary>Reads the people and collections the universal search matches.</summary>
public sealed class UniversalSearchReadRepository(IDatabaseConnection db)
{
    /// <summary>The characters whose name (or the name the user gave) contains the text.</summary>
    public static List<Guid> FindCharacterIdsMatching(IDbConnection conn, string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // A character the profile has not reached neither matches the search nor is named beside an actor ("Plays ...").
        return (conn.Query<Guid>(new CommandDefinition(
            """
            SELECT entity.id
              FROM fictional_entities entity
              LEFT JOIN fictional_entity_user_overrides user ON user.entity_id=entity.id
             WHERE COALESCE(NULLIF(user.label, ''), entity.label) LIKE @Like COLLATE NOCASE;
            """,
            new { Like = $"%{query}%" },
            cancellationToken: ct))).ToList();
    }

    /// <summary>The people the text matches (by name or by a character they play) who are credited on a file the caller may see.</summary>
    public static List<PersonSearchRow> SearchPeople(
        IDbConnection conn,
        string query,
        int limit,
        IReadOnlyCollection<Guid> allowedAssetIds,
        IReadOnlyCollection<Guid> hiddenCharacterIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Credits are worked out only for the files that could credit the people the text matches (never for the whole
        // library), and the files the caller may see arrive as one JSON list, not one value per file.
        var candidateAssetsCte = PersonCreditSql.CandidateAssetsCte(
            "people_candidate_assets",
            "SELECT id, name, wikidata_qid FROM matched_people",
            "pc_");
        var scopedCreditsCte = PersonCreditSql.ScopedCreditsCte(
            "people_credit_rows",
            "SELECT asset_id FROM people_candidate_assets",
            "pr_");
        return (conn.Query<PersonSearchRow>(new CommandDefinition(
            $"""
            WITH matched_people AS MATERIALIZED (
                SELECT p.id, p.name, p.wikidata_qid
                FROM persons p
                WHERE p.name LIKE @Like COLLATE NOCASE
                   OR EXISTS (
                       SELECT 1
                         FROM character_performer_links portrayal
                         INNER JOIN fictional_entities entity ON entity.id=portrayal.fictional_entity_id AND entity.id NOT IN @HiddenCharacterIds
                         LEFT JOIN fictional_entity_user_overrides user ON user.entity_id=entity.id
                        WHERE portrayal.person_id=p.id
                          AND COALESCE(NULLIF(user.label, ''), entity.label) LIKE @Like COLLATE NOCASE)
            ),
            {candidateAssetsCte},
            {scopedCreditsCte},
            allowed_assets AS MATERIALIZED (
                SELECT unhex(value) AS asset_id FROM json_each(@AllowedAssetIds)
            ),
            allowed_people_credits AS MATERIALIZED (
                SELECT DISTINCT credit.person_id
                FROM people_credit_rows credit
                WHERE credit.person_id IN (SELECT id FROM matched_people)
                  AND credit.media_asset_id IN (SELECT asset_id FROM allowed_assets)
            )
            SELECT p.id AS Id,
                   p.name AS Name,
                   p.biography AS Biography,
                   p.occupation AS Occupation,
                   p.date_of_birth AS DateOfBirth,
                   p.local_headshot_path AS LocalHeadshotPath,
                   GROUP_CONCAT(DISTINCT pr.role) AS Roles,
                   (SELECT GROUP_CONCAT(DISTINCT COALESCE(NULLIF(user.label, ''), entity.label))
                      FROM character_performer_links portrayal
                      INNER JOIN fictional_entities entity ON entity.id=portrayal.fictional_entity_id AND entity.id NOT IN @HiddenCharacterIds
                      LEFT JOIN fictional_entity_user_overrides user ON user.entity_id=entity.id
                     WHERE portrayal.person_id=p.id
                       AND COALESCE(NULLIF(user.label, ''), entity.label) LIKE @Like COLLATE NOCASE) AS MatchedCharacters
            FROM persons p
            LEFT JOIN person_roles pr ON pr.person_id = p.id
            WHERE p.id IN (SELECT person_id FROM allowed_people_credits)
            GROUP BY p.id, p.name, p.biography, p.occupation, p.date_of_birth, p.local_headshot_path
            ORDER BY CASE WHEN lower(p.name) = lower(@Query) THEN 0
                          WHEN lower(p.name) LIKE lower(@Prefix) THEN 1
                          WHEN EXISTS (
                              SELECT 1
                                FROM character_performer_links portrayal
                                INNER JOIN fictional_entities entity ON entity.id=portrayal.fictional_entity_id AND entity.id NOT IN @HiddenCharacterIds
                                LEFT JOIN fictional_entity_user_overrides user ON user.entity_id=entity.id
                               WHERE portrayal.person_id=p.id
                                 AND lower(COALESCE(NULLIF(user.label, ''), entity.label))=lower(@Query)) THEN 2
                          WHEN EXISTS (
                              SELECT 1
                                FROM character_performer_links portrayal
                                INNER JOIN fictional_entities entity ON entity.id=portrayal.fictional_entity_id AND entity.id NOT IN @HiddenCharacterIds
                                LEFT JOIN fictional_entity_user_overrides user ON user.entity_id=entity.id
                               WHERE portrayal.person_id=p.id
                                 AND lower(COALESCE(NULLIF(user.label, ''), entity.label)) LIKE lower(@Prefix)) THEN 3
                          ELSE 4 END,
                     p.name COLLATE NOCASE
            LIMIT @Limit
            """,
            new
            {
                Query = query,
                Prefix = $"{query}%",
                Like = $"%{query}%",
                Limit = limit,
                AllowedAssetIds = GuidSql.ToJsonHexArray(allowedAssetIds),
                HiddenCharacterIds = hiddenCharacterIds.Count > 0
                    ? hiddenCharacterIds.Select(GuidSql.ToBlob).ToArray()
                    : [GuidSql.ToBlob(Guid.Empty)],
            },
            cancellationToken: ct))).AsList();
    }

    /// <summary>The collections the text matches that the profile may open and that hold a Work the caller may see.</summary>
    public Task<List<UniversalSearchCollectionRow>> SearchCollectionsAsync(
        string query,
        int limit,
        IReadOnlyCollection<Guid> allowedWorkIds,
        Guid? profileId,
        CancellationToken ct,
        IReadOnlyDictionary<Guid, CollectionPresentationRepository.Choice>? choices = null)
    {
        ct.ThrowIfCancellationRequested();
        // The works the caller may see arrive as one JSON list, so a library of any size stays under SQLite's value limit.
        var workIds = GuidSql.ToJsonHexArray(allowedWorkIds);
        using var conn = db.CreateConnection();
        return Task.FromResult<List<UniversalSearchCollectionRow>>((conn.Query<UniversalSearchCollectionRow>(new CommandDefinition(
            """
            -- readiness: searches only the works the Ready-gated display projection returned for the caller
            WITH allowed_works AS MATERIALIZED (
                SELECT unhex(value) AS work_id FROM json_each(@AllowedWorkIds)
            )
            SELECT c.id AS Id,
                   COALESCE(json_extract(pref.value, '$.DisplayName'), c.display_name, title.value, 'Untitled collection') AS Name,
                   c.collection_type AS CollectionType,
                   c.description AS Description,
                   c.cover_artwork_path AS CoverArtworkPath,
                   c.wikidata_qid AS WikidataQid,
                   CASE WHEN c.parent_collection_id IS NULL
                         AND (SELECT (x.owner_kind = 'Library' OR x.audience = 'Everyone'
                            OR (lower(x.scope) = 'user' AND @ProfileId IS NOT NULL
                                AND (x.profile_id = @ProfileId
                                     OR (x.audience = 'SelectedProfiles'
                                         AND EXISTS (SELECT 1 FROM collection_profile_audience pa
                                                     WHERE pa.collection_id = x.id AND pa.profile_id = @ProfileId))))) FROM collections x WHERE x.id = c.id) THEN 1 ELSE 0 END AS IsRoot,
                   COUNT(DISTINCT CASE WHEN member.id IN (SELECT work_id FROM allowed_works) THEN member.id END) AS ItemCount
            FROM collections c
            LEFT JOIN json_each(@Choices) pref ON unhex(pref.key) = c.id
            LEFT JOIN canonical_values title ON title.entity_id = c.id AND title.key = 'title'
            LEFT JOIN collection_items ci ON ci.collection_id = c.id
            -- A Universe holds its works through the Series below it, so the works of its enabled, accessible Series count as its
            -- members (the same Series the Universe page lists).
            LEFT JOIN works member ON member.id=ci.work_id OR member.collection_id=c.id
                OR (c.collection_type = 'Universe'
                    AND member.collection_id IN (
                        SELECT child.id
                        FROM collections child
                        WHERE child.parent_collection_id = c.id
                          AND child.is_enabled = 1
                          AND (child.owner_kind = 'Library' OR child.audience = 'Everyone'
                            OR (lower(child.scope) = 'user' AND @ProfileId IS NOT NULL
                                AND (child.profile_id = @ProfileId
                                     OR (child.audience = 'SelectedProfiles'
                                         AND EXISTS (SELECT 1 FROM collection_profile_audience pa
                                                     WHERE pa.collection_id = child.id AND pa.profile_id = @ProfileId)))))))
            WHERE c.is_enabled = 1 AND COALESCE(json_extract(pref.value, '$.Hidden'), 0) = 0
              -- Who may see the collection at all (the same rule as CollectionAccessPolicy.CanAccess): holding a work the caller
              -- may see is not enough, or another person's private playlist would turn up in their search.
              AND (c.owner_kind = 'Library' OR c.audience = 'Everyone'
                   OR (lower(c.scope) = 'user' AND @ProfileId IS NOT NULL
                       AND (c.profile_id = @ProfileId
                            OR (c.audience = 'SelectedProfiles'
                                AND EXISTS (SELECT 1 FROM collection_profile_audience pa
                                            WHERE pa.collection_id = c.id AND pa.profile_id = @ProfileId)))))
              AND (json_extract(pref.value, '$.DisplayName') LIKE @Like COLLATE NOCASE
                   OR COALESCE(c.display_name, title.value, '') LIKE @Like COLLATE NOCASE
                   OR COALESCE(c.description, '') LIKE @Like COLLATE NOCASE)
              AND (
                  member.id IN (SELECT work_id FROM allowed_works)
                  OR (c.profile_id=@ProfileId AND lower(c.collection_type) LIKE '%playlist%'))
            GROUP BY c.id, c.display_name, title.value, c.collection_type, c.description, c.cover_artwork_path,
                     c.wikidata_qid, c.parent_collection_id
            ORDER BY CASE WHEN lower(COALESCE(c.display_name, title.value, '')) = lower(@Query) THEN 0
                          WHEN lower(COALESCE(c.display_name, title.value, '')) LIKE lower(@Prefix) THEN 1
                          ELSE 2 END,
                     ItemCount DESC,
                     Name COLLATE NOCASE
            LIMIT @Limit
            """,
            new
            {
                Choices = System.Text.Json.JsonSerializer.Serialize(choices?.ToDictionary(pair => pair.Key.ToString("N"), pair => pair.Value) ?? []),
                Query = query,
                Prefix = $"{query}%",
                Like = $"%{query}%",
                Limit = limit,
                AllowedWorkIds = workIds,
                ProfileId = profileId.HasValue ? GuidSql.ToBlob(profileId.Value) : null,
            },
            cancellationToken: ct))).AsList());
    }

    /// <summary>Every Work of each collection, in collection order.</summary>
    public Task<List<UniversalSearchCollectionMemberRow>> ReadCollectionMembersAsync(
        IReadOnlyCollection<Guid> collectionIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var members = conn.Query<UniversalSearchCollectionMemberRow>(new CommandDefinition(
            """
            -- readiness: searches only the works the Ready-gated display projection returned for the caller
            SELECT membership.collection_id AS CollectionId, membership.work_id AS WorkId
            FROM (
                SELECT ci.collection_id AS collection_id, ci.work_id AS work_id, ci.sort_order AS sort_order
                FROM collection_items ci
                WHERE ci.collection_id IN @CollectionIds
                UNION ALL
                SELECT w.collection_id AS collection_id, w.id AS work_id, 2147483647 AS sort_order
                FROM works w
                WHERE w.collection_id IN @CollectionIds
            ) membership
            ORDER BY membership.collection_id, membership.sort_order, membership.work_id
            """,
            new { CollectionIds = collectionIds.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct));
        return Task.FromResult<List<UniversalSearchCollectionMemberRow>>(members.ToList());
    }
}
