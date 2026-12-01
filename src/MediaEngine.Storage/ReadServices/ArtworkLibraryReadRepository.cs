using System.Globalization;
using Dapper;

namespace MediaEngine.Storage.ReadServices;

public sealed class ArtworkLibraryRow
{
    public Guid EntityId { get; init; }
    public string EntityType { get; init; } = string.Empty;
    public string DisplayTitle { get; init; } = string.Empty;
    public string? MediaType { get; init; }
    public string? Year { get; init; }
    public string? Subtitle { get; init; }
    public Guid? PreferredAssetId { get; init; }
    public string? PrimaryAssetType { get; init; }
    public string? AssetTypesCsv { get; init; }
    public int VariantCount { get; init; }
    public int OwnedWorkCount { get; init; }
    public bool UsesLegacyPersonImage { get; init; }
    public string? LocalHeadshotPath { get; init; }
    public string? RemoteHeadshotUrl { get; init; }
    public bool HasCanonicalPrimary { get; init; }
}

internal sealed class ManagedAssetRow
{
    public Guid EntityId { get; init; }
    public Guid? PreferredCoverId { get; init; }
    public string? AssetTypesCsv { get; init; }
    public int VariantCount { get; init; }
}

internal sealed class CollectionArtworkRow
{
    public Guid EntityId { get; init; }
    public Guid? PreferredCoverId { get; init; }
    public bool HasCover { get; init; }
    public bool HasBackground { get; init; }
    public bool HasLogo { get; init; }
}

public sealed class UniverseArtworkRow
{
    public Guid EntityId { get; init; }
    public string DisplayTitle { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? CoverPath { get; init; }
    public string? BackgroundPath { get; init; }
    public string? LogoPath { get; init; }
    public string? CanonicalId { get; init; }
    public Guid? PreferredAssetId { get; init; }
    public int OwnedWorkCount { get; init; }
}

public sealed class UniverseEntityArtworkRow
{
    public Guid EntityId { get; init; }
    public string DisplayTitle { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string EntitySubType { get; init; } = string.Empty;
    public string? CanonicalId { get; init; }
    public string? LegacyImageUrl { get; init; }
    public Guid? PreferredAssetId { get; init; }
    public int VariantCount { get; init; }
    public string? RolesCsv { get; init; }
}

public sealed record ManagedAssetSummary(Guid? PreferredCoverId, int VariantCount, IReadOnlyList<string> AssetTypes);
public sealed record CollectionArtworkSummary(
    Guid? PreferredCoverId,
    bool HasCover,
    bool HasBackground,
    bool HasLogo,
    int VariantCount,
    IReadOnlyList<string> AssetTypes);

/// <summary>
/// The reads behind the artwork library: the Works and people with artwork, Universes and their characters, and the artwork each
/// structural group holds. Each method runs on the connection the caller opened.
/// </summary>
public static class ArtworkLibraryReadRepository
{
    /// <summary>The Works and people with their artwork counts, narrowed by kind and artwork type.</summary>
    public static List<ArtworkLibraryRow> ReadBaseRows(
        System.Data.IDbConnection connection, string? entityKind, string? artworkType, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<ArtworkLibraryRow>(new CommandDefinition(BaseSql, new
        {
            EntityKind = entityKind,
            ArtworkType = artworkType,
        }, cancellationToken: ct)).AsList();
    }

    /// <summary>The Universes (optionally narrowed by a name search) with the artwork each holds.</summary>
    public static List<UniverseArtworkRow> ReadUniverseRows(
        System.Data.IDbConnection connection, string? search, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<UniverseArtworkRow>(new CommandDefinition($"""
            SELECT collection.id AS EntityId,
                   collection.display_name AS DisplayTitle,
                   collection.description AS Description,
                   collection.cover_artwork_path AS CoverPath,
                   collection.background_artwork_path AS BackgroundPath,
                   collection.logo_artwork_path AS LogoPath,
                   collection.wikidata_qid AS CanonicalId,
                   (SELECT link.artwork_asset_id
                      FROM entity_artwork_links link
                     WHERE link.entity_id=collection.id AND link.entity_type='Collection'
                       AND link.role='Primary'
                     ORDER BY link.is_preferred DESC, link.sort_order, link.created_at LIMIT 1) AS PreferredAssetId,
                   COUNT(DISTINCT item.work_id) AS OwnedWorkCount
            FROM collections collection
            LEFT JOIN collection_items item ON item.collection_id = collection.id
                                           AND {VaultSql.NotVaultEntity("item.work_id")}
            WHERE collection.collection_type = 'Universe'
              AND (@Search IS NULL OR collection.display_name LIKE '%' || @Search || '%' COLLATE NOCASE)
            GROUP BY collection.id, collection.display_name, collection.description,
                     collection.cover_artwork_path, collection.background_artwork_path, collection.logo_artwork_path;
            """, new { Search = search }, cancellationToken: ct)).ToList();
    }

