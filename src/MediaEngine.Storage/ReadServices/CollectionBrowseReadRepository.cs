using System.Data;
using Dapper;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Storage.ReadServices;

/// <summary>One group of a system view (a show, album, artist, series and so on) with the facts its tile shows.</summary>
public sealed class CollectionSystemViewGroupReadModel
{
    public string GroupName { get; init; } = string.Empty;
    public Guid? SeriesShelfId { get; init; }
    public int WorkCount { get; init; }
    public int DistinctTitleCount { get; init; }
    public int AlbumCount { get; init; }
    public Guid? FirstAssetId { get; init; }
    public Guid? RootWorkId { get; init; }
    public Guid? RootCoverAssetId { get; init; }
    public string? DisplayTitleOverride { get; init; }
    public string? DescriptionOverride { get; init; }
    public Guid? RootBackgroundAssetId { get; init; }
    public Guid? RootLogoAssetId { get; init; }

    /// <summary>The picture the person chose for the Series itself (its cover, background, logo), stored under the Series collection; null when none was chosen.</summary>
    public Guid? SeriesCoverArtworkId { get; init; }
    public Guid? SeriesBackgroundArtworkId { get; init; }
    public Guid? SeriesLogoArtworkId { get; init; }
    public string? Creator { get; init; }
    public string? Network { get; init; }
    public string? Year { get; init; }
    public int? EarliestYear { get; init; }
    public int? LatestYear { get; init; }
    public string? Description { get; init; }
    public string? Tagline { get; init; }
    public string? CoverAspectClass { get; init; }
    public string? SquareAspectClass { get; init; }
    public string? BackgroundAspectClass { get; init; }
    public string? BannerAspectClass { get; init; }
    public long? CoverWidthPx { get; init; }
    public long? CoverHeightPx { get; init; }
    public long? SquareWidthPx { get; init; }
    public long? SquareHeightPx { get; init; }
    public long? BackgroundWidthPx { get; init; }
    public long? BackgroundHeightPx { get; init; }
    public long? BannerWidthPx { get; init; }
    public long? BannerHeightPx { get; init; }
    public long? SeasonCount { get; init; }

    /// <summary>
    /// Normalised album artist of a Music album group (empty for every other group), so same-named albums by
    /// different artists stay separate groups.
    /// </summary>
    public string AlbumArtistKey { get; init; } = string.Empty;
}

/// <summary>One preview picture of a system-view group.</summary>
public sealed class CollectionSystemViewPreviewReadModel
{
    public string GroupName { get; init; } = string.Empty;
    public Guid? SeriesShelfId { get; init; }
    public string AlbumArtistKey { get; init; } = string.Empty;
    public Guid? ArtworkId { get; init; }
    public Guid WorkId { get; init; }
    public Guid RootWorkId { get; init; }
    public Guid? AssetId { get; init; }
    public string? Title { get; init; }
    public string? Position { get; init; }
}

