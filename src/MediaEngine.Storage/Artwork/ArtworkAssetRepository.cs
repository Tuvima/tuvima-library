using System.Data;
using System.Text;
using Dapper;
using MediaEngine.Contracts.Artwork;

namespace MediaEngine.Storage.Artwork;

/// <summary>One image of the artwork library with how often it is linked and whether it is linked to the target.</summary>
public sealed class ArtworkLibraryAssetRow
{
    public Guid Id { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Aspect { get; init; }
    public string? SourceProvider { get; init; }
    public string? SourceUrl { get; init; }
    public bool AlreadyLinked { get; init; }
    public bool IsPreferredForTarget { get; init; }
    public int LinkCount { get; init; }
    public int PreferredLinkCount { get; init; }
    public string? CreatedAt { get; init; }
    public string? UpdatedAt { get; init; }
}

/// <summary>One item an image of the artwork library is used for or related to.</summary>
public sealed class ArtworkLibraryContextRow
{
    public Guid ArtworkAssetId { get; init; }
    public Guid EntityId { get; init; }
    public string EntityType { get; init; } = string.Empty;
    public string EntityLabel { get; init; } = string.Empty;
    public string? MediaType { get; init; }
    public string? Year { get; init; }
    public string? Role { get; init; }
    public string? Provider { get; init; }
    public string? CanonicalId { get; init; }
}

/// <summary>One picture linked to an item, with the facts of its image.</summary>
public sealed class ArtworkLibraryVariantRow
{
    public Guid LinkId { get; init; }
    public Guid ArtworkAssetId { get; init; }
    public string Role { get; init; } = string.Empty;
    public string? Context { get; init; }
    public string? SourceAssetType { get; init; }
    public bool IsPreferred { get; init; }
    public bool IsUserOverride { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? Aspect { get; init; }
    public string? SourceProvider { get; init; }
    public string? SourceUrl { get; init; }
    public string? OriginalPath { get; init; }
}

/// <summary>The stored files of one image.</summary>
public sealed class ArtworkLibraryPathRow
{
    public string? OriginalPath { get; init; }
    public string? SmallPath { get; init; }
    public string? MediumPath { get; init; }
    public string? LargePath { get; init; }
}

/// <summary>The original file of one image.</summary>
public sealed class ArtworkLibraryStoredPathRow
{
    public string? OriginalPath { get; init; }
}

/// <summary>A link as it was before it was removed.</summary>
public sealed class ArtworkLibraryRemovedLink
{
    public Guid ArtworkAssetId { get; init; }
    public Guid EntityId { get; init; }
    public string EntityType { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public bool IsPreferred { get; init; }
}

/// <summary>The picture chosen for a role: which image, in which context, as which kind of source picture.</summary>
public sealed class ArtworkLibraryChosen
{
    public Guid ArtworkAssetId { get; set; }

    public string? Context { get; set; }

    public string? SourceAssetType { get; set; }
}

/// <summary>The values the browse needs after the service has normalized the query: lists are trimmed, de-duplicated and expanded.</summary>
public sealed record ArtworkBrowseFilter(
    string? Search,
    string[] Roles,
    string[] Aspects,
    string[] MediaTypes,
    string[] Providers,
    string[] Years,
    string[] EntityTypes,
    string? TargetRole,
    string? TargetSourceAssetType,
    int Offset,
    int Limit);

/// <summary>One page of the artwork library with the number of images that match.</summary>
public sealed record ArtworkBrowsePage(int Total, List<ArtworkLibraryAssetRow> Assets, List<ArtworkLibraryContextRow> Contexts);

/// <summary>The values of a new image, as the service measured and stored them.</summary>
public sealed record NewArtworkAsset(
    Guid Id,
    string Hash,
    string OriginalPath,
    string? SmallPath,
    string? MediumPath,
    string? LargePath,
    int? Width,
    int? Height,
    string? Aspect,
    string? PrimaryHex,
    string? SecondaryHex,
    string? AccentHex,
    string SourceProvider,
    string? SourceUrl,
    string CreatedAt);

/// <summary>The values of one picture link, as the service normalized them.</summary>
public sealed record ArtworkLinkWrite(
    Guid LinkId,
    Guid EntityId,
    string EntityType,
    Guid AssetId,
    string Role,
    string Context,
    string? SourceAssetType,
    int Preferred,
    string Label,
    string? MediaType,
    string? Year,
    string Now);

/// <summary>
/// Blueprint for the artwork library: the browse with its filters, the pictures linked to an item, and the writes that store an image,
/// link it, choose it, clear the choice and remove the link. Every method takes the caller's connection, opens none and begins no
/// transaction; the writes take the transaction <c>ArtworkAssetService</c> opens through the write queue and run in the order the
/// service calls them. Which picture counts as chosen, how a role is named and which writes belong together is decided by the
/// service, never here.
/// </summary>
public static class ArtworkAssetRepository
{
    public static HashSet<Guid> HiddenLogos(IDbConnection connection) =>
        connection.Query<Guid>("SELECT entity_id FROM artwork_hidden_logos").ToHashSet();

