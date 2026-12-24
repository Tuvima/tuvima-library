using System.Data;
using Dapper;
using MediaEngine.Domain;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Storage.Music;

/// <summary>What the Library knows about one song, read from its file, its album and its providers (the song's own value first, then its album's).</summary>
public sealed record SongFacts(
    Guid WorkId,
    Guid? AssetId,
    Guid? AlbumWorkId,
    string Title,
    IReadOnlyList<string> Artists,
    IReadOnlyList<string> AlbumArtists,
    string? Album,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Moods,
    int? Year,
    string? CoverUrl,
    string? ContentHash = null);

/// <summary>Reads the facts about songs for the fingerprint builder and for the lists that show similar songs and radio.</summary>
public sealed class SongFactsReadRepository(IDatabaseConnection database)
{
    private const int Chunk = 400;

    private static readonly string[] YearKeys =
    [
        MetadataFieldConstants.Year, "release_year", MetadataFieldConstants.OriginalReleaseYear, MetadataFieldConstants.OriginalReleaseDate,
        MetadataFieldConstants.EditionReleaseYear, MetadataFieldConstants.EditionReleaseDate,
    ];

    /// <summary>The facts of the given songs. A work that is not a song, or has no file, is left out.</summary>
    public Task<IReadOnlyList<SongFacts>> GetAsync(IEnumerable<Guid> workIds, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ids = workIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var result = new List<SongFacts>(ids.Count);
        if (ids.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<SongFacts>>(result);
        }

        using var connection = database.CreateConnection();
        foreach (var batch in ids.Chunk(Chunk))
        {
            ct.ThrowIfCancellationRequested();
            result.AddRange(ReadBatch(connection, batch, ct));
        }

        return Task.FromResult<IReadOnlyList<SongFacts>>(result);
    }

    /// <summary>The file path of one media asset, or null when it is unknown.</summary>
    public Task<string?> GetAssetFilePathAsync(Guid assetId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        return Task.FromResult(connection.QuerySingleOrDefault<string?>(new CommandDefinition(
            "SELECT file_path_root FROM media_assets WHERE id = @assetId;", new { assetId }, cancellationToken: ct)));
    }

    /// <summary>The songs of one album, in track order, and the album's title (null when the work is not an album with songs).</summary>
    public Task<(string? Title, IReadOnlyList<Guid> SongIds)> GetAlbumAsync(Guid albumWorkId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = database.CreateConnection();
        var title = connection.QuerySingleOrDefault<string?>(new CommandDefinition(
            """
            SELECT value FROM canonical_values WHERE entity_id = @albumWorkId AND key = 'title';
            """,
            new { albumWorkId }, cancellationToken: ct));
        var ids = connection.Query<Guid>(new CommandDefinition(
            $"""
            SELECT w.id FROM works w
            WHERE w.parent_work_id = @albumWorkId AND {SongSql.PlayableSongPredicate("w")}
            ORDER BY COALESCE(w.ordinal_sort, w.ordinal, 0), w.id;
            """,
            new { albumWorkId }, cancellationToken: ct)).ToList();
        return Task.FromResult((ids.Count == 0 ? null : title, (IReadOnlyList<Guid>)ids));
    }