/// <summary>
/// The reads behind collection browsing: the library's Works, the groups of a system view and their previews, the values the rule editor
/// offers, and the lookups the Dashboard makes by id. Where the caller owns the shape of the answer (a read model the data store module
/// cannot see), the method takes the row type as a type argument and Dapper fills it by column name.
/// </summary>
public sealed class CollectionBrowseReadRepository(IDatabaseConnection db)
{
    /// <summary>The Works that have a file the library can show (outside staging and Vault libraries).</summary>
    public Task<HashSet<Guid>> ReadLibraryWorkIdsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var libraryWorkIds = new HashSet<Guid>();
        using (var conn = db.CreateConnection())
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"""
                    SELECT DISTINCT woa.work_id
                    FROM work_owned_assets woa
                    INNER JOIN media_assets ma ON ma.id = woa.asset_id
                    INNER JOIN works w ON w.id = woa.work_id
                    WHERE ma.file_path_root NOT LIKE '%/.data/staging/%'
                      AND ma.file_path_root NOT LIKE '%\.data\staging\%'
                      AND {WorkReadinessSql.ReadyWorkPredicate("w")}
                      AND {VaultSql.NotVaultEntity("w.id")}
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    libraryWorkIds.Add(GuidSql.FromDb(reader.GetValue(0)));
                }
            }
        }

        return Task.FromResult<HashSet<Guid>>(libraryWorkIds);
    }

    /// <summary>The top Work above a Work (or the Work itself), or null for an unknown or Vault Work.</summary>
    public Task<Guid?> GetRootWorkIdAsync(Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var value = conn.ExecuteScalar<object?>(new CommandDefinition(
            $"""
            -- readiness: root of one work, looked up by id
            SELECT COALESCE(gp.id, p.id, w.id)
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.id = @WorkId
              AND {VaultSql.NotVaultEntity("w.id")}
            LIMIT 1
            """,
            new { WorkId = workId },
            cancellationToken: ct));
        return Task.FromResult<Guid?>(GuidSql.FromDbNullable(value));
    }

    /// <summary>The first file of a Work or of the Works beneath it.</summary>
    public Task<Guid?> GetRepresentativeAssetIdAsync(Guid workId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var value = conn.ExecuteScalar<object?>(new CommandDefinition(
            $"""
            -- readiness: representative file of one work, looked up by id
            SELECT MIN(ma.id)
            FROM works w
            LEFT JOIN works child ON child.parent_work_id = w.id
            LEFT JOIN works grandchild ON grandchild.parent_work_id = child.id
            INNER JOIN work_owned_assets woa ON woa.work_id IN (w.id, child.id, grandchild.id)
            INNER JOIN media_assets ma ON ma.id = woa.asset_id
            WHERE w.id = @WorkId
              AND {VaultSql.NotVaultAsset("ma.id")}
            """,
            new { WorkId = workId },
            cancellationToken: ct));
        return Task.FromResult<Guid?>(GuidSql.FromDbNullable(value));
    }

    /// <summary>The first file of each Work.</summary>
    public Task<Dictionary<Guid, Guid?>> GetPrimaryAssetIdsAsync(
        IEnumerable<Guid> workIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var ids = workIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return Task.FromResult<Dictionary<Guid, Guid?>>([]);
        }

        using var conn = db.CreateConnection();
        var rows = conn.Query<PrimaryAssetReadRow>(new CommandDefinition(
            $"""
            SELECT woa.work_id AS WorkId, MIN(ma.id) AS AssetId
            FROM work_owned_assets woa
            INNER JOIN media_assets ma ON ma.id = woa.asset_id
            WHERE woa.work_id IN @WorkIds
              AND {VaultSql.NotVaultAsset("ma.id")}
            GROUP BY woa.work_id
            """,
            new { WorkIds = ids.Select(GuidSql.ToBlob).ToArray() },
            cancellationToken: ct));
        return Task.FromResult<Dictionary<Guid, Guid?>>(rows.ToDictionary(row => row.WorkId, row => row.AssetId));
    }

    /// <summary>The colours of the preferred picture of an item. The caller names the row type; Dapper fills it by column name.</summary>
    public Task<TRow?> GetAssetPaletteAsync<TRow>(Guid entityId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        return Task.FromResult<TRow?>(conn.QueryFirstOrDefault<TRow>(new CommandDefinition(
            $"""
            SELECT primary_hex AS PrimaryHex,
                   secondary_hex AS SecondaryHex,
                   accent_hex AS AccentHex
            FROM entity_assets
            WHERE entity_id = @EntityId
              AND {VaultSql.NotVaultAnyEntity("entity_id")}
              AND primary_hex IS NOT NULL
            ORDER BY is_preferred DESC, created_at DESC
            LIMIT 1
            """,
            new { EntityId = entityId },
            cancellationToken: ct)));
    }

    /// <summary>The ready Works an artist is credited on. The caller names the row type; Dapper fills it by column name.</summary>
    public Task<IReadOnlyList<TRow>> GetArtistWorksAsync<TRow>(
        string artistName,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var rows = conn.Query<TRow>(new CommandDefinition(
            $"""
            WITH artist_works AS (
                SELECT DISTINCT w.id AS work_id
                FROM works w
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                INNER JOIN editions e ON e.work_id = w.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                INNER JOIN canonical_value_arrays cva
                    ON cva.entity_id IN (w.id, ma.id, COALESCE(gp.id, p.id, w.id))
                   AND cva.key IN ('album_artist', 'artist', 'performer')
                WHERE cva.value = @ArtistName COLLATE NOCASE
                  AND {WorkReadinessSql.ReadyWorkPredicate("w")}
                  AND {VaultSql.NotVaultEntity("w.id")}
            ),
            work_data AS (
                SELECT
                    aw.work_id AS WorkId,
                    MIN(ma.id) AS AssetId,
                    MAX(CASE WHEN cv.key = 'title' THEN cv.value END) AS Title,
                    MAX(CASE WHEN cv.key = 'album' THEN cv.value END) AS Album,
                    (SELECT value
                     FROM canonical_value_arrays
                     -- Same names as the join below, but in a fixed order. Every asset of the work is listed rather
                     -- than ma.id, which is ambiguous once the rows are grouped by work.
                     WHERE (entity_id IN (aw.work_id, COALESCE(gp.id, p.id, aw.work_id))
                            OR entity_id IN (SELECT ma_a.id FROM media_assets ma_a
                                             INNER JOIN editions e_a ON e_a.id = ma_a.edition_id
                                             WHERE e_a.work_id = aw.work_id))
                       AND key IN ('album_artist', 'artist', 'performer')
                     ORDER BY CASE key WHEN 'album_artist' THEN 0 WHEN 'artist' THEN 1 ELSE 2 END, ordinal
                     LIMIT 1) AS Artist,
                    MAX(CASE WHEN cv.key = 'track_number' THEN cv.value END) AS TrackNumber,
                    MAX(CASE WHEN cv.key = 'disc_number' THEN cv.value END) AS DiscNumber,
                    MAX(CASE WHEN cv.key = 'apple_music_id' THEN cv.value END) AS AppleMusicId,
                    MAX(CASE WHEN cv.key = 'release_year' THEN cv.value END) AS ReleaseYear,
                    MAX(CASE WHEN cv.key = 'year' THEN cv.value END) AS YearValue,
                    MAX(CASE WHEN cv.key IN ('duration_seconds', 'duration_sec') THEN cv.value END) AS DurationSecondsValue,
                    MAX(CASE WHEN cv.key = 'duration' THEN cv.value END) AS Duration,
                    MAX(CASE WHEN cv.key = 'runtime' THEN cv.value END) AS Runtime,
                    '/stream/' || MIN(ma.id) || '/cover' AS Cover,
                    MAX(CASE WHEN cva.key = 'genre' THEN cva.value END) AS Genre,
                    MAX(CASE WHEN cv.key = 'child_entities_json' THEN cv.value END) AS ChildEntitiesJson
                FROM artist_works aw
                INNER JOIN editions e ON e.work_id = aw.work_id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                INNER JOIN canonical_values cv ON cv.entity_id = ma.id
                LEFT JOIN works w ON w.id = aw.work_id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                LEFT JOIN canonical_value_arrays cva
                    ON cva.entity_id IN (aw.work_id, ma.id, COALESCE(gp.id, p.id, aw.work_id))
                GROUP BY aw.work_id
            )
            SELECT * FROM work_data ORDER BY Album, CAST(TrackNumber AS INTEGER), Title
            """,
            new { ArtistName = artistName },
            cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<TRow>>(rows.AsList());
    }

    /// <summary>The Works of one system-view group. The caller names the row type; Dapper fills it by column name.</summary>
    public Task<IReadOnlyList<TRow>> GetSystemViewDetailWorksAsync<TRow>(
        string groupField,
        string groupValue,
        string? mediaType,
        string? artistName,
        CancellationToken ct, Guid? rootWorkId = null, IReadOnlyList<Guid>? albumTracks = null)
    {
        ct.ThrowIfCancellationRequested();
        var sortFields = groupField.ToLowerInvariant() switch
        {
            "show_name" => "SeasonNumber, EpisodeNumber, Title",
            "artist" => "Album, CAST(TrackNumber AS INTEGER), Title",
            "album" => "CAST(TrackNumber AS INTEGER), Title",
            "series" => "CAST(SeriesIndex AS INTEGER), Title",
            _ => "Title",
        };
        var mediaTypeJoin = string.IsNullOrWhiteSpace(mediaType)
            ? "-- readiness: join of the system-view detail query, which filters on the Ready rule\nINNER JOIN works w ON w.id = e.work_id"
            : "-- readiness: join of the system-view detail query, which filters on the Ready rule\nINNER JOIN works w ON w.id = e.work_id AND w.media_type = @MediaType";
        var isMusicAlbumGroup = string.Equals(mediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "album", StringComparison.OrdinalIgnoreCase);
        var hierarchyRootSql = isMusicAlbumGroup
            ? "COALESCE(p.id, w.id)"
            : "COALESCE(gp.id, p.id, w.id)";

        var members = albumTracks is not null
            ? $"""
                SELECT w.id AS work_id FROM works w
                WHERE w.id IN (SELECT unhex(value) FROM json_each(@AlbumTracks))
                  AND w.media_type = 'Music'
                  AND {WorkReadinessSql.ReadyWorkPredicate("w")}
                  AND {VaultSql.NotVaultEntity("w.id")}
                """
            : $"""
                SELECT DISTINCT e.work_id
                FROM editions e
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                {mediaTypeJoin}
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                WHERE (
                    (@RootWorkId IS NOT NULL AND @RootWorkId IN (w.id, p.id, gp.id))
                    OR (@RootWorkId IS NULL AND (
                    (
                        @IsMusicAlbumGroup = 1
                        AND COALESCE(
                            (SELECT cv_parent_album.value
                             FROM canonical_values cv_parent_album
                             WHERE cv_parent_album.entity_id = {hierarchyRootSql}
                               AND cv_parent_album.key = 'album'
                             LIMIT 1),
                            (SELECT cv_parent_title.value
                             FROM canonical_values cv_parent_title
                             WHERE cv_parent_title.entity_id = {hierarchyRootSql}
                               AND cv_parent_title.key = 'title'
                             LIMIT 1),
                            (SELECT cv_asset_album.value
                             FROM canonical_values cv_asset_album
                             WHERE cv_asset_album.entity_id = ma.id
                               AND cv_asset_album.key = 'album'
                             LIMIT 1)
                        ) = @GroupValue COLLATE NOCASE
                    )
                    OR (
                        @IsMusicAlbumGroup = 0
                        AND EXISTS (
                            SELECT 1
                            FROM canonical_values cv
                            WHERE cv.key = @GroupField
                              AND cv.value = @GroupValue COLLATE NOCASE
                              AND cv.entity_id IN (ma.id, w.id, p.id, gp.id)
                        )
                    )
                )))
                  AND (
                      @ArtistName IS NULL
                      OR EXISTS (
                          SELECT 1
                          FROM canonical_value_arrays cva_artist
                          WHERE cva_artist.key IN ('album_artist', 'artist', 'author', 'creator')
                            AND cva_artist.value = @ArtistName COLLATE NOCASE
                            AND cva_artist.entity_id IN (ma.id, w.id, p.id, gp.id)
                      )
                  )
                  AND {WorkReadinessSql.ReadyWorkPredicate("w")}
                  AND {VaultSql.NotVaultEntity("w.id")}
            """;
        using var conn = db.CreateConnection();
        var rows = conn.Query<TRow>(new CommandDefinition(
            $"""
            WITH matched_works AS (
                {members}
            ),
            work_data AS (
                SELECT
                    mw.work_id AS WorkId,
                    MIN(ma.id) AS AssetId,
                    {hierarchyRootSql} AS RootWorkId,
                    MAX(CASE WHEN cv.key = 'title' THEN cv.value END) AS Title,
                    MAX(CASE WHEN cv.key = 'episode_title' THEN cv.value END) AS EpisodeTitle,
                    MAX(CASE WHEN cv.key = 'show_name' THEN cv.value END) AS ShowName,
                    MAX(CASE WHEN cv.key = 'season_number' THEN cv.value END) AS SeasonNumber,
                    MAX(CASE WHEN cv.key = 'episode_number' THEN cv.value END) AS EpisodeNumber,
                    MAX(CASE WHEN cv.key = 'series' THEN cv.value END) AS Series,
                    MAX(CASE WHEN cv.key = 'series_index' THEN cv.value END) AS SeriesIndex,
                    MAX(CASE WHEN cv.key = 'album' THEN cv.value END) AS Album,
                    (SELECT value
                     FROM canonical_value_arrays
                     WHERE entity_id IN (ma.id, w.id, p.id, gp.id)
                       AND key IN ('album_artist', 'artist')
                     ORDER BY CASE key WHEN 'album_artist' THEN 1 ELSE 2 END, ordinal
                     LIMIT 1) AS Artist,
                    (SELECT value
                     FROM canonical_value_arrays
                     WHERE entity_id IN (ma.id, w.id, p.id, gp.id)
                       AND key IN ('author', 'creator')
                     ORDER BY ordinal
                     LIMIT 1) AS Author,
                    (SELECT value
                     FROM canonical_value_arrays
                     WHERE entity_id IN (ma.id, w.id, p.id, gp.id)
                       AND key = 'director'
                     ORDER BY ordinal
                     LIMIT 1) AS Director,
                    MAX(CASE WHEN cv.key = 'track_number' THEN cv.value END) AS TrackNumber,
                    MAX(CASE WHEN cv.key = 'disc_number' THEN cv.value END) AS DiscNumber,
                    MAX(CASE WHEN cv.key = 'apple_music_id' THEN cv.value END) AS AppleMusicId,
                    MAX(CASE WHEN cv.key = 'release_year' THEN cv.value END) AS ReleaseYear,
                    MAX(CASE WHEN cv.key = 'year' THEN cv.value END) AS YearValue,
                    MAX(CASE WHEN cv.key IN ('duration_seconds', 'duration_sec') THEN cv.value END) AS DurationSecondsValue,
                    MAX(CASE WHEN cv.key = 'duration' THEN cv.value END) AS Duration,
                    MAX(CASE WHEN cv.key = 'runtime' THEN cv.value END) AS Runtime,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('cover_url', 'cover', 'poster_url', 'poster') ORDER BY CASE key WHEN 'cover_url' THEN 0 WHEN 'cover' THEN 1 WHEN 'poster_url' THEN 2 ELSE 3 END LIMIT 1),
                        -- In the order written: one MAX across all four names would let a provider's https link
                        -- outrank the Engine's own /stream copy, because 'h' sorts after '/'.
                        MAX(CASE WHEN cv.key = 'cover_url' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'cover' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'poster_url' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'poster' THEN NULLIF(cv.value, '') END)) AS Cover,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('background_url', 'background') LIMIT 1),
                        MAX(CASE WHEN cv.key IN ('background_url', 'background') THEN NULLIF(cv.value, '') END)) AS Background,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('banner_url', 'banner') LIMIT 1),
                        MAX(CASE WHEN cv.key IN ('banner_url', 'banner') THEN NULLIF(cv.value, '') END)) AS Banner,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('hero_url', 'hero') LIMIT 1),
                        MAX(CASE WHEN cv.key IN ('hero_url', 'hero') THEN NULLIF(cv.value, '') END)) AS Hero,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('clear_logo_url', 'clear_logo', 'logo_url', 'logo') LIMIT 1),
                        MAX(CASE WHEN cv.key IN ('clear_logo_url', 'clear_logo', 'logo_url', 'logo') THEN NULLIF(cv.value, '') END)) AS Logo,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('artwork_primary_hex', 'cover_primary_hex', 'primary_color') ORDER BY CASE key WHEN 'artwork_primary_hex' THEN 0 WHEN 'cover_primary_hex' THEN 1 ELSE 2 END LIMIT 1),
                        -- In the order written: one MAX across the names would pick whichever hex code sorts largest.
                        MAX(CASE WHEN cv.key = 'artwork_primary_hex' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'cover_primary_hex' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'primary_color' THEN NULLIF(cv.value, '') END)) AS PrimaryColor,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('artwork_secondary_hex', 'cover_secondary_hex', 'secondary_color') ORDER BY CASE key WHEN 'artwork_secondary_hex' THEN 0 WHEN 'cover_secondary_hex' THEN 1 ELSE 2 END LIMIT 1),
                        -- In the order written: one MAX across the names would pick whichever hex code sorts largest.
                        MAX(CASE WHEN cv.key = 'artwork_secondary_hex' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'cover_secondary_hex' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'secondary_color' THEN NULLIF(cv.value, '') END)) AS SecondaryColor,
                    COALESCE(
                        (SELECT NULLIF(value, '') FROM canonical_values
                         WHERE entity_id = {hierarchyRootSql}
                           AND key IN ('artwork_accent_hex', 'cover_accent_hex', 'accent_color', 'dominant_color') ORDER BY CASE key WHEN 'artwork_accent_hex' THEN 0 WHEN 'cover_accent_hex' THEN 1 WHEN 'accent_color' THEN 2 ELSE 3 END LIMIT 1),
                        -- In the order written: one MAX across the names would pick whichever hex code sorts largest.
                        MAX(CASE WHEN cv.key = 'artwork_accent_hex' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'cover_accent_hex' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'accent_color' THEN NULLIF(cv.value, '') END),
                        MAX(CASE WHEN cv.key = 'dominant_color' THEN NULLIF(cv.value, '') END)) AS AccentColor,
                    (SELECT group_concat(value, ';')
                     FROM (
                         SELECT cva_genre.value
                         FROM canonical_value_arrays cva_genre
                         WHERE cva_genre.entity_id IN (mw.work_id, ma.id, {hierarchyRootSql})
                           AND cva_genre.key = 'genre'
                         ORDER BY cva_genre.ordinal
                     )) AS Genre,
                    MAX(CASE WHEN cv.key = 'network' THEN cv.value END) AS Network,
                    MAX(CASE WHEN cv.key = 'child_entities_json' THEN cv.value END) AS ChildEntitiesJson
                FROM matched_works mw
                INNER JOIN works w ON w.id = mw.work_id
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                INNER JOIN editions e ON e.work_id = mw.work_id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                INNER JOIN canonical_values cv ON cv.entity_id = ma.id
                GROUP BY mw.work_id
            )
            SELECT * FROM work_data ORDER BY {sortFields}
            """,
            new
            {
                GroupField = groupField,
                GroupValue = groupValue,
                AlbumTracks = GuidSql.ToJsonHexArray(albumTracks ?? []),
                RootWorkId = rootWorkId,
                ArtistName = string.IsNullOrWhiteSpace(artistName) ? null : artistName,
                IsMusicAlbumGroup = isMusicAlbumGroup ? 1 : 0,
                MediaType = mediaType,
            },
            cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<TRow>>(rows.AsList());
    }

    /// <summary>The distinct stored values of a field (or the media types), for the rule editor.</summary>
    public IReadOnlyList<string> ReadFieldValues(string field, string? query, int take, string[] types, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Only the titles of the chosen media types count, so a music playlist is never offered a film genre.
        var typeClause = types.Length == 0 ? string.Empty : MediaTypeClause;
        using var conn = db.CreateConnection();
        var sql = string.Equals(field, "media_type", StringComparison.OrdinalIgnoreCase)
            ? $"""
              -- readiness: the media types that exist, for the rule editor's choices
              SELECT DISTINCT media_type
              FROM works
              WHERE NULLIF(media_type, '') IS NOT NULL
              AND {VaultSql.NotVaultEntity("works.id")}
              AND (@Query IS NULL OR media_type LIKE @Query COLLATE NOCASE)
              ORDER BY media_type
              LIMIT @Limit
              """
            : $"""
              SELECT DISTINCT value
              FROM (
                  SELECT value
                  FROM canonical_values
                  WHERE key = @Field
                    AND {VaultSql.NotVaultAnyEntity("canonical_values.entity_id")}
                    {typeClause}
                  UNION ALL
                  SELECT value
                  FROM canonical_value_arrays
                  WHERE key = @Field
                    AND {VaultSql.NotVaultAnyEntity("canonical_value_arrays.entity_id")}
                    {typeClause}
              )
              WHERE NULLIF(value, '') IS NOT NULL
                AND (@Query IS NULL OR value LIKE @Query COLLATE NOCASE)
              ORDER BY value
              LIMIT @Limit
              """;
        var rows = conn.Query<string>(new CommandDefinition(
            sql,
            new { Field = field, Query = string.IsNullOrWhiteSpace(query) ? null : $"%{query.Trim()}%", Limit = take, Types = types },
            cancellationToken: ct));
        return rows.AsList();
    }

    /// <summary>The values of an entity field (people, collections, relationships) with a label and a count, for the rule editor.</summary>
    public Task<IReadOnlyList<CollectionRuleValueRow>> ReadEntityFieldValuesAsync(string field, string? query, int take, string[] types, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var typeClause = types.Length == 0 ? string.Empty : MediaTypeClause;
        using var conn = db.CreateConnection();
        var sql = field.ToLowerInvariant() switch
        {
            "person_qid" => $"""
                SELECT person_qid AS Value,
                       MIN(person_name) AS Label,
                       COUNT(DISTINCT media_asset_id) AS LocalCount
                FROM primary_person_media_credits
                WHERE NULLIF(person_qid, '') IS NOT NULL
                  AND {VaultSql.NotVaultAsset("primary_person_media_credits.media_asset_id")}
                GROUP BY person_qid
                HAVING @Query IS NULL
                    OR MIN(person_name) LIKE @Query COLLATE NOCASE
                    OR person_qid LIKE @Query COLLATE NOCASE
                ORDER BY LocalCount DESC, Label COLLATE NOCASE
                LIMIT @Limit
                """,
            // Hand-picked collections and playlists (rule-driven ones hold no stored members), for the "In collection" rule.
            "in_collection" => """
                SELECT lower(hex(c.id)) AS Value,
                       COALESCE(NULLIF(TRIM(c.display_name), ''), 'Untitled') AS Label,
                       (SELECT COUNT(*) FROM collection_items ci WHERE ci.collection_id = c.id) AS LocalCount
                FROM collections c
                WHERE c.is_enabled = 1
                  AND c.resolution <> 'query'
                  AND (@Query IS NULL OR c.display_name LIKE @Query COLLATE NOCASE)
                ORDER BY Label COLLATE NOCASE
                LIMIT @Limit
                """,
            "wikidata_franchise" => """
                SELECT rel_qid AS Value,
                       MIN(COALESCE(NULLIF(rel_label, ''), rel_qid)) AS Label,
                       COUNT(DISTINCT collection_id) AS LocalCount
                FROM collection_relationships
                WHERE rel_type IN ('franchise','fictional_universe')
                GROUP BY rel_qid
                HAVING @Query IS NULL
                    OR MIN(COALESCE(NULLIF(rel_label, ''), rel_qid)) LIKE @Query COLLATE NOCASE
                    OR rel_qid LIKE @Query COLLATE NOCASE
                ORDER BY LocalCount DESC, Label COLLATE NOCASE
                LIMIT @Limit
                """,
            _ => $"""
            SELECT value_qid AS Value,
                   MIN(value) AS Label,
                   COUNT(DISTINCT entity_id) AS LocalCount
            FROM canonical_value_arrays
            WHERE key = @Field
              AND {VaultSql.NotVaultAnyEntity("canonical_value_arrays.entity_id")}
              {typeClause}
              AND NULLIF(value_qid, '') IS NOT NULL
              AND NULLIF(value, '') IS NOT NULL
            GROUP BY value_qid
            HAVING @Query IS NULL
                OR MIN(value) LIKE @Query COLLATE NOCASE
                OR value_qid LIKE @Query COLLATE NOCASE
            ORDER BY LocalCount DESC, Label COLLATE NOCASE
            LIMIT @Limit
            """,
        };
        var rows = conn.Query<CollectionRuleValueRow>(new CommandDefinition(
            sql,
            new { Field = field, Query = string.IsNullOrWhiteSpace(query) ? null : $"%{query.Trim()}%", Limit = take, Types = types },
            cancellationToken: ct));

        return Task.FromResult<IReadOnlyList<CollectionRuleValueRow>>(rows.AsList());
    }

    // Values hang on a Work, its editions or its media assets; a value belongs to a media type when any of them is a title of that type.
    private const string MediaTypeClause = """
        AND (
            -- readiness: narrows a rule editor's value list to the chosen types, it lists no titles
            entity_id IN (SELECT id FROM works WHERE media_type IN @Types)
            OR entity_id IN (SELECT e.id FROM editions e INNER JOIN works w ON w.id = e.work_id WHERE w.media_type IN @Types)
            OR entity_id IN (SELECT ma.id FROM media_assets ma INNER JOIN editions e ON e.id = ma.edition_id INNER JOIN works w ON w.id = e.work_id WHERE w.media_type IN @Types)
        )
        """;

    /// <summary>The Music Works the library can show, for the album and artist fallback.</summary>
    public Task<List<Guid>> ReadReadyMusicWorkIdsAsync(CancellationToken ct, IReadOnlySet<Guid>? roots = null)
    {
        ct.ThrowIfCancellationRequested();
        using var conn = db.CreateConnection();
        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        var rootFilter = roots is null ? "" : """
              AND (w.parent_work_id IN (SELECT unhex(value) FROM json_each(@roots))
                   OR (w.parent_work_id IS NULL AND w.id IN (SELECT unhex(value) FROM json_each(@roots))))
            """;
        return Task.FromResult<List<Guid>>((conn.Query<Guid>(new CommandDefinition(
            $"""
            SELECT DISTINCT w.id
            FROM works w
            INNER JOIN editions e ON e.work_id = w.id
            INNER JOIN media_assets ma ON ma.edition_id = e.id
            WHERE w.media_type = 'Music'
              {rootFilter}
              AND {WorkReadinessSql.ReadyWorkPredicate("w")}
              AND {VaultSql.NotVaultEntity("w.id")}
              AND {visibleAssetPredicate}
            """,
            new { roots = roots is null ? null : GuidSql.ToJsonHexArray(roots) },
            cancellationToken: ct)))
            .ToList());
    }

    /// <summary>The name of the album a Music root Work stands for, or null.</summary>
    public static string? ReadMusicAlbumName(IDbConnection conn, Guid rootWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return conn.ExecuteScalar<string?>(new CommandDefinition(
            """
            -- readiness: name of one album root, looked up by id
            SELECT COALESCE(
                (SELECT value FROM canonical_values WHERE entity_id = @RootWorkId AND key = 'album' LIMIT 1),
                (SELECT value FROM canonical_values WHERE entity_id = @RootWorkId AND key = 'title' LIMIT 1),
                (SELECT cv.value
                 FROM works c
                 INNER JOIN editions e ON e.work_id = c.id
                 INNER JOIN media_assets ma ON ma.edition_id = e.id
                 INNER JOIN canonical_values cv ON cv.entity_id = ma.id AND cv.key = 'album'
                 WHERE c.media_type = 'Music' AND (c.parent_work_id = @RootWorkId OR (c.id = @RootWorkId AND c.parent_work_id IS NULL))
                 LIMIT 1))
            WHERE EXISTS (
                SELECT 1
                FROM works c
                INNER JOIN editions e ON e.work_id = c.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                WHERE c.media_type = 'Music' AND (c.parent_work_id = @RootWorkId OR (c.id = @RootWorkId AND c.parent_work_id IS NULL)));
            """,
            new { RootWorkId = GuidSql.ToBlob(rootWorkId) },
            cancellationToken: ct));
    }

    // Match the same album name and per-root album artist as the browse grid. Only the matching
    // names need an artist lookup. A partial artist tag on a compilation must not split the root.
    public static IReadOnlyList<(Guid WorkId, Guid RootWorkId)> ReadAlbumMembers(IDbConnection conn, Guid rootWorkId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = ReadMusicAlbumName(conn, rootWorkId, ct);
        if (string.IsNullOrWhiteSpace(name))
        {
            return [];
        }

        return conn.Query<(Guid, Guid)>(new CommandDefinition(
            $"""
            WITH named AS MATERIALIZED (
                SELECT entity_id, key FROM canonical_values
                WHERE key IN ('album','title') AND value = @name COLLATE NOCASE
            ),
            candidates AS (
                SELECT w.id FROM named n JOIN works w ON w.parent_work_id = n.entity_id
                UNION SELECT entity_id FROM named
                UNION SELECT e.work_id FROM named n JOIN media_assets ma ON ma.id = n.entity_id
                      JOIN editions e ON e.id = ma.edition_id WHERE n.key = 'album'
            ),
            work_assets AS MATERIALIZED (
                SELECT w.id AS WorkId, ma.id AS AssetId, COALESCE(w.parent_work_id, w.id) AS RootWorkId
                FROM candidates c
                JOIN works w ON w.id = c.id
                JOIN editions e ON e.work_id = w.id
                JOIN media_assets ma ON ma.edition_id = e.id
                WHERE w.media_type = 'Music' AND ma.status = 'Normal' AND ma.is_orphaned = 0
                    AND {WorkReadinessSql.ReadyWorkPredicate("w")}
                    AND {VaultSql.NotVaultEntity("w.id")}
                    AND {HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root")}
            ),
            artists AS (
                SELECT wa.*, {MusicAlbumArtistSql} AS AlbumArtistRaw
                FROM work_assets wa
                WHERE COALESCE(
                    (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'album'),
                    (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title'),
                    (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'album')
                ) = @name COLLATE NOCASE
            ),
            keyed AS MATERIALIZED (
                SELECT r.*, {MusicAlbumArtistKeySql} AS AlbumArtistKey FROM artists r
            )
            SELECT DISTINCT WorkId, RootWorkId FROM keyed
            WHERE AlbumArtistKey IN (SELECT AlbumArtistKey FROM keyed WHERE RootWorkId = @rootWorkId);
            """, new { rootWorkId, name, IsMusicAlbumGroup = 1, IsMusicArtist = 0 }, cancellationToken: ct)).AsList();
    }

    /// <summary>
    /// The album artist a Music album group is keyed on, read the same way the hierarchy resolver builds an
    /// album's parent key: <c>album_artist</c>, else <c>artist</c>, root Work first, then the track Work and
    /// its file. Requires a <c>wa</c> row with RootWorkId, WorkId and AssetId, and the @IsMusicAlbumGroup flag.
    /// </summary>
    private const string MusicAlbumArtistSql = """
        CASE WHEN @IsMusicAlbumGroup = 1 OR @IsMusicArtist = 1 THEN COALESCE(
            (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.RootWorkId AND key = 'album_artist' AND TRIM(value) <> '' ORDER BY ordinal LIMIT 1),
            (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.WorkId AND key = 'album_artist' AND TRIM(value) <> '' ORDER BY ordinal LIMIT 1),
            (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.AssetId AND key = 'album_artist' AND TRIM(value) <> '' ORDER BY ordinal LIMIT 1),
            (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.RootWorkId AND key = 'artist' AND TRIM(value) <> '' ORDER BY ordinal LIMIT 1),
            (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.WorkId AND key = 'artist' AND TRIM(value) <> '' ORDER BY ordinal LIMIT 1),
            (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.AssetId AND key = 'artist' AND TRIM(value) <> '' ORDER BY ordinal LIMIT 1))
        END
        """;

    /// <summary>
    /// Normalised album-artist key that is identical for every track of one album root, so a root is never
    /// split across groups when only some of its tracks carry an artist.
    /// </summary>
    private const string AlbumIdentitySql = """
        COALESCE(
            -- Match a pressing across discs when a release ID exists. A release group spans
            -- different editions and cannot distinguish them. Use the same key for cards and members.
            (SELECT 'release:' || lower(trim(cv.value)) FROM canonical_values cv
             WHERE cv.entity_id = r.RootWorkId AND cv.key = 'musicbrainz_release_id'
               AND cv.is_conflicted = 0 AND cv.needs_review = 0
               AND length(trim(cv.value)) = 36 AND unhex(replace(trim(cv.value), '-', '')) IS NOT NULL
               AND length(replace(trim(cv.value), '-', '')) = 32
               AND replace(trim(cv.value), '-', '') != '00000000000000000000000000000000'),
            (SELECT 'collection:' || trim(cv.value) FROM canonical_values cv
             WHERE cv.entity_id = r.RootWorkId AND cv.key = 'apple_music_collection_id'
               AND cv.is_conflicted = 0 AND cv.needs_review = 0
               AND trim(cv.value) <> '' AND trim(cv.value) NOT GLOB '*[^0-9]*' AND CAST(cv.value AS INTEGER) > 0),
            (SELECT 'artist:' || upper(trim(cva.value_qid)) FROM canonical_value_arrays cva
             WHERE cva.entity_id = r.RootWorkId AND cva.key = 'album_artist'
               AND cva.ordinal = 0 AND cva.value_qid GLOB 'Q[1-9]*' AND substr(cva.value_qid, 2) NOT GLOB '*[^0-9]*'),
            'name:' || COALESCE(MIN(lower(trim(r.AlbumArtistRaw))) OVER (PARTITION BY r.RootWorkId), ''))
        """;

    private const string MusicAlbumArtistKeySql = $"CASE WHEN @IsMusicAlbumGroup = 1 THEN {AlbumIdentitySql} ELSE '' END";

    // Albums can span several roots. Use the album browser's name and normalized album artist
    // for both the artist count and its sample, keeping untagged roots separate.
    private const string ArtistAlbumKeySql = $"""
        CASE WHEN @IsMusicArtist = 1 THEN json_array(
            COALESCE(
                (SELECT lower(trim(value)) FROM canonical_values WHERE entity_id = r.RootWorkId AND key = 'album' AND trim(value) <> ''),
                (SELECT lower(trim(value)) FROM canonical_values WHERE entity_id = r.AssetId AND key = 'album' AND trim(value) <> ''),
                (SELECT lower(trim(value)) FROM canonical_values WHERE entity_id = r.RootWorkId AND key = 'title' AND r.RootWorkId <> r.WorkId),
                hex(r.RootWorkId)),
            {AlbumIdentitySql})
        END
        """;

    private const string ArtistPreviewsSql = """
        , albums AS (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY lower(GroupName), AlbumKey
                ORDER BY ArtworkId IS NULL, Title COLLATE NOCASE, WorkId, AssetId) AS AlbumRank
            FROM previews
        ), covers AS (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY lower(GroupName), COALESCE(ArtworkId, AlbumKey)
                ORDER BY AlbumKey) AS CoverRank
            FROM albums WHERE AlbumRank = 1
        ), samples AS (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY lower(GroupName)
                ORDER BY ArtworkId IS NULL, AlbumKey) AS SampleRank
            FROM covers WHERE CoverRank = 1
        )
        SELECT * FROM samples WHERE SampleRank <= 4
        """;

    private const string PersonPreviewsSql = """
        , samples AS (
            SELECT *, ROW_NUMBER() OVER (
                PARTITION BY lower(GroupName)
                ORDER BY Position IS NULL, CAST(Position AS REAL), Title COLLATE NOCASE, WorkId) AS SampleRank
            FROM previews
        )
        SELECT * FROM samples WHERE SampleRank <= 6
        """;

    // The chosen picture of a Series (universal editor v8 D5): linked to the Series collection that the group's works belong to, never to a work.
    private static string SeriesOwnPictureSql(string role) =>
        $"""
        -- readiness: the picture chosen for a Series collection, read for a group that is already Ready-gated
        (SELECT l.artwork_asset_id
         FROM entity_artwork_links l
         WHERE lower(@GroupField) = 'series'
           AND l.entity_type = 'Collection' AND l.role = '{role}' AND l.is_preferred = 1
           AND l.entity_id IN (
               SELECT c.id
               FROM collections c
               INNER JOIN works sw ON sw.collection_id = c.id
               LEFT JOIN works sp ON sp.id = sw.parent_work_id
               LEFT JOIN works sgp ON sgp.id = sp.parent_work_id
               WHERE c.collection_type = 'Series' AND COALESCE(sgp.id, sp.id, sw.id) = g.RootWorkId)
         ORDER BY l.updated_at DESC, l.created_at DESC
         LIMIT 1)
        """;

    // Resolve credits only for files in the Ready set. The full credits view evaluates the entire
    // catalogue even for a small filtered list. Other groupings need no person lookup.
    private static string GroupCreditsSql(bool isPersonGroup) => isPersonGroup
        ? PersonCreditSql.ScopedCreditsCte(
            "group_credits",
            "SELECT ma.id FROM editions e JOIN media_assets ma ON ma.edition_id = e.id WHERE e.work_id IN @WorkIds",
            "browse")
        : "group_credits(media_asset_id, credit_key, person_name) AS (SELECT NULL, NULL, NULL WHERE 0)";

    public Task<IReadOnlyList<CollectionSystemViewGroupReadModel>> QuerySystemViewGroupsAsync(
        IReadOnlyList<Guid> workIds,
        string groupField,
        string primaryMediaType,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (workIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CollectionSystemViewGroupReadModel>>([]);
        }

        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        var isMusicAlbumGroup = string.Equals(primaryMediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "album", StringComparison.OrdinalIgnoreCase);
        var isTvShowGroup = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "show_name", StringComparison.OrdinalIgnoreCase);
        var isTvNetworkGroup = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "network", StringComparison.OrdinalIgnoreCase);
        var isTvAggregateGroup = isTvShowGroup || isTvNetworkGroup;
        var isPersonGroup = ResolvePersonRole(groupField) is not null;
        var isMusicArtist = string.Equals(primaryMediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "artist", StringComparison.OrdinalIgnoreCase);
        var hierarchyRootSql = isMusicAlbumGroup || isMusicArtist
            ? "COALESCE(p.id, w.id)"
            : "COALESCE(gp.id, p.id, w.id)";
        using var conn = db.CreateConnection();
        var rows = conn.Query<CollectionSystemViewGroupReadModel>(new CommandDefinition(
            $"""
            -- readiness: work ids come from the Ready-gated rule evaluation
            WITH {GroupCreditsSql(isPersonGroup)},
            work_assets AS (
                SELECT w.id AS WorkId,
                       ma.id AS AssetId,
                       {hierarchyRootSql} AS RootWorkId,
                       shelf.id AS SeriesShelfId,
                       shelf.display_name AS SeriesShelfName,
                       primary_credit.person_name AS LinkedPersonName
                FROM works w
                INNER JOIN editions e ON e.work_id = w.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                LEFT JOIN collections shelf ON lower(@GroupField) = 'series'
                     AND lower(w.media_type) IN ('books', 'audiobooks')
                     AND shelf.id = w.collection_id AND shelf.collection_type = 'ContentGroup'
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                LEFT JOIN group_credits primary_credit
                    ON primary_credit.media_asset_id = ma.id
                   AND primary_credit.credit_key = lower(@GroupField)
                WHERE w.id IN @WorkIds
                  AND {visibleAssetPredicate}
            ),
            resolved AS (
                SELECT wa.*,
                       CASE WHEN @IsMusicAlbumGroup = 1 THEN COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'album' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'album' LIMIT 1))
                       WHEN @IsTvShowGroup = 1 THEN COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key IN ('show_name', 'series_title') ORDER BY CASE key WHEN 'show_name' THEN 1 ELSE 2 END LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'show_name' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'show_name' LIMIT 1))
                       WHEN wa.SeriesShelfId IS NOT NULL THEN wa.SeriesShelfName
                       WHEN wa.LinkedPersonName IS NOT NULL THEN wa.LinkedPersonName
                       ELSE COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = @GroupField LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = @GroupField LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = @GroupField LIMIT 1))
                       END AS GroupName,
                       COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'title' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'title' LIMIT 1)) AS WorkTitle,
                       COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'album' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'album' LIMIT 1)) AS AlbumName,
                       CASE WHEN @IsTvShowGroup = 1 THEN COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key IN ('premiere_date', 'first_air_date', 'release_date', 'release_year', 'year') ORDER BY CASE key WHEN 'premiere_date' THEN 1 WHEN 'first_air_date' THEN 2 WHEN 'release_date' THEN 3 WHEN 'release_year' THEN 4 ELSE 5 END LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key IN ('premiere_date', 'first_air_date', 'release_date', 'release_year', 'year', 'air_date') ORDER BY CASE key WHEN 'premiere_date' THEN 1 WHEN 'first_air_date' THEN 2 WHEN 'release_date' THEN 3 WHEN 'release_year' THEN 4 WHEN 'year' THEN 5 ELSE 6 END LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key IN ('premiere_date', 'first_air_date', 'release_date', 'release_year', 'year', 'air_date') ORDER BY CASE key WHEN 'premiere_date' THEN 1 WHEN 'first_air_date' THEN 2 WHEN 'release_date' THEN 3 WHEN 'release_year' THEN 4 WHEN 'year' THEN 5 ELSE 6 END LIMIT 1))
                       ELSE COALESCE(
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'release_year' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'year' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'release_year' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'year' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'release_year' LIMIT 1),
                           (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'year' LIMIT 1))
                       END AS WorkYear,
                       COALESCE(
                           (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.RootWorkId AND key IN ('album_artist', 'artist', 'author', 'creator') ORDER BY ordinal LIMIT 1),
                           (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.WorkId AND key IN ('album_artist', 'artist', 'author', 'creator') ORDER BY ordinal LIMIT 1),
                           (SELECT value FROM canonical_value_arrays WHERE entity_id = wa.AssetId AND key IN ('album_artist', 'artist', 'author', 'creator') ORDER BY ordinal LIMIT 1)) AS WorkCreator,
                       {MusicAlbumArtistSql} AS AlbumArtistRaw
                FROM work_assets wa
            ),
            keyed AS (
                SELECT r.*,
                       {MusicAlbumArtistKeySql} AS AlbumArtistKey,
                       {(isMusicArtist ? ArtistAlbumKeySql : "NULL")} AS AlbumKey
                FROM resolved r
            ),
            grouped AS (
                SELECT GroupName, SeriesShelfId,
                       AlbumArtistKey,
                       COUNT(DISTINCT CASE WHEN @IsTvAggregateGroup = 1 THEN RootWorkId ELSE WorkId END) AS WorkCount,
                       COUNT(DISTINCT CASE
                           WHEN @IsTvAggregateGroup = 1 THEN COALESCE(NULLIF(WorkTitle, ''), hex(RootWorkId))
                           ELSE COALESCE(NULLIF(WorkTitle, ''), hex(WorkId))
                       END) AS DistinctTitleCount,
                       COUNT(DISTINCT COALESCE(AlbumKey, NULLIF(AlbumName, ''), hex(WorkId))) AS AlbumCount,
                       MIN(CASE
                           WHEN CAST(SUBSTR(WorkYear, 1, 4) AS INTEGER) BETWEEN 1000 AND 9999
                           THEN CAST(SUBSTR(WorkYear, 1, 4) AS INTEGER)
                       END) AS EarliestYear,
                       MAX(CASE
                           WHEN CAST(SUBSTR(WorkYear, 1, 4) AS INTEGER) BETWEEN 1000 AND 9999
                           THEN CAST(SUBSTR(WorkYear, 1, 4) AS INTEGER)
                       END) AS LatestYear,
                       MIN(AssetId) AS FirstAssetId,
                       MIN(RootWorkId) AS RootWorkId,
                       COALESCE(MAX(CASE WHEN @IsMusicAlbumGroup = 1 THEN NULLIF(TRIM(AlbumArtistRaw), '') END), MAX(NULLIF(TRIM(WorkCreator), ''))) AS WorkCreator
                FROM keyed
                WHERE GroupName IS NOT NULL AND TRIM(GroupName) != ''
                GROUP BY SeriesShelfId, lower(GroupName), AlbumArtistKey
            ),
            metadata AS (
                SELECT cv.entity_id AS EntityId,
                       MAX(CASE WHEN cv.key = 'network' THEN cv.value END) AS Network,
                       COALESCE(
                           MAX(CASE WHEN cv.key = 'premiere_date' THEN cv.value END),
                           MAX(CASE WHEN cv.key = 'first_air_date' THEN cv.value END),
                           MAX(CASE WHEN cv.key = 'release_date' THEN cv.value END),
                           MAX(CASE WHEN cv.key = 'release_year' THEN cv.value END),
                           MAX(CASE WHEN cv.key = 'year' THEN cv.value END)) AS Year,
                       MAX(CASE WHEN cv.key = 'description' THEN cv.value END) AS Description,
                       MAX(CASE WHEN cv.key = 'tagline' THEN cv.value END) AS Tagline,
                       MAX(CASE WHEN cv.key = 'cover_aspect_class' THEN cv.value END) AS CoverAspectClass,
                       MAX(CASE WHEN cv.key = 'square_aspect_class' THEN cv.value END) AS SquareAspectClass,
                       MAX(CASE WHEN cv.key = 'background_aspect_class' THEN cv.value END) AS BackgroundAspectClass,
                       MAX(CASE WHEN cv.key = 'banner_aspect_class' THEN cv.value END) AS BannerAspectClass,
                       MAX(CASE WHEN cv.key = 'cover_width_px' THEN CAST(cv.value AS INTEGER) END) AS CoverWidthPx,
                       MAX(CASE WHEN cv.key = 'cover_height_px' THEN CAST(cv.value AS INTEGER) END) AS CoverHeightPx,
                       MAX(CASE WHEN cv.key = 'square_width_px' THEN CAST(cv.value AS INTEGER) END) AS SquareWidthPx,
                       MAX(CASE WHEN cv.key = 'square_height_px' THEN CAST(cv.value AS INTEGER) END) AS SquareHeightPx,
                       MAX(CASE WHEN cv.key = 'background_width_px' THEN CAST(cv.value AS INTEGER) END) AS BackgroundWidthPx,
                       MAX(CASE WHEN cv.key = 'background_height_px' THEN CAST(cv.value AS INTEGER) END) AS BackgroundHeightPx,
                       MAX(CASE WHEN cv.key = 'banner_width_px' THEN CAST(cv.value AS INTEGER) END) AS BannerWidthPx,
                       MAX(CASE WHEN cv.key = 'banner_height_px' THEN CAST(cv.value AS INTEGER) END) AS BannerHeightPx
                FROM canonical_values cv
                WHERE cv.entity_id IN (SELECT RootWorkId FROM grouped UNION SELECT FirstAssetId FROM grouped)
                GROUP BY cv.entity_id
            )
            SELECT g.GroupName, g.SeriesShelfId,
                   g.AlbumArtistKey,
                   g.WorkCount,
                   g.DistinctTitleCount,
                   g.AlbumCount,
                   g.FirstAssetId,
                   g.RootWorkId,
                   (SELECT json_extract(w.display_overrides_json, '$.title') FROM works w WHERE w.id = g.RootWorkId) AS DisplayTitleOverride,
                   (SELECT json_extract(w.display_overrides_json, '$.description') FROM works w WHERE w.id = g.RootWorkId) AS DescriptionOverride,
                   CASE WHEN @IsTvShowGroup = 1 THEN (SELECT ea.id
                     FROM entity_assets ea
                     WHERE ea.entity_id = g.RootWorkId
                       AND ea.entity_type = 'Work'
                       AND ea.asset_type = 'CoverArt'
                       AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
                     ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, COALESCE(ea.updated_at, ea.created_at) DESC
                     LIMIT 1) ELSE NULL END AS RootCoverAssetId,
                   CASE WHEN @IsTvShowGroup = 1 THEN (SELECT ea.id
                     FROM entity_assets ea
                     WHERE ea.entity_id = g.RootWorkId
                       AND ea.entity_type = 'Work'
                       AND ea.asset_type = 'Background'
                       AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
                     ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, COALESCE(ea.updated_at, ea.created_at) DESC
                     LIMIT 1) ELSE NULL END AS RootBackgroundAssetId,
                   CASE WHEN @IsTvShowGroup = 1 THEN (SELECT ea.id
                     FROM entity_assets ea
                     WHERE ea.entity_id = g.RootWorkId
                       AND ea.entity_type = 'Work'
                       AND ea.asset_type = 'Logo'
                       AND COALESCE(NULLIF(ea.local_image_path_m, ''), NULLIF(ea.local_image_path, '')) IS NOT NULL
                     ORDER BY ea.is_user_override DESC, ea.is_preferred DESC, COALESCE(ea.updated_at, ea.created_at) DESC
                     LIMIT 1) ELSE NULL END AS RootLogoAssetId,
                   {SeriesOwnPictureSql("Primary")} AS SeriesCoverArtworkId,
                   {SeriesOwnPictureSql("Background")} AS SeriesBackgroundArtworkId,
                   {SeriesOwnPictureSql("Logo")} AS SeriesLogoArtworkId,
                   g.WorkCreator AS Creator,
                   COALESCE(root.Network, asset.Network) AS Network,
                   COALESCE(root.Year, asset.Year) AS Year,
                   g.EarliestYear,
                   g.LatestYear,
                   COALESCE(root.Description, asset.Description) AS Description,
                   COALESCE(root.Tagline, asset.Tagline) AS Tagline,
                   COALESCE(root.CoverAspectClass, asset.CoverAspectClass) AS CoverAspectClass,
                   COALESCE(root.SquareAspectClass, asset.SquareAspectClass) AS SquareAspectClass,
                   COALESCE(root.BackgroundAspectClass, asset.BackgroundAspectClass) AS BackgroundAspectClass,
                   COALESCE(root.BannerAspectClass, asset.BannerAspectClass) AS BannerAspectClass,
                   COALESCE(root.CoverWidthPx, asset.CoverWidthPx) AS CoverWidthPx,
                   COALESCE(root.CoverHeightPx, asset.CoverHeightPx) AS CoverHeightPx,
                   COALESCE(root.SquareWidthPx, asset.SquareWidthPx) AS SquareWidthPx,
                   COALESCE(root.SquareHeightPx, asset.SquareHeightPx) AS SquareHeightPx,
                   COALESCE(root.BackgroundWidthPx, asset.BackgroundWidthPx) AS BackgroundWidthPx,
                   COALESCE(root.BackgroundHeightPx, asset.BackgroundHeightPx) AS BackgroundHeightPx,
                   COALESCE(root.BannerWidthPx, asset.BannerWidthPx) AS BannerWidthPx,
                   COALESCE(root.BannerHeightPx, asset.BannerHeightPx) AS BannerHeightPx,
                   CASE WHEN @IsTvShowGroup = 1 THEN (SELECT COUNT(DISTINCT season.value)
                     FROM resolved r2
                     INNER JOIN canonical_values season ON season.entity_id = r2.AssetId AND season.key = 'season_number'
                     WHERE r2.RootWorkId = g.RootWorkId) ELSE NULL END AS SeasonCount
            FROM grouped g
            LEFT JOIN metadata root ON root.EntityId = g.RootWorkId
            LEFT JOIN metadata asset ON asset.EntityId = g.FirstAssetId
            ORDER BY g.GroupName
            """,
            new
            {
                WorkIds = workIds.Select(GuidSql.ToBlob).ToArray(),
                GroupField = groupField,
                IsMusicAlbumGroup = isMusicAlbumGroup ? 1 : 0,
                IsTvShowGroup = isTvShowGroup ? 1 : 0,
                IsTvAggregateGroup = isTvAggregateGroup ? 1 : 0,
                IsMusicArtist = isMusicArtist ? 1 : 0,
            },
            cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<CollectionSystemViewGroupReadModel>>(rows.AsList());
    }

    public Task<IReadOnlyList<CollectionSystemViewPreviewReadModel>> QuerySystemViewPreviewsAsync(
        IReadOnlyList<Guid> workIds,
        string groupField,
        string primaryMediaType,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (workIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<CollectionSystemViewPreviewReadModel>>([]);
        }

        var visibleAssetPredicate = HomeVisibilitySql.VisibleAssetPathPredicate("ma.file_path_root");
        var isMusicAlbumGroup = string.Equals(primaryMediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "album", StringComparison.OrdinalIgnoreCase);
        var isTvShowGroup = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "show_name", StringComparison.OrdinalIgnoreCase);
        var isTvNetworkGroup = string.Equals(primaryMediaType, "TV", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "network", StringComparison.OrdinalIgnoreCase);
        var isTvAggregateGroup = isTvShowGroup || isTvNetworkGroup;
        var isPersonGroup = ResolvePersonRole(groupField) is not null;
        var isMusicArtist = string.Equals(primaryMediaType, "Music", StringComparison.OrdinalIgnoreCase)
            && string.Equals(groupField, "artist", StringComparison.OrdinalIgnoreCase);
        var hierarchyRootSql = isMusicAlbumGroup || isMusicArtist
            ? "COALESCE(p.id, w.id)"
            : "COALESCE(gp.id, p.id, w.id)";
        using var conn = db.CreateConnection();
        var rows = conn.Query<CollectionSystemViewPreviewReadModel>(new CommandDefinition(
            $"""
            -- readiness: work ids come from the Ready-gated rule evaluation
            WITH {GroupCreditsSql(isPersonGroup)},
            work_assets AS (
                SELECT w.id AS WorkId,
                       MIN(ma.id) AS AssetId,
                       {hierarchyRootSql} AS RootWorkId,
                       shelf.id AS SeriesShelfId,
                       shelf.display_name AS SeriesShelfName,
                       primary_credit.person_name AS LinkedPersonName
                FROM works w
                INNER JOIN editions e ON e.work_id = w.id
                INNER JOIN media_assets ma ON ma.edition_id = e.id
                LEFT JOIN collections shelf ON lower(@GroupField) = 'series'
                     AND lower(w.media_type) IN ('books', 'audiobooks')
                     AND shelf.id = w.collection_id AND shelf.collection_type = 'ContentGroup'
                LEFT JOIN works p ON p.id = w.parent_work_id
                LEFT JOIN works gp ON gp.id = p.parent_work_id
                LEFT JOIN group_credits primary_credit
                    ON primary_credit.media_asset_id = ma.id
                   AND primary_credit.credit_key = lower(@GroupField)
                WHERE w.id IN @WorkIds
                  AND {visibleAssetPredicate}
                GROUP BY w.id, {hierarchyRootSql}, primary_credit.person_name
            ),
            artists AS (
                SELECT wa.*,
                       {MusicAlbumArtistSql} AS AlbumArtistRaw
                FROM work_assets wa
            ),
            keyed AS (
                SELECT r.*,
                       {MusicAlbumArtistKeySql} AS AlbumArtistKey,
                       {(isMusicArtist ? ArtistAlbumKeySql : "NULL")} AS AlbumKey
                FROM artists r
            ), previews AS (
            SELECT CASE WHEN @IsMusicAlbumGroup = 1 THEN COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'album' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'album' LIMIT 1))
                   WHEN @IsTvShowGroup = 1 THEN COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key IN ('show_name', 'series_title') ORDER BY CASE key WHEN 'show_name' THEN 1 ELSE 2 END LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'show_name' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'show_name' LIMIT 1))
                   WHEN wa.SeriesShelfId IS NOT NULL THEN wa.SeriesShelfName
                       WHEN wa.LinkedPersonName IS NOT NULL THEN wa.LinkedPersonName
                   ELSE COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = @GroupField LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = @GroupField LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = @GroupField LIMIT 1))
                   END AS GroupName,
                   wa.AlbumArtistKey,
                   wa.SeriesShelfId,
                   wa.AlbumKey,
                   CASE WHEN @IsMusicArtist = 1 THEN COALESCE(
                       (SELECT artwork_asset_id FROM entity_artwork_links
                        WHERE entity_type = 'Work' AND entity_id = wa.RootWorkId AND role = 'Primary' AND is_preferred = 1 LIMIT 1),
                       (SELECT artwork_asset_id FROM entity_artwork_links
                        WHERE entity_type = 'Work' AND entity_id = wa.WorkId AND role = 'Primary' AND is_preferred = 1 LIMIT 1))
                   END AS ArtworkId,
                   wa.WorkId,
                   wa.RootWorkId,
                   wa.AssetId,
                   CASE WHEN @IsTvAggregateGroup = 1 THEN COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = wa.RootWorkId AND key = 'title' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'show_name' LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key = 'show_name' LIMIT 1),
                       'Untitled')
                   ELSE COALESCE(
                       (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key IN ('episode_title', 'title') ORDER BY key = 'episode_title' DESC LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'title' LIMIT 1),
                       'Untitled') END AS Title,
                   COALESCE(
                       (SELECT CAST(ordinal_sort AS TEXT) FROM works WHERE id = wa.WorkId AND wa.SeriesShelfId IS NOT NULL),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.AssetId AND key IN ('series_index', 'episode_number', 'track_number') ORDER BY CASE key WHEN 'series_index' THEN 1 WHEN 'episode_number' THEN 2 ELSE 3 END LIMIT 1),
                       (SELECT value FROM canonical_values WHERE entity_id = wa.WorkId AND key = 'series_index' LIMIT 1)) AS Position
            FROM keyed wa
            )
            {(isMusicArtist ? ArtistPreviewsSql : isPersonGroup ? PersonPreviewsSql : "SELECT * FROM previews")}
            """,
            new
            {
                WorkIds = workIds.Select(GuidSql.ToBlob).ToArray(),
                GroupField = groupField,
                IsMusicAlbumGroup = isMusicAlbumGroup ? 1 : 0,
                IsTvShowGroup = isTvShowGroup ? 1 : 0,
                IsTvAggregateGroup = isTvAggregateGroup ? 1 : 0,
                IsMusicArtist = isMusicArtist ? 1 : 0,
            },
            cancellationToken: ct));
        return Task.FromResult<IReadOnlyList<CollectionSystemViewPreviewReadModel>>(rows.AsList());
    }

    public Task<Dictionary<string, PreferredPersonRouteReadModel>> ResolvePreferredPeopleAsync(
        IEnumerable<string> personNames,
        string groupByField,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var preferredRoles = groupByField.Trim().ToLowerInvariant() switch
        {
            "artist" => new[] { "Artist", "Performer", "Composer" },
            "author" => new[] { "Author", "Screenwriter" },
            "director" => new[] { "Director" },
            "narrator" => new[] { "Narrator", "Voice Actor" },
            _ => Array.Empty<string>(),
        };

        using var conn = db.CreateConnection();
        var people = conn.Query<PreferredPersonRouteReadModel>(new CommandDefinition(
            """
            SELECT
                person.name AS Name,
                person.id AS Id,
                person.local_headshot_path AS LocalHeadshotPath,
                person.headshot_url AS HeadshotUrl,
                GROUP_CONCAT(role.role, '|') AS RolesCsv
            FROM persons person
            LEFT JOIN person_roles role ON role.person_id = person.id
            WHERE person.name COLLATE NOCASE IN (SELECT value FROM json_each(@Names))
            GROUP BY
                person.id,
                person.local_headshot_path,
                person.headshot_url,
                person.biography,
                person.wikidata_qid,
                person.enriched_at,
                person.created_at
            ORDER BY
                CASE WHEN EXISTS (
                    SELECT 1
                    FROM person_roles preferred_role
                    WHERE preferred_role.person_id = person.id
                      AND preferred_role.role IN @PreferredRoles
                ) THEN 0 ELSE 1 END,
                CASE WHEN NULLIF(TRIM(person.local_headshot_path), '') IS NOT NULL THEN 0 ELSE 1 END,
                CASE WHEN NULLIF(TRIM(person.headshot_url), '') IS NOT NULL THEN 0 ELSE 1 END,
                CASE WHEN NULLIF(TRIM(person.biography), '') IS NOT NULL THEN 0 ELSE 1 END,
                CASE WHEN person.enriched_at IS NOT NULL THEN 0 ELSE 1 END,
                CASE WHEN NULLIF(TRIM(person.wikidata_qid), '') IS NOT NULL THEN 0 ELSE 1 END,
                person.created_at,
                person.id
            """,
            new
            {
                Names = System.Text.Json.JsonSerializer.Serialize(personNames),
                PreferredRoles = preferredRoles,
            },
            cancellationToken: ct));
        return Task.FromResult(people.GroupBy(person => person.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase));
    }

    public static string? ResolvePersonRole(string groupField) => groupField.Trim().ToLowerInvariant() switch
    {
        "author" => "Author",
        "director" => "Director",
        "narrator" => "Narrator",
        "artist" => "Artist",
        _ => null,
    };

    private sealed record PrimaryAssetReadRow(Guid WorkId, Guid? AssetId);

    public sealed record PreferredPersonRouteReadModel
    {
        public string Name { get; init; } = string.Empty;
        public Guid Id { get; init; }
        public string? LocalHeadshotPath { get; init; }
        public string? HeadshotUrl { get; init; }
        public string? RolesCsv { get; init; }
        public IReadOnlyList<string> StoredRoles => string.IsNullOrWhiteSpace(RolesCsv)
            ? []
            : RolesCsv.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public sealed class CollectionRuleValueRow
    {
        public string Value { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public long LocalCount { get; init; }
    }
}