    public static bool LogoHidden(IDbConnection connection, Guid id) =>
        connection.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM artwork_hidden_logos WHERE entity_id = @id)", new { id });

    public static void SetLogoVisible(IDbConnection connection, IDbTransaction transaction, Guid id, bool visible) =>
        connection.Execute(visible ? "DELETE FROM artwork_hidden_logos WHERE entity_id = @id"
            : "INSERT OR IGNORE INTO artwork_hidden_logos(entity_id) VALUES (@id)", new { id }, transaction);

    /// <summary>The images of the artwork library that match the query, one page, with their contexts and the number that match.</summary>
    public static ArtworkBrowsePage QueryBrowse(IDbConnection connection, ArtworkAssetQuery query, ArtworkBrowseFilter filter)
    {
        var search = filter.Search;
        var normalizedRoles = filter.Roles;
        var aspects = filter.Aspects;
        var mediaTypes = filter.MediaTypes;
        var providers = filter.Providers;
        var years = filter.Years;
        var entityTypes = filter.EntityTypes;
        var targetRole = filter.TargetRole;
        var targetSourceAssetType = filter.TargetSourceAssetType;
        var boundedOffset = filter.Offset;
        var boundedLimit = filter.Limit;

        var where = new StringBuilder("WHERE NULLIF(asset.original_path, '') IS NOT NULL");
        if (search is not null)
        {
            var direct = search.Length < 3
                ? "EXISTS (SELECT 1 FROM artwork_asset_context context WHERE context.artwork_asset_id = asset.id AND context.search_text LIKE @likeSearch COLLATE NOCASE)"
                : "asset.id IN (SELECT artwork_asset_id FROM artwork_asset_search WHERE artwork_asset_search MATCH @ftsSearch)";
            where.Append($" AND ({direct} OR {RelatedSearchPredicate})");
        }
        if (normalizedRoles.Length > 0)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM entity_artwork_links role_link WHERE role_link.artwork_asset_id = asset.id AND role_link.role IN @roles)");
        }
        if (aspects.Length > 0)
        {
            where.Append(" AND asset.aspect_class IN @aspects");
        }
        if (mediaTypes.Length > 0)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM artwork_asset_context media_context WHERE media_context.artwork_asset_id = asset.id AND LOWER(TRIM(media_context.media_type)) IN @mediaTypes)");
        }
        if (providers.Length > 0)
        {
            where.Append(" AND COALESCE(asset.source_provider, '') IN @providers");
        }
        if (years.Length > 0)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM artwork_asset_context year_context WHERE year_context.artwork_asset_id = asset.id AND year_context.year IN @years)");
        }
        if (entityTypes.Length > 0)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM artwork_asset_context entity_context WHERE entity_context.artwork_asset_id = asset.id AND LOWER(TRIM(entity_context.entity_type)) IN @entityTypes)");
        }
        if (query.RelatedEntityId.HasValue)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM artwork_asset_context related_context WHERE related_context.artwork_asset_id = asset.id AND related_context.entity_id = @relatedEntityId");
            if (!string.IsNullOrWhiteSpace(query.RelatedEntityType))
            {
                where.Append(" AND related_context.entity_type = @relatedEntityType");
            }
            where.Append(')');
        }
        if (query.MinimumWidth.HasValue)
        {
            where.Append(" AND COALESCE(asset.width_px, 0) >= @minimumWidth");
        }
        if (query.MinimumHeight.HasValue)
        {
            where.Append(" AND COALESCE(asset.height_px, 0) >= @minimumHeight");
        }

        if (query.TargetEntityId.HasValue)
        {
            var targetPredicate = "linked.entity_id = @targetEntityId AND (@targetEntityType IS NULL OR linked.entity_type = @targetEntityType) AND (@targetRole IS NULL OR linked.role = @targetRole) AND (@targetSourceAssetType IS NULL OR COALESCE(linked.source_asset_type, '') = @targetSourceAssetType)";
            if (query.Usage == ArtworkUsageFilter.Linked)
            {
                where.Append($" AND EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id AND {targetPredicate})");
            }
            else if (query.Usage == ArtworkUsageFilter.Selected)
            {
                where.Append($" AND EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id AND linked.is_preferred = 1 AND {targetPredicate})");
            }
            else if (query.Usage == ArtworkUsageFilter.Unlinked)
            {
                where.Append($" AND NOT EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id AND {targetPredicate})");
            }

            if (query.PickerScope is ArtworkPickerScope.Related)
            {
                where.Append(" AND (EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id AND linked.entity_id = @targetEntityId) OR EXISTS (SELECT 1 FROM artwork_asset_context target_context WHERE target_context.artwork_asset_id = asset.id AND target_context.entity_id = @targetEntityId))");
            }
        }
        else
        {
            if (query.Usage == ArtworkUsageFilter.Linked)
            {
                where.Append(" AND EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id)");
            }
            else if (query.Usage == ArtworkUsageFilter.Selected)
            {
                where.Append(" AND EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id AND linked.is_preferred = 1)");
            }
            else if (query.Usage == ArtworkUsageFilter.Unlinked)
            {
                where.Append(" AND NOT EXISTS (SELECT 1 FROM entity_artwork_links linked WHERE linked.artwork_asset_id = asset.id)");
            }
        }

        var baseOrderBy = query.Sort switch
        {
            ArtworkAssetSort.Resolution => "COALESCE(asset.width_px, 0) * COALESCE(asset.height_px, 0) DESC, asset.id",
            ArtworkAssetSort.Newest => "asset.created_at DESC, asset.id",
            ArtworkAssetSort.RecentlyUpdated => "COALESCE(asset.updated_at, asset.created_at) DESC, asset.id",
            _ when search is not null => $"""
                CASE
                    WHEN EXISTS (SELECT 1 FROM artwork_asset_context rank_context
                                 WHERE rank_context.artwork_asset_id=asset.id
                                   AND LOWER(rank_context.entity_label)=LOWER(@search)) THEN 0
                    WHEN EXISTS (SELECT 1 FROM artwork_asset_context rank_context
                                 WHERE rank_context.artwork_asset_id=asset.id
                                   AND rank_context.search_text LIKE @likeSearch COLLATE NOCASE) THEN 1
                    WHEN {CharacterSearchPredicate} THEN 2
                    WHEN {RelatedSearchPredicate} THEN 3
                    ELSE 4
                END, COALESCE(asset.updated_at, asset.created_at) DESC, asset.id
                """,
            _ => "COALESCE(asset.updated_at, asset.created_at) DESC, asset.id",
        };
        var orderBy = query.PickerScope == ArtworkPickerScope.Recommended && query.TargetEntityId.HasValue
            ? $"""
                CASE
                    WHEN EXISTS (SELECT 1 FROM entity_artwork_links recommendation_link
                                 WHERE recommendation_link.artwork_asset_id = asset.id
                                   AND recommendation_link.entity_id = @targetEntityId
                                   AND (@targetRole IS NULL OR recommendation_link.role = @targetRole)
                                   AND (@targetSourceAssetType IS NULL OR COALESCE(recommendation_link.source_asset_type, '') = @targetSourceAssetType)) THEN 0
                    WHEN EXISTS (SELECT 1 FROM artwork_asset_context recommendation_context
                                 WHERE recommendation_context.artwork_asset_id = asset.id
                                   AND recommendation_context.entity_id = @targetEntityId) THEN 1
                    WHEN @targetRole IS NOT NULL AND EXISTS (SELECT 1 FROM entity_artwork_links suitable_link
                                 WHERE suitable_link.artwork_asset_id = asset.id AND suitable_link.role = @targetRole) THEN 2
                    ELSE 3
                END, {baseOrderBy}
                """
            : baseOrderBy;

        var parameters = new DynamicParameters();
        parameters.Add("likeSearch", search is null ? null : $"%{search}%");
        parameters.Add("search", search);
        parameters.Add("ftsSearch", search is null || search.Length < 3 ? null : $"\"{search.Replace("\"", "\"\"")}\"");
        parameters.Add("roles", normalizedRoles);
        parameters.Add("aspects", aspects);
        parameters.Add("mediaTypes", mediaTypes);
        parameters.Add("providers", providers);
        parameters.Add("years", years);
        parameters.Add("entityTypes", entityTypes);
        parameters.Add("relatedEntityId", query.RelatedEntityId);
        parameters.Add("relatedEntityType", string.IsNullOrWhiteSpace(query.RelatedEntityType) ? null : query.RelatedEntityType.Trim());
        parameters.Add("minimumWidth", query.MinimumWidth);
        parameters.Add("minimumHeight", query.MinimumHeight);
        parameters.Add("targetEntityId", query.TargetEntityId);
        parameters.Add("targetEntityType", string.IsNullOrWhiteSpace(query.TargetEntityType) ? null : query.TargetEntityType.Trim());
        parameters.Add("targetRole", targetRole);
        parameters.Add("targetSourceAssetType", targetSourceAssetType);
        parameters.Add("offset", boundedOffset);
        parameters.Add("limit", boundedLimit);
        var total = connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM artwork_assets asset {where};", parameters);
        var assets = connection.Query<ArtworkLibraryAssetRow>($"""
            SELECT asset.id AS Id,
                   asset.width_px AS Width,
                   asset.height_px AS Height,
                   asset.aspect_class AS Aspect,
                   asset.source_provider AS SourceProvider,
                   asset.source_url AS SourceUrl,
                   asset.created_at AS CreatedAt,
                   asset.updated_at AS UpdatedAt,
                   (SELECT COUNT(*) FROM entity_artwork_links all_links WHERE all_links.artwork_asset_id = asset.id) AS LinkCount,
                   (SELECT COUNT(*) FROM entity_artwork_links preferred_links WHERE preferred_links.artwork_asset_id = asset.id AND preferred_links.is_preferred = 1) AS PreferredLinkCount,
                   CASE WHEN @targetEntityId IS NOT NULL AND EXISTS (
                       SELECT 1 FROM entity_artwork_links linked
                       WHERE linked.artwork_asset_id = asset.id AND linked.entity_id = @targetEntityId
                         AND (@targetEntityType IS NULL OR linked.entity_type = @targetEntityType)
                         AND (@targetRole IS NULL OR linked.role = @targetRole)
                         AND (@targetSourceAssetType IS NULL OR COALESCE(linked.source_asset_type, '') = @targetSourceAssetType))
                   THEN 1 ELSE 0 END AS AlreadyLinked,
                   CASE WHEN @targetEntityId IS NOT NULL AND EXISTS (
                       SELECT 1 FROM entity_artwork_links linked
                       WHERE linked.artwork_asset_id = asset.id AND linked.entity_id = @targetEntityId
                         AND linked.is_preferred = 1
                         AND (@targetEntityType IS NULL OR linked.entity_type = @targetEntityType)
                         AND (@targetRole IS NULL OR linked.role = @targetRole)
                         AND (@targetSourceAssetType IS NULL OR COALESCE(linked.source_asset_type, '') = @targetSourceAssetType))
                   THEN 1 ELSE 0 END AS IsPreferredForTarget
            FROM artwork_assets asset
            {where}
            ORDER BY {orderBy}
            LIMIT @limit OFFSET @offset;
            """, parameters).ToList();

        var contexts = assets.Count == 0
            ? new List<ArtworkLibraryContextRow>()
            : connection.Query<ArtworkLibraryContextRow>("""
                SELECT artwork_asset_id AS ArtworkAssetId,
                       entity_id AS EntityId,
                       entity_type AS EntityType,
                       entity_label AS EntityLabel,
                       media_type AS MediaType,
                       year AS Year,
                       role AS Role,
                       provider AS Provider,
                       canonical_id AS CanonicalId
                FROM artwork_asset_context
                WHERE artwork_asset_id IN @assetIds
                ORDER BY entity_label COLLATE NOCASE, role;
                """, new { assetIds = assets.Select(asset => GuidSql.ToBlob(asset.Id)).ToArray() }).ToList();

        return new ArtworkBrowsePage(total, assets, contexts);
    }

    /// <summary>The pictures linked to an item, each role's chosen one first.</summary>
    public static List<ArtworkLibraryVariantRow> QueryEntityVariants(IDbConnection connection, Guid entityId, string entityType)
    {
        return connection.Query<ArtworkLibraryVariantRow>("""
            SELECT link.id AS LinkId,
                   link.artwork_asset_id AS ArtworkAssetId,
                   link.role AS Role,
                   NULLIF(link.context, '') AS Context,
                   link.source_asset_type AS SourceAssetType,
                   link.is_preferred AS IsPreferred,
                   link.is_user_override AS IsUserOverride,
                   asset.width_px AS Width,
                   asset.height_px AS Height,
                   asset.aspect_class AS Aspect,
                   asset.source_provider AS SourceProvider,
                   asset.source_url AS SourceUrl,
                   asset.original_path AS OriginalPath
            FROM entity_artwork_links link
            JOIN artwork_assets asset ON asset.id = link.artwork_asset_id
            WHERE link.entity_id = @entityId AND link.entity_type = @entityType
            ORDER BY link.role, link.is_preferred DESC, link.sort_order, link.created_at;
            """, new { entityId, entityType }).ToList();
    }

    /// <summary>The ids of a work and its stored parents, the work first.</summary>
    public static List<Guid> QueryWorkAncestorIds(IDbConnection connection, Guid workId)
    {
        return connection.Query<Guid>("""
            WITH RECURSIVE ancestors(id, parent_work_id, depth) AS (
                SELECT id, parent_work_id, 0 FROM works WHERE id = @workId
                UNION ALL
                SELECT parent.id, parent.parent_work_id, ancestors.depth + 1
                FROM ancestors
                JOIN works parent ON parent.id = ancestors.parent_work_id
                WHERE ancestors.depth < 8
            )
            SELECT id FROM ancestors ORDER BY depth;
            """, new { workId }).ToList();
    }

    /// <summary>The image with this content hash, or null.</summary>
    public static ArtworkLibraryAssetRow? QueryAssetByHash(IDbConnection connection, string hash)
    {
        return connection.QuerySingleOrDefault<ArtworkLibraryAssetRow>("""
            SELECT id AS Id, width_px AS Width, height_px AS Height,
                   aspect_class AS Aspect, source_provider AS SourceProvider, source_url AS SourceUrl
            FROM artwork_assets WHERE content_hash = @hash LIMIT 1;
            """, new { hash });
    }

    /// <summary>Stores a new image and the cache row that keeps it from being purged.</summary>
    public static void InsertAsset(IDbConnection connection, IDbTransaction transaction, NewArtworkAsset asset)
    {
        connection.Execute("""
            INSERT INTO artwork_assets (
                id, content_hash, original_path, small_path, medium_path, large_path,
                width_px, height_px, aspect_class, primary_hex, secondary_hex, accent_hex,
                source_provider, source_url, created_at)
            VALUES (
                @id, @hash, @originalPath, @smallPath, @mediumPath, @largePath,
                @width, @height, @aspect, @primary, @secondary, @accent,
                @provider, @sourceUrl, @createdAt);
            INSERT OR IGNORE INTO image_cache(content_hash, file_path, source_url, downloaded_at, is_user_override)
            VALUES (@hash, @originalPath, @sourceUrl, @createdAt, 1);
            """, new
        {
            id = asset.Id,
            hash = asset.Hash,
            originalPath = asset.OriginalPath,
            smallPath = asset.SmallPath,
            mediumPath = asset.MediumPath,
            largePath = asset.LargePath,
            width = asset.Width,
            height = asset.Height,
            aspect = asset.Aspect,
            primary = asset.PrimaryHex,
            secondary = asset.SecondaryHex,
            accent = asset.AccentHex,
            provider = asset.SourceProvider,
            sourceUrl = asset.SourceUrl,
            createdAt = asset.CreatedAt,
        }, transaction);
    }

    /// <summary>Unchooses every picture of the item's role and context.</summary>
    public static void ClearPreferredLinks(
        IDbConnection connection, IDbTransaction transaction, Guid entityId, string entityType, string role, string context, string now)
    {
        connection.Execute("""
            UPDATE entity_artwork_links
            SET is_preferred = 0, updated_at = @now
            WHERE entity_id = @entityId AND entity_type = @entityType
              AND role = @role AND context = @context;
            """, new { entityId, entityType, role, context, now }, transaction);
    }

    /// <summary>Links the image to the item and records what the item is called in the library's search.</summary>
    public static void UpsertLink(IDbConnection connection, IDbTransaction transaction, ArtworkLinkWrite link)
    {
        var parameters = new DynamicParameters();
        parameters.Add("linkId", link.LinkId);
        parameters.Add("entityId", link.EntityId);
        parameters.Add("entityType", link.EntityType);
        parameters.Add("assetId", link.AssetId);
        parameters.Add("role", link.Role);
        parameters.Add("context", link.Context);
        parameters.Add("sourceAssetType", link.SourceAssetType);
        parameters.Add("preferred", link.Preferred);
        parameters.Add("label", link.Label);
        parameters.Add("mediaType", link.MediaType);
        parameters.Add("year", link.Year);
        parameters.Add("now", link.Now);
        connection.Execute("""
            INSERT INTO entity_artwork_links (
                id, entity_id, entity_type, artwork_asset_id, role, context,
                source_asset_type, is_preferred, is_user_override, created_at)
            VALUES (@linkId, @entityId, @entityType, @assetId, @role, @context, @sourceAssetType,
                    @preferred, 1, @now)
            ON CONFLICT(entity_id, entity_type, artwork_asset_id, role, context) DO UPDATE SET
                source_asset_type = COALESCE(excluded.source_asset_type, entity_artwork_links.source_asset_type),
                is_preferred = MAX(entity_artwork_links.is_preferred, excluded.is_preferred),
                is_user_override = 1,
                updated_at = excluded.created_at;

            INSERT INTO artwork_asset_context (
                artwork_asset_id, entity_id, entity_type, entity_label, media_type,
                year, role, provider, search_text, created_at)
            SELECT @assetId, @entityId, @entityType, @label, @mediaType,
                   @year, @role, source_provider,
                   trim(@label || ' ' || @entityType || ' ' || COALESCE(@mediaType, '') || ' ' ||
                        COALESCE(@year, '') || ' ' || @role || ' ' || COALESCE(source_provider, '')),
                   @now
            FROM artwork_assets WHERE id = @assetId
            ON CONFLICT(artwork_asset_id, entity_id, entity_type, role) DO UPDATE SET
                entity_label = excluded.entity_label,
                media_type = excluded.media_type,
                year = excluded.year,
                provider = excluded.provider,
                search_text = excluded.search_text,
                updated_at = excluded.created_at;
            """, parameters, transaction);
    }

    /// <summary>The id of the stored link for the item, image, role and context.</summary>
    public static Guid QueryLinkId(
        IDbConnection connection, IDbTransaction transaction, Guid entityId, string entityType, Guid assetId, string role, string context)
    {
        return connection.ExecuteScalar<Guid>("""
            SELECT id FROM entity_artwork_links
            WHERE entity_id=@entityId AND entity_type=@entityType AND artwork_asset_id=@assetId
              AND role=@role AND context=@context
            LIMIT 1;
            """, new { entityId, entityType, assetId, role, context }, transaction);
    }

    /// <summary>Whether the stored link is the chosen one.</summary>
    public static bool QueryLinkIsPreferred(IDbConnection connection, IDbTransaction transaction, Guid linkId)
    {
        return connection.ExecuteScalar<bool>(
            "SELECT is_preferred FROM entity_artwork_links WHERE id=@durableLinkId;", new { durableLinkId = linkId }, transaction);
    }

    /// <summary>Unchooses the older mirrored pictures of the item for the legacy asset type.</summary>
    public static void ClearPreferredMirrors(
        IDbConnection connection, IDbTransaction transaction, Guid entityId, string entityType, string legacyType, string now)
    {
        connection.Execute("""
            UPDATE entity_assets SET is_preferred=0, updated_at=@now
            WHERE entity_id=@entityId AND entity_type=@entityType AND asset_type=@legacyType;
            """, new { entityId, entityType, legacyType, now }, transaction);
    }

    /// <summary>Mirrors a chosen picture into the entity assets older surfaces read.</summary>
    public static void UpsertMirror(
        IDbConnection connection,
        IDbTransaction transaction,
        Guid linkId,
        Guid entityId,
        string entityType,
        string legacyType,
        Guid assetId,
        string context,
        int preferred,
        string now)
    {
        connection.Execute("""
            INSERT INTO entity_assets (
                id, entity_id, entity_type, asset_type, image_url,
                local_image_path, local_image_path_s, local_image_path_m, local_image_path_l,
                source_provider, width_px, height_px, aspect_class,
                primary_hex, secondary_hex, accent_hex, asset_class, storage_location, owner_scope,
                is_preferred, is_user_override, created_at)
            SELECT @linkId, @entityId, @entityType, @legacyType,
                   '/api/v1/display/artwork/assets/' || lower(hex(artwork.id)) || '/content',
                   artwork.original_path, artwork.small_path, artwork.medium_path, artwork.large_path,
                   artwork.source_provider, artwork.width_px, artwork.height_px, artwork.aspect_class,
                   artwork.primary_hex, artwork.secondary_hex, artwork.accent_hex,
                   'Artwork', 'Central', COALESCE(NULLIF(@context,''), @entityType),
                   @preferred, 1, @now
            FROM artwork_assets artwork WHERE artwork.id=@assetId
            ON CONFLICT(id) DO UPDATE SET
                asset_type=excluded.asset_type,
                local_image_path=excluded.local_image_path,
                local_image_path_t=NULL,
                local_image_path_s=excluded.local_image_path_s,
                local_image_path_m=excluded.local_image_path_m,
                local_image_path_l=excluded.local_image_path_l,
                is_preferred=MAX(entity_assets.is_preferred, excluded.is_preferred),
                is_user_override=1,
                updated_at=excluded.created_at;
            """, new
        {
            linkId,
            entityId,
            entityType,
            legacyType,
            assetId,
            context,
            preferred,
            now,
        }, transaction);
    }

    /// <summary>The original file of the image, or null.</summary>
    public static ArtworkLibraryStoredPathRow? QueryStoredOriginalPath(IDbConnection connection, IDbTransaction transaction, Guid assetId)
    {
        return connection.QuerySingleOrDefault<ArtworkLibraryStoredPathRow>("""
            SELECT original_path AS OriginalPath FROM artwork_assets WHERE id = @assetId;
            """, new { assetId }, transaction);
    }

    /// <summary>Stores the chosen picture on the collection under the role's columns.</summary>
    public static void SetCollectionArtwork(
        IDbConnection connection, IDbTransaction transaction, string role, string path, string mime, Guid entityId)
    {
        var update = role switch
        {
            "Background" => "UPDATE collections SET background_artwork_path=@path, background_artwork_mime_type=@mime WHERE id=@entityId;",
            "Logo" => "UPDATE collections SET logo_artwork_path=@path, logo_artwork_mime_type=@mime WHERE id=@entityId;",
            _ => "UPDATE collections SET cover_artwork_path=@path, cover_artwork_mime_type=@mime WHERE id=@entityId;",
        };
        connection.Execute(update, new { path, mime, entityId }, transaction);
    }

    /// <summary>Empties the collection's picture under the role's columns.</summary>
    public static void ClearCollectionArtwork(IDbConnection connection, IDbTransaction transaction, string role, Guid entityId)
    {
        var update = role switch
        {
            "Background" => "UPDATE collections SET background_artwork_path=NULL, background_artwork_mime_type=NULL WHERE id=@entityId;",
            "Logo" => "UPDATE collections SET logo_artwork_path=NULL, logo_artwork_mime_type=NULL WHERE id=@entityId;",
            _ => "UPDATE collections SET cover_artwork_path=NULL, cover_artwork_mime_type=NULL WHERE id=@entityId;",
        };
        connection.Execute(update, new { entityId }, transaction);
    }

    /// <summary>The link before it is removed, or null.</summary>
    public static ArtworkLibraryRemovedLink? QueryLink(IDbConnection connection, IDbTransaction transaction, Guid linkId)
    {
        return connection.QuerySingleOrDefault<ArtworkLibraryRemovedLink>("""
            SELECT artwork_asset_id AS ArtworkAssetId, entity_id AS EntityId, entity_type AS EntityType, role AS Role,
                   is_preferred AS IsPreferred
            FROM entity_artwork_links WHERE id = @linkId;
            """, new { linkId }, transaction);
    }

    /// <summary>Deletes the link.</summary>
    public static void DeleteLink(IDbConnection connection, IDbTransaction transaction, Guid linkId) =>
        connection.Execute("DELETE FROM entity_artwork_links WHERE id = @linkId;", new { linkId }, transaction);

    /// <summary>Deletes the mirrored picture the user chose.</summary>
    public static void DeleteUserMirror(IDbConnection connection, IDbTransaction transaction, Guid linkId) =>
        connection.Execute("DELETE FROM entity_assets WHERE id = @linkId AND is_user_override = 1;", new { linkId }, transaction);

    /// <summary>Deletes the search context of a removed link when no other link keeps it.</summary>
    public static void DeleteOrphanedContext(IDbConnection connection, IDbTransaction transaction, ArtworkLibraryRemovedLink removed)
    {
        connection.Execute("""
            DELETE FROM artwork_asset_context
             WHERE artwork_asset_id=@ArtworkAssetId AND entity_id=@EntityId
               AND entity_type=@EntityType AND role=@Role
               AND NOT EXISTS (
                   SELECT 1 FROM entity_artwork_links link
                    WHERE link.artwork_asset_id=@ArtworkAssetId AND link.entity_id=@EntityId
                      AND link.entity_type=@EntityType AND link.role=@Role);
            """, removed, transaction);
    }

    /// <summary>Unchooses the item's pictures for the role, on the mirrored assets and on the links.</summary>
    public static void ClearChosen(
        IDbConnection connection, IDbTransaction transaction, Guid entityId, string entityType, string role, string now)
    {
        connection.Execute("""
            UPDATE entity_assets SET is_preferred = 0, updated_at = @now
            WHERE is_preferred = 1 AND id IN (
                SELECT id FROM entity_artwork_links
                WHERE entity_id = @entityId AND entity_type = @entityType AND role = @role AND is_preferred = 1);
            UPDATE entity_artwork_links SET is_preferred = 0, updated_at = @now
            WHERE entity_id = @entityId AND entity_type = @entityType AND role = @role AND is_preferred = 1;
            """, new { entityId, entityType, role, now }, transaction);
    }

    /// <summary>Whether an image with this id is stored.</summary>
    public static bool AssetExists(IDbConnection connection, Guid assetId)
    {
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM artwork_assets WHERE id = @assetId);", new { assetId });
    }

    /// <summary>Whether the image is linked to the item, chosen or not.</summary>
    public static bool AssetBelongsToEntity(IDbConnection connection, Guid assetId, Guid entityId)
    {
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM entity_artwork_links WHERE entity_id = @entityId AND artwork_asset_id = @assetId);",
            new { entityId, assetId });
    }

    /// <summary>The kind of item the stored links of this id belong to, or null.</summary>
    public static string? QueryLinkedEntityType(IDbConnection connection, Guid entityId)
    {
        return connection.QuerySingleOrDefault<string?>(
            "SELECT entity_type FROM entity_artwork_links WHERE entity_id = @entityId LIMIT 1;", new { entityId });
    }

    /// <summary>The picture chosen for a role of an item, or null.</summary>
    public static ArtworkLibraryChosen? QueryChosen(IDbConnection connection, string entityType, Guid entityId, string role)
    {
        return connection.QueryFirstOrDefault<ArtworkLibraryChosen>("""
            SELECT artwork_asset_id AS ArtworkAssetId, NULLIF(context, '') AS Context, source_asset_type AS SourceAssetType
            FROM entity_artwork_links
            WHERE entity_id = @entityId AND entity_type = @entityType AND role = @role AND is_preferred = 1
            ORDER BY updated_at DESC, created_at DESC
            LIMIT 1;
            """, new { entityId, entityType, role });
    }

    /// <summary>The context an existing link of this image for the item and role carries, or null.</summary>
    public static string? QueryLinkContext(IDbConnection connection, string entityType, Guid entityId, string role, Guid assetId)
    {
        return connection.QueryFirstOrDefault<string?>("""
            SELECT NULLIF(context, '') FROM entity_artwork_links
            WHERE entity_id = @entityId AND entity_type = @entityType AND role = @role AND artwork_asset_id = @assetId
            LIMIT 1;
            """, new { entityId, entityType, role, assetId });
    }

    /// <summary>The stored files of the image, or null.</summary>
    public static ArtworkLibraryPathRow? QueryContentPaths(IDbConnection connection, Guid assetId)
    {
        return connection.QuerySingleOrDefault<ArtworkLibraryPathRow>("""
            SELECT original_path AS OriginalPath, small_path AS SmallPath,
                   medium_path AS MediumPath, large_path AS LargePath
            FROM artwork_assets WHERE id = @assetId;
            """, new { assetId });
    }

    private const string CharacterSearchPredicate = """
        EXISTS (
            SELECT 1 FROM artwork_asset_context relation_context
            JOIN character_performer_links portrayal
              ON relation_context.entity_type='Person' AND portrayal.person_id=relation_context.entity_id
            JOIN fictional_entities character ON character.id=portrayal.fictional_entity_id
            LEFT JOIN fictional_entity_user_overrides character_user ON character_user.entity_id=character.id
            WHERE relation_context.artwork_asset_id=asset.id
              AND COALESCE(NULLIF(character_user.label,''), character.label) LIKE @likeSearch COLLATE NOCASE)
        """;

    private const string RelatedSearchPredicate = """
        EXISTS (
            SELECT 1 FROM artwork_asset_context relation_context
            WHERE relation_context.artwork_asset_id=asset.id AND (
                (relation_context.entity_type='Person' AND EXISTS (
                    SELECT 1 FROM primary_person_media_credits credit
                    JOIN media_assets media ON media.id=credit.media_asset_id
                    JOIN editions edition ON edition.id=media.edition_id
                    JOIN canonical_values title ON title.entity_id=edition.work_id AND title.key='title'
                    WHERE credit.person_id=relation_context.entity_id
                      AND title.value LIKE @likeSearch COLLATE NOCASE))
                OR (relation_context.entity_type='Work' AND EXISTS (
                    SELECT 1 FROM editions edition
                    JOIN media_assets media ON media.edition_id=edition.id
                    JOIN primary_person_media_credits credit ON credit.media_asset_id=media.id
                    WHERE edition.work_id=relation_context.entity_id
                      AND credit.person_name LIKE @likeSearch COLLATE NOCASE))
                OR (relation_context.entity_type='Person' AND EXISTS (
                    SELECT 1 FROM character_performer_links portrayal
                    JOIN fictional_entities character ON character.id=portrayal.fictional_entity_id
                    LEFT JOIN fictional_entity_user_overrides character_user ON character_user.entity_id=character.id
                    WHERE portrayal.person_id=relation_context.entity_id
                      AND COALESCE(NULLIF(character_user.label,''), character.label) LIKE @likeSearch COLLATE NOCASE))
            ))
        """;
}