    /// <summary>The Wikidata id of a Universe, or null when the id is not a Universe.</summary>
    public static string? ReadUniverseQid(System.Data.IDbConnection connection, Guid collectionId) =>
        connection.ExecuteScalar<string?>(
            "SELECT wikidata_qid FROM collections WHERE id=@collectionId AND collection_type='Universe' LIMIT 1;",
            new { collectionId });

    /// <summary>The characters, places and organisations of a Universe, with the artwork each holds.</summary>
    public static List<UniverseEntityArtworkRow> ReadUniverseEntityRows(
        System.Data.IDbConnection connection, string universeQid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.Query<UniverseEntityArtworkRow>(new CommandDefinition("""
            SELECT entity.id AS EntityId,
                   entity.label AS DisplayTitle,
                   entity.description AS Description,
                   entity.entity_sub_type AS EntitySubType,
                   entity.wikidata_qid AS CanonicalId,
                   entity.image_url AS LegacyImageUrl,
                   (SELECT link.artwork_asset_id
                      FROM entity_artwork_links link
                     WHERE link.entity_id=entity.id AND link.entity_type='FictionalEntity'
                       AND link.role IN ('Portrait','Primary')
                     ORDER BY link.is_preferred DESC, link.sort_order, link.created_at LIMIT 1) AS PreferredAssetId,
                   (SELECT COUNT(*) FROM entity_artwork_links link
                     WHERE link.entity_id=entity.id AND link.entity_type='FictionalEntity') AS VariantCount,
                   (SELECT group_concat(DISTINCT link.role) FROM entity_artwork_links link
                     WHERE link.entity_id=entity.id AND link.entity_type='FictionalEntity') AS RolesCsv
              FROM fictional_entities entity
             WHERE entity.fictional_universe_qid=@universeQid
             ORDER BY CASE entity.entity_sub_type
                        WHEN 'Character' THEN 0 WHEN 'Location' THEN 1 WHEN 'Organization' THEN 2
                        WHEN 'Event' THEN 3 ELSE 4 END,
                      entity.label COLLATE NOCASE;
            """, new { universeQid }, cancellationToken: ct)).ToList();
    }

    public static Dictionary<Guid, ManagedAssetSummary> LoadManagedAssets(
        System.Data.IDbConnection connection,
        IReadOnlyCollection<Guid> entityIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (entityIds.Count == 0)
        {
            return [];
        }

        return connection.Query<ManagedAssetRow>(new CommandDefinition(
                """
                SELECT entity_id AS EntityId,
                       (SELECT preferred.id FROM entity_assets preferred
                         WHERE preferred.entity_id = entity_assets.entity_id
                           AND preferred.entity_type = 'Work'
                           AND preferred.asset_type = 'CoverArt'
                         ORDER BY preferred.is_preferred DESC,
                                  COALESCE(preferred.updated_at, preferred.created_at) DESC LIMIT 1) AS PreferredCoverId,
                       GROUP_CONCAT(DISTINCT asset_type) AS AssetTypesCsv,
                       COUNT(*) AS VariantCount
                  FROM entity_assets
                 WHERE entity_type = 'Work' AND entity_id IN @EntityIds
                 GROUP BY entity_id;
                """,
                new { EntityIds = entityIds.Select(GuidSql.ToBlob).ToArray() },
                cancellationToken: ct))
            .ToDictionary(
                row => row.EntityId,
                row => new ManagedAssetSummary(row.PreferredCoverId, row.VariantCount, Split(row.AssetTypesCsv)));
    }

    public static Dictionary<Guid, CollectionArtworkSummary> LoadCollectionArtwork(
        System.Data.IDbConnection connection,
        IReadOnlyCollection<Guid> collectionIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (collectionIds.Count == 0)
        {
            return [];
        }

        return connection.Query<CollectionArtworkRow>(new CommandDefinition(
                """
                SELECT id AS EntityId,
                       (SELECT link.artwork_asset_id
                          FROM entity_artwork_links link
                         WHERE link.entity_id=collections.id AND link.entity_type='Collection'
                           AND link.role='Primary'
                         ORDER BY link.is_preferred DESC, link.sort_order, link.created_at LIMIT 1) AS PreferredCoverId,
                       CASE WHEN NULLIF(trim(cover_artwork_path), '') IS NOT NULL THEN 1 ELSE 0 END AS HasCover,
                       CASE WHEN NULLIF(trim(background_artwork_path), '') IS NOT NULL THEN 1 ELSE 0 END AS HasBackground,
                       CASE WHEN NULLIF(trim(logo_artwork_path), '') IS NOT NULL THEN 1 ELSE 0 END AS HasLogo
                  FROM collections
                 WHERE id IN @EntityIds;
                """,
                new { EntityIds = collectionIds.Select(GuidSql.ToBlob).ToArray() },
                cancellationToken: ct))
            .ToDictionary(
                row => row.EntityId,
                row => new CollectionArtworkSummary(
                    row.PreferredCoverId,
                    row.HasCover,
                    row.HasBackground,
                    row.HasLogo,
                    (row.HasCover ? 1 : 0) + (row.HasBackground ? 1 : 0) + (row.HasLogo ? 1 : 0),
                    new[]
                    {
                        row.HasCover ? "CoverArt" : null,
                        row.HasBackground ? "Background" : null,
                        row.HasLogo ? "Logo" : null,
                    }.Where(value => value is not null).Cast<string>().ToList()));
    }

