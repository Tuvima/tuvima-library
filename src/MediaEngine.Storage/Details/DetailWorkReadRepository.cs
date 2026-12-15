using System.Data;
using Dapper;
using MediaEngine.Domain;

namespace MediaEngine.Storage.Details;

public sealed record SeasonLinkValue(Guid AssetId, string Key, string Value);

public sealed record CanonicalPair(string Key, string Value);

/// <summary>Read blueprints for the detail pages.</summary>
public static class DetailWorkReadRepository
{
    /// <summary>The stored display overrides of one Work (a JSON text), or null.</summary>
    public static Task<string?> FindWorkDisplayOverridesAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(conn.ExecuteScalar<string?>(new CommandDefinition(
            "-- readiness: detail page of one item opened by id\nSELECT display_overrides_json FROM works WHERE id = @workId LIMIT 1;",
            new { workId },
            cancellationToken: ct)));
    }

    public static Task<IEnumerable<SeasonLinkValue>> QuerySeasonLinkValuesAsync(
        IDbConnection conn, IEnumerable<Guid> visibleAssetIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(conn.Query<SeasonLinkValue>(new CommandDefinition("""
            SELECT entity_id AS AssetId, key AS Key, value AS Value FROM canonical_values
            WHERE entity_id IN (SELECT unhex(value) FROM json_each(@ids))
              AND (key GLOB '*_season_id' OR key GLOB '*_season_links_*')
            """, new { ids = GuidSql.ToJsonHexArray(visibleAssetIds.ToArray()) }, cancellationToken: ct)));
    }

    public static Guid? FindDescriptionProvider(
        IDbConnection connection, Guid owner, string key, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<Guid?>(new CommandDefinition(
            "SELECT winning_provider_id FROM canonical_values WHERE entity_id = @owner AND key = @key AND value = @text;",
            new { owner = GuidSql.ToBlob(owner), key, text }, cancellationToken: ct));
    }

    // TV series IDs live on the parent. The episode ID and the borrowed show text
    // must belong to the same provider and file, even for multi-edition episodes.
    public static Guid? FindEpisodeSynopsisProvider(
        IDbConnection connection, Guid show, Guid episode, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return connection.QuerySingleOrDefault<Guid?>(new CommandDefinition(
            """
            -- readiness: validate the selected owned episode and its show by id for detail attribution
            WITH candidate AS (
                SELECT cv.entity_id, cv.value, cv.winning_provider_id
                FROM canonical_values cv
                WHERE cv.key = @key AND (cv.entity_id = @episode OR cv.entity_id IN (
                    SELECT ma.id FROM editions e JOIN media_assets ma ON ma.edition_id = e.id
                    WHERE e.work_id = @episode AND ma.status = 'Normal'))
                ORDER BY cv.entity_id = @episode DESC, cv.entity_id
                LIMIT 1
            )
            SELECT c.winning_provider_id FROM candidate c
            JOIN works w ON w.id = @episode
            JOIN works parent ON parent.id = w.parent_work_id
            JOIN canonical_values series ON series.entity_id = @show
            JOIN canonical_values item ON item.entity_id = c.entity_id
            WHERE (parent.id = @show OR parent.parent_work_id = @show)
              AND c.value = @text AND item.winning_provider_id = c.winning_provider_id
              AND CAST(series.value AS INTEGER) > 0 AND CAST(item.value AS INTEGER) > 0
              AND ((c.winning_provider_id = @tvdb AND series.key = @tvSeries AND item.key = @tvEpisode)
                OR (c.winning_provider_id = @tmdb AND series.key = @tmSeries AND item.key = @tmEpisode));
            """,
            new
            {
                show = GuidSql.ToBlob(show),
                episode = GuidSql.ToBlob(episode),
                text,
                key = MetadataFieldConstants.ShowDescription,
                tvdb = WellKnownProviders.Tvdb,
                tvSeries = BridgeIdKeys.TvdbId,
                tvEpisode = BridgeIdKeys.TvdbEpisodeId,
                tmdb = WellKnownProviders.Tmdb,
                tmSeries = BridgeIdKeys.TmdbId,
                tmEpisode = BridgeIdKeys.TmdbEpisodeId,
            }, cancellationToken: ct));
    }

    /// <summary>Every single-valued canonical value of one record.</summary>
    public static Task<IEnumerable<CanonicalPair>> QueryCanonicalPairsAsync(IDbConnection conn, byte[] entityIdBlob, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<CanonicalPair>>(conn.Query<CanonicalPair>(new CommandDefinition(
            "SELECT key AS Key, value AS Value FROM canonical_values WHERE entity_id = @entityId ORDER BY key;",
            new { entityId = entityIdBlob },
            cancellationToken: ct)));
    }

    /// <summary>Every multi-valued canonical value of one record.</summary>
    public static Task<IEnumerable<CanonicalPair>> QueryCanonicalArrayPairsAsync(IDbConnection conn, byte[] entityIdBlob, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<CanonicalPair>>(conn.Query<CanonicalPair>(new CommandDefinition(
            "SELECT key AS Key, value AS Value FROM canonical_value_arrays WHERE entity_id = @entityId ORDER BY key, ordinal;",
            new { entityId = entityIdBlob },
            cancellationToken: ct)));
    }

    /// <summary>The usable files of one Work (only the authorized ones when a list is given).</summary>
    public static Task<IEnumerable<Guid>> QueryWorkAssetIdsAsync(IDbConnection conn, Guid workId, IReadOnlyList<Guid>? authorizedAssetIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<Guid>>(conn.Query<Guid>(new CommandDefinition(
            """
            SELECT ma.id
            FROM media_assets ma
            INNER JOIN editions e ON e.id = ma.edition_id
            WHERE e.work_id = @workId
              AND ma.status = 'Normal'
              AND (@filterAssets=0 OR ma.id IN (SELECT unhex(value) FROM json_each(@authorizedAssetIds)))
            ORDER BY ma.id;
            """,
            new
            {
                workId = GuidSql.ToBlob(workId),
                filterAssets = authorizedAssetIds is null ? 0 : 1,
                authorizedAssetIds = GuidSql.ToJsonHexArray(authorizedAssetIds ?? []),
            },
            cancellationToken: ct)));
    }

    /// <summary>The subtitle the first Edition of a Work carries, or null.</summary>
    public static Task<string?> FindEditionSubtitleAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(conn.ExecuteScalar<string?>(new CommandDefinition(
            """
            SELECT NULLIF(CAST(cv.value AS TEXT), '')
            FROM editions e
            INNER JOIN canonical_values cv ON cv.entity_id = e.id
            WHERE e.work_id = @workId AND cv.key = @subtitle
            ORDER BY e.id
            LIMIT 1;
            """,
            new { workId = GuidSql.ToBlob(workId), subtitle = MetadataFieldConstants.Subtitle },
            cancellationToken: ct)));
    }

    /// <summary>The claims that carry a length or genre for one record, best claim first.</summary>
    public static Task<IEnumerable<CanonicalPair>> QueryTechnicalClaimPairsAsync(IDbConnection conn, Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<CanonicalPair>>(conn.Query<CanonicalPair>(new CommandDefinition(
            """
            SELECT claim_key AS Key, claim_value AS Value
            FROM metadata_claims
            WHERE entity_id = @entityId
              AND claim_key IN ('duration_sec', 'duration_seconds', 'genre')
              AND NULLIF(CAST(claim_value AS TEXT), '') IS NOT NULL
            ORDER BY confidence DESC, claimed_at DESC, rowid;
            """,
            new { entityId = GuidSql.ToBlob(entityId) },
            cancellationToken: ct)));
    }

    /// <summary>The covers, backgrounds and banners of a Work's first file (with the top Work above as fallback), or null.</summary>
    public static Task<dynamic?> FindWorkArtworkFallbackRowAsync(IDbConnection conn, Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<dynamic?>(conn.QueryFirstOrDefault<dynamic>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            WITH ranked_assets AS (
                SELECT
                    w.id AS WorkId,
                    COALESCE(gp.id, p.id, w.id) AS RootWorkId,
                    ma.id AS AssetId,
                    ROW_NUMBER() OVER (
                        PARTITION BY w.id
                        ORDER BY CASE WHEN mc.claimed_at IS NULL THEN 1 ELSE 0 END, mc.claimed_at ASC, ma.id
                    ) AS AssetRank
                FROM works w
                INNER JOIN editions e ON e.work_id = w.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                LEFT JOIN metadata_claims mc ON mc.entity_id = ma.id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                WHERE w.id = @workId
            )
            SELECT
                AssetId,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = AssetId AND key IN ('cover_url', 'cover', 'poster_url', 'poster') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 WHEN 'poster_url' THEN 2 ELSE 3 END LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key IN ('cover_url', 'cover', 'poster_url', 'poster') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 WHEN 'poster_url' THEN 2 ELSE 3 END LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key IN ('cover_url', 'cover', 'poster_url', 'poster') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 WHEN 'poster_url' THEN 2 ELSE 3 END LIMIT 1)) AS CoverUrl,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = AssetId AND key IN ('square_url', 'square') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key IN ('square_url', 'square') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key IN ('square_url', 'square') LIMIT 1)) AS SquareUrl,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = AssetId AND key IN ('episode_still_url', 'episode_still', 'still_url', 'still') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key IN ('episode_still_url', 'episode_still', 'still_url', 'still') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = AssetId AND key IN ('background_url', 'background') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key IN ('background_url', 'background') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key IN ('background_url', 'background') LIMIT 1)) AS BackgroundUrl,
                COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = AssetId AND key IN ('banner_url', 'banner') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key IN ('banner_url', 'banner') LIMIT 1),
                    (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key IN ('banner_url', 'banner') LIMIT 1)) AS BannerUrl,
                COALESCE((SELECT value FROM canonical_values WHERE entity_id = AssetId AND key = 'cover_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key = 'cover_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key = 'cover_state' LIMIT 1)) AS CoverState,
                COALESCE((SELECT value FROM canonical_values WHERE entity_id = AssetId AND key = 'square_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key = 'square_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key = 'square_state' LIMIT 1)) AS SquareState,
                COALESCE((SELECT value FROM canonical_values WHERE entity_id = AssetId AND key = 'background_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key = 'background_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key = 'background_state' LIMIT 1)) AS BackgroundState,
                COALESCE((SELECT value FROM canonical_values WHERE entity_id = AssetId AND key = 'banner_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = WorkId AND key = 'banner_state' LIMIT 1),
                         (SELECT value FROM canonical_values WHERE entity_id = RootWorkId AND key = 'banner_state' LIMIT 1)) AS BannerState
            FROM ranked_assets
            WHERE AssetRank = 1
            LIMIT 1;
            """,
            new { workId },
            cancellationToken: ct)));
    }

    /// <summary>The items a profile saved.</summary>
    public static Task<IEnumerable<Guid>> QueryFavoriteWorkIdsAsync(IDbConnection conn, Guid profileId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<Guid>>(conn.Query<Guid>(new CommandDefinition(
            """
            SELECT entity_id
            FROM profile_saved_items
            WHERE profile_id = @ProfileId;
            """,
            new { ProfileId = GuidSql.ToBlob(profileId) },
            cancellationToken: ct)));
    }

    /// <summary>The newest Wikipedia address stored for a person, or null.</summary>
    public static Task<string?> FindPersonWikipediaUrlAsync(IDbConnection conn, Guid personId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(conn.QueryFirstOrDefault<string?>(new CommandDefinition(
            """
            SELECT value
            FROM canonical_values
            WHERE entity_id = @personId
              AND key = 'wikipedia_url'
              AND value IS NOT NULL
              AND TRIM(value) <> ''
            ORDER BY last_scored_at DESC
            LIMIT 1;
            """,
            new { personId },
            cancellationToken: ct)));
    }

    /// <summary>The newest short description stored for a person, or null.</summary>
    public static Task<string?> FindPersonShortDescriptionAsync(IDbConnection conn, Guid personId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(conn.QueryFirstOrDefault<string?>(new CommandDefinition(
            """
            SELECT value
            FROM canonical_values
            WHERE entity_id = @personId
              AND key = 'short_description'
              AND value IS NOT NULL
              AND TRIM(value) <> ''
            ORDER BY last_scored_at DESC
            LIMIT 1;
            """,
            new { personId },
            cancellationToken: ct)));
    }

    /// <summary>The short description Wikidata gave an item (by its QID), or null.</summary>
    public static Task<string?> FindQidDescriptionAsync(IDbConnection conn, string qid, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<string?>(conn.QueryFirstOrDefault<string?>(new CommandDefinition(
            """
            SELECT description
            FROM qid_labels
            WHERE qid = @qid
              AND description IS NOT NULL
              AND TRIM(description) <> ''
            LIMIT 1;
            """,
            new { qid },
            cancellationToken: ct)));
    }

    /// <summary>The Works (among the given ids) that were added without a match.</summary>
    public static Task<IEnumerable<Guid>> QueryUnmatchedWorkIdsAsync(IDbConnection conn, byte[][] ids, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<Guid>>(conn.Query<Guid>(new CommandDefinition(
                """
                -- readiness: marks the titles a page already shows, looked up by id
                SELECT id FROM works WHERE placement_unmatched = 1 AND id IN @ids;
                """,
                new { ids },
                cancellationToken: ct)));
    }

    /// <summary>The files (among the given ids) whose Edition was added without a match.</summary>
    public static Task<IEnumerable<Guid>> QueryUnmatchedAssetIdsAsync(IDbConnection conn, byte[][] ids, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IEnumerable<Guid>>(conn.Query<Guid>(new CommandDefinition(
                """
                SELECT ma.id FROM media_assets ma
                JOIN editions e ON e.id = ma.edition_id
                WHERE e.placement_unmatched = 1 AND ma.id IN @ids;
                """,
                new { ids },
                cancellationToken: ct)));
    }

    /// <summary>The top Work above a Work (the Work itself when nothing is above it).</summary>
    public static Task<Guid?> FindTopWorkIdAsync(IDbConnection conn, Guid episodeWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<Guid?>(conn.QueryFirstOrDefault<Guid?>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            WITH RECURSIVE ancestors(id, parent_work_id, depth) AS (
                SELECT id, parent_work_id, 0
                FROM works
                WHERE id = @episodeWorkId
                UNION ALL
                SELECT parent.id, parent.parent_work_id, child.depth + 1
                FROM works parent
                INNER JOIN ancestors child ON parent.id = child.parent_work_id
                WHERE child.depth < 32
            )
            SELECT id
            FROM ancestors
            ORDER BY depth DESC
            LIMIT 1;
            """,
            new { episodeWorkId = GuidSql.ToBlob(episodeWorkId) },
            cancellationToken: ct)));
    }

    /// <summary>The show a season Work sits under, or null.</summary>
    public static Task<Guid?> FindTvSeasonShowIdAsync(IDbConnection conn, Guid seasonId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<Guid?>(conn.QueryFirstOrDefault<Guid?>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT season.parent_work_id
            FROM works season
            WHERE season.id = @seasonId
              AND season.media_type IN ('TV', 'Videos')
              AND season.work_kind = 'parent'
              AND season.parent_work_id IS NOT NULL
              AND COALESCE(season.is_catalog_only, 0) = 0
            LIMIT 1;
            """,
            new { seasonId = GuidSql.ToBlob(seasonId) },
            cancellationToken: ct)));
    }

    /// <summary>The stored display overrides of one person (a JSON text), or null.</summary>
    public static string? FindPersonDisplayOverrides(IDbConnection conn, Guid personId)
    {
        return conn.QueryFirstOrDefault<string?>(
                "SELECT display_overrides_json FROM persons WHERE id = @personId LIMIT 1;",
                new { personId });
    }

    /// <summary>A Universe (a collection of the Universe kind) dressed as a detail row, or null.</summary>
    public static Task<dynamic?> FindUniverseRowAsync(IDbConnection conn, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<dynamic?>(conn.QueryFirstOrDefault<dynamic>(new CommandDefinition(
            """
            SELECT id AS Id,
                   display_name AS DisplayName,
                   collection_type AS CollectionType,
                   wikidata_qid AS WikidataQid,
                   (SELECT value FROM canonical_values WHERE entity_id = collections.id AND key IN ('description', 'overview') LIMIT 1) AS Description,
                   (SELECT value FROM canonical_values WHERE entity_id = collections.id AND key = 'tagline' LIMIT 1) AS Tagline,
                   (SELECT value FROM canonical_values WHERE entity_id = collections.id AND key IN ('background_url', 'background', 'hero_url', 'hero') LIMIT 1) AS BackgroundUrl,
                   (SELECT value FROM canonical_values WHERE entity_id = collections.id AND key IN ('banner_url', 'banner', 'hero_url', 'hero') LIMIT 1) AS BannerUrl,
                   (SELECT value FROM canonical_values WHERE entity_id = collections.id AND key IN ('cover_url', 'cover') ORDER BY CASE key WHEN 'cover_url' THEN 0 ELSE 1 END LIMIT 1) AS CoverUrl,
                   (SELECT value FROM canonical_values WHERE entity_id = collections.id AND key IN ('logo_url', 'logo') LIMIT 1) AS LogoUrl,
                   NULL AS HeroBrandLabel,
                   NULL AS HeroBrandImageUrl
            FROM collections
            WHERE id = @id
            LIMIT 1;
            """,
            new { id = GuidSql.ToBlob(id) },
            cancellationToken: ct)));
    }

    /// <summary>Whether the id is a Videos series folder (a parent Work with children and no parent), which opens as a show.</summary>
    public static Task<long> IsVideoSeriesFolderAsync(IDbConnection conn, Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<long>(conn.ExecuteScalar<long>(new CommandDefinition(
            """
            -- readiness: detail page of one item opened by id
            SELECT EXISTS (
                SELECT 1 FROM works w
                WHERE w.id = @id
                  AND w.work_kind = 'parent'
                  AND w.parent_work_id IS NULL
                  AND LOWER(w.media_type) = 'videos'
                  AND EXISTS (SELECT 1 FROM works child WHERE child.parent_work_id = w.id));
            """,
            new { id = GuidSql.ToBlob(id) },
            cancellationToken: ct)));
    }
}