    private static List<SongFacts> ReadBatch(IDbConnection connection, Guid[] batch, CancellationToken ct)
    {
        var rows = connection.Query<SongRow>(new CommandDefinition(
            $"""
            SELECT w.id AS WorkId, p.id AS AlbumWorkId, COALESCE(gp.id, p.id, w.id) AS RootWorkId,
                   (SELECT ma.id FROM editions e INNER JOIN media_assets ma ON ma.edition_id = e.id
                     WHERE e.work_id = w.id AND {VaultSql.NotVaultAsset("ma.id")} ORDER BY ma.id LIMIT 1) AS AssetId,
                   (SELECT ma.content_hash FROM editions e INNER JOIN media_assets ma ON ma.edition_id = e.id
                     WHERE e.work_id = w.id AND {VaultSql.NotVaultAsset("ma.id")} ORDER BY ma.id LIMIT 1) AS ContentHash
            FROM works w
            LEFT JOIN works p ON p.id = w.parent_work_id
            LEFT JOIN works gp ON gp.id = p.parent_work_id
            WHERE w.media_type = 'Music' AND w.work_kind <> 'parent'
              AND w.id IN (SELECT unhex(value) FROM json_each(@ids));
            """,
            new { ids = GuidSql.ToJsonHexArray(batch) }, cancellationToken: ct)).ToList();
        rows.RemoveAll(row => row.AssetId is null);
        if (rows.Count == 0)
        {
            return [];
        }

        var entityIds = rows.SelectMany(row => new[] { row.AssetId!.Value, row.WorkId, row.AlbumWorkId ?? Guid.Empty, row.RootWorkId }).Distinct().ToList();
        var scalars = LibraryWorkFeedReadRepository.LoadCanonicalValueRows(connection, entityIds, ct)
            .GroupBy(row => row.EntityId)
            .ToDictionary(group => group.Key, group => group
                .GroupBy(row => row.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(key => key.Key, key => key.First().Value, StringComparer.OrdinalIgnoreCase));
        var arrays = new Dictionary<string, Dictionary<Guid, List<string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { MetadataFieldConstants.Artist, "album_artist", MetadataFieldConstants.Genre, "mood", "vibe" })
        {
            arrays[key] = LibraryWorkFeedReadRepository.LoadCanonicalArrayRows(connection, entityIds, key, ct)
                .GroupBy(row => row.EntityId)
                .ToDictionary(group => group.Key, group => group
                    .Where(row => !string.IsNullOrWhiteSpace(row.Value))
                    .OrderBy(row => row.Ordinal)
                    .Select(row => row.Value.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList());
        }

        return [.. rows.Select(row => Compose(row, scalars, arrays))];
    }

    private static SongFacts Compose(
        SongRow row,
        IReadOnlyDictionary<Guid, Dictionary<string, string>> scalars,
        IReadOnlyDictionary<string, Dictionary<Guid, List<string>>> arrays)
    {
        // The song's own value wins, then its album's, then the top of its tree.
        Guid[] order = [row.AssetId!.Value, row.WorkId, row.AlbumWorkId ?? Guid.Empty, row.RootWorkId];

        string? Scalar(string key)
        {
            foreach (var id in order)
            {
                if (scalars.TryGetValue(id, out var values) && values.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }

            return null;
        }

        IReadOnlyList<string> Array(string key)
        {
            foreach (var id in order)
            {
                if (arrays[key].TryGetValue(id, out var values) && values.Count > 0)
                {
                    return values;
                }
            }

            // A single-valued form (a tag read straight from the file) still counts.
            return Scalar(key) is { } single ? [single] : [];
        }

        var moods = Array("mood").Concat(Array("vibe")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var artists = Array(MetadataFieldConstants.Artist);
        var albumTitle = Scalar(MetadataFieldConstants.Album)
            ?? (row.AlbumWorkId is { } albumId && scalars.TryGetValue(albumId, out var albumValues) && albumValues.TryGetValue("title", out var title) ? title : null);
        string? cover = null;
        foreach (var id in order)
        {
            if (scalars.TryGetValue(id, out var values))
            {
                if (values.TryGetValue("cover_url", out var url) && !string.IsNullOrWhiteSpace(url))
                {
                    cover = url;
                    break;
                }

                if (values.TryGetValue(MetadataFieldConstants.CoverState, out var state) && string.Equals(state, "present", StringComparison.OrdinalIgnoreCase))
                {
                    cover = $"/stream/{row.AssetId}/cover";
                    break;
                }
            }
        }

        return new SongFacts(
            row.WorkId,
            row.AssetId,
            row.AlbumWorkId,
            Scalar("title") ?? string.Empty,
            artists,
            Array("album_artist"),
            albumTitle,
            Array(MetadataFieldConstants.Genre),
            moods,
            ParseYear(YearKeys.Select(Scalar)),
            cover,
            row.ContentHash);
    }

    /// <summary>The first four-digit year (1000 to 2999) found in the given texts, or null.</summary>
    internal static int? ParseYear(IEnumerable<string?> texts)
    {
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 4)
            {
                continue;
            }

            if (int.TryParse(text.AsSpan(0, 4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var year)
                && year is >= 1000 and <= 2999)
            {
                return year;
            }
        }

        return null;
    }

    private sealed class SongRow
    {
        public Guid WorkId { get; init; }
        public Guid? AlbumWorkId { get; init; }
        public Guid RootWorkId { get; init; }
        public Guid? AssetId { get; init; }
        public string? ContentHash { get; init; }
    }
}