    public static IReadOnlySet<Guid> LoadCharacterPerformerMatches(
        System.Data.IDbConnection connection,
        string? search,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(search))
        {
            return new HashSet<Guid>();
        }

        return connection.Query<Guid>(new CommandDefinition(
                """
                SELECT DISTINCT link.person_id
                  FROM character_performer_links link
                  INNER JOIN fictional_entities entity ON entity.id=link.fictional_entity_id
                  LEFT JOIN fictional_entity_user_overrides user ON user.entity_id=entity.id
                 WHERE COALESCE(NULLIF(user.label, ''), entity.label) LIKE '%' || @Search || '%' COLLATE NOCASE;
                """,
                new { Search = search },
                cancellationToken: ct))
            .ToHashSet();
    }

    private static IReadOnlyList<string> Split(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToList();

    private static readonly string BaseSql = $"""
        WITH work_items AS (
            SELECT
                w.id AS EntityId,
                'Work' AS EntityType,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('title','episode_title','issue_title','album','show_name','series','book_title')
                     ORDER BY CASE key WHEN 'title' THEN 0 WHEN 'episode_title' THEN 1 WHEN 'issue_title' THEN 2 ELSE 3 END LIMIT 1),
                    NULLIF(w.parent_key, ''),
                    'Untitled') AS DisplayTitle,
                w.media_type AS MediaType,
                (SELECT value FROM canonical_values WHERE entity_id = w.id AND key IN ('year','release_year','publication_year')
                 ORDER BY CASE key WHEN 'year' THEN 0 ELSE 1 END LIMIT 1) AS Year,
                NULL AS Subtitle,
                (SELECT preferred.id
                   FROM entity_assets preferred
                  WHERE preferred.entity_id = w.id AND preferred.entity_type = 'Work'
                    AND (@ArtworkType IS NULL OR preferred.asset_type = @ArtworkType)
                  ORDER BY preferred.is_preferred DESC,
                           CASE preferred.asset_type WHEN 'CoverArt' THEN 0 WHEN 'Background' THEN 1 WHEN 'Logo' THEN 2 ELSE 3 END,
                           COALESCE(preferred.updated_at, preferred.created_at) DESC LIMIT 1) AS PreferredAssetId,
                COALESCE(
                    (SELECT preferred.asset_type FROM entity_assets preferred
                      WHERE preferred.entity_id = w.id AND preferred.entity_type = 'Work'
                        AND (@ArtworkType IS NULL OR preferred.asset_type = @ArtworkType)
                      ORDER BY preferred.is_preferred DESC,
                               CASE preferred.asset_type WHEN 'CoverArt' THEN 0 WHEN 'Background' THEN 1 WHEN 'Logo' THEN 2 ELSE 3 END,
                               COALESCE(preferred.updated_at, preferred.created_at) DESC LIMIT 1),
                    CASE WHEN (@ArtworkType IS NULL OR @ArtworkType = 'CoverArt')
                              AND EXISTS (SELECT 1 FROM canonical_values cv WHERE cv.entity_id = w.id
                                          AND cv.key IN ('cover_url','cover','poster_url','poster','square_url','square')
                                          AND NULLIF(trim(cv.value), '') IS NOT NULL)
                         THEN 'CoverArt' END) AS PrimaryAssetType,
                GROUP_CONCAT(DISTINCT ea.asset_type) AS AssetTypesCsv,
                COUNT(ea.id) AS VariantCount,
                1 AS OwnedWorkCount,
                0 AS UsesLegacyPersonImage,
                NULL AS LocalHeadshotPath,
                NULL AS RemoteHeadshotUrl,
                CASE WHEN EXISTS (SELECT 1 FROM canonical_values cv WHERE cv.entity_id = w.id
                                  AND cv.key IN ('cover_url','cover','poster_url','poster','square_url','square')
                                  AND NULLIF(trim(cv.value), '') IS NOT NULL)
                     THEN 1 ELSE 0 END AS HasCanonicalPrimary
            FROM works w
            LEFT JOIN entity_assets ea ON ea.entity_id = w.id AND ea.entity_type = 'Work'
                                      AND (@ArtworkType IS NULL OR ea.asset_type = @ArtworkType)
            WHERE w.ownership = 'Owned' AND w.is_catalog_only = 0 AND w.work_kind != 'parent'
              AND {VaultSql.NotVaultEntity("w.id")}
              AND (@EntityKind IS NULL OR @EntityKind = 'media')
            GROUP BY w.id, w.media_type, w.parent_key
            HAVING @ArtworkType IS NULL OR COUNT(ea.id) > 0 OR PrimaryAssetType IS NOT NULL
        ),
        person_items AS (
            SELECT
                p.id AS EntityId,
                'Person' AS EntityType,
                p.name AS DisplayTitle,
                NULL AS MediaType,
                NULL AS Year,
                (SELECT GROUP_CONCAT(role, ', ') FROM (SELECT role FROM person_roles WHERE person_id = p.id ORDER BY role)) AS Subtitle,
                (SELECT preferred.id FROM entity_assets preferred
                  WHERE preferred.entity_id = p.id AND preferred.entity_type = 'Person'
                    AND (@ArtworkType IS NULL OR preferred.asset_type = @ArtworkType)
                  ORDER BY preferred.is_preferred DESC,
                           CASE preferred.asset_type WHEN 'Headshot' THEN 0 WHEN 'Background' THEN 1 WHEN 'Logo' THEN 2 ELSE 3 END,
                           COALESCE(preferred.updated_at, preferred.created_at) DESC LIMIT 1) AS PreferredAssetId,
                COALESCE(
                    (SELECT preferred.asset_type FROM entity_assets preferred
                      WHERE preferred.entity_id = p.id AND preferred.entity_type = 'Person'
                        AND (@ArtworkType IS NULL OR preferred.asset_type = @ArtworkType)
                      ORDER BY preferred.is_preferred DESC, COALESCE(preferred.updated_at, preferred.created_at) DESC LIMIT 1),
                    CASE WHEN (@ArtworkType IS NULL OR @ArtworkType = 'Headshot')
                                   AND (NULLIF(p.local_headshot_path, '') IS NOT NULL OR NULLIF(p.headshot_url, '') IS NOT NULL)
                         THEN 'Headshot' END) AS PrimaryAssetType,
                CASE WHEN COUNT(ea.id) > 0 THEN GROUP_CONCAT(DISTINCT ea.asset_type)
                     WHEN (@ArtworkType IS NULL OR @ArtworkType = 'Headshot')
                          AND (NULLIF(p.local_headshot_path, '') IS NOT NULL OR NULLIF(p.headshot_url, '') IS NOT NULL)
                     THEN 'Headshot' END AS AssetTypesCsv,
                COUNT(ea.id) AS VariantCount,
                (SELECT COUNT(DISTINCT editions.work_id)
                   FROM primary_person_media_credits links
                   INNER JOIN media_assets assets ON assets.id = links.media_asset_id
                   INNER JOIN editions ON editions.id = assets.edition_id
                  WHERE links.person_id = p.id
                    AND assets.status = 'Normal'
                    AND assets.is_orphaned = 0
                    AND {VaultSql.NotVaultAsset("assets.id")}) AS OwnedWorkCount,
                CASE WHEN COUNT(ea.id) = 0 AND (@ArtworkType IS NULL OR @ArtworkType = 'Headshot')
                           AND (NULLIF(p.local_headshot_path, '') IS NOT NULL OR NULLIF(p.headshot_url, '') IS NOT NULL)
                     THEN 1 ELSE 0 END AS UsesLegacyPersonImage,
                p.local_headshot_path AS LocalHeadshotPath,
                p.headshot_url AS RemoteHeadshotUrl,
                0 AS HasCanonicalPrimary
            FROM persons p
            LEFT JOIN entity_assets ea ON ea.entity_id = p.id AND ea.entity_type = 'Person'
                                      AND (@ArtworkType IS NULL OR ea.asset_type = @ArtworkType)
            WHERE (@EntityKind IS NULL OR @EntityKind = 'person')
              AND (@ArtworkType IS NULL OR @ArtworkType = 'Headshot' OR ea.id IS NOT NULL)
              AND EXISTS (
                    SELECT 1
                      FROM primary_person_media_credits primary_credit
                      INNER JOIN media_assets owned_asset ON owned_asset.id = primary_credit.media_asset_id
                     WHERE primary_credit.person_id = p.id
                       AND owned_asset.status = 'Normal'
                       AND owned_asset.is_orphaned = 0
                       AND {VaultSql.NotVaultAsset("owned_asset.id")})
            GROUP BY p.id, p.name, p.local_headshot_path, p.headshot_url
        )
        SELECT * FROM work_items
        UNION ALL
        SELECT * FROM person_items;
        """;
}
