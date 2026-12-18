using System.Diagnostics;
using MediaEngine.Application.Diagnostics;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Details;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Application.Display;

/// <summary>The roots (shows, albums) and individual works whose rows a recent page needs.</summary>
public sealed record DisplayRecentGroupFilter(IReadOnlyCollection<Guid> RootIds, IReadOnlyCollection<Guid> WorkIds);

public sealed class DisplayWorkProjectionReader
{
    private readonly IDatabaseConnection _db;
    private readonly ILogger<DisplayWorkProjectionReader>? _logger;

    public DisplayWorkProjectionReader(
        IDatabaseConnection db,
        ILogger<DisplayWorkProjectionReader>? logger = null)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Light listing of every visible (work, library) pair with the timestamp the recent shelf sorts it by.
    /// A null <see cref="RecentCandidate.AddedAt"/> means the full projection derives the time from metadata claims.
    /// </summary>
    internal async Task<IReadOnlyList<RecentCandidate>> LoadRecentCandidatesAsync(CancellationToken ct)
    {
        using var conn = _db.CreateConnection();
        return (await DisplayWorkProjectionReadRepository.QueryRecentCandidatesAsync(conn, ct)).ToList();
    }

    /// <summary>
    /// Light rows (no artwork or text lookups) for every episode of the given shows: just what a show card reports
    /// about the whole show, plus the rating the profile limit is checked against. One row per episode file.
    /// </summary>
    internal async Task<IReadOnlyList<DisplayWorkRow>> LoadTvEpisodeSkeletonAsync(IReadOnlyCollection<Guid> rootIds, CancellationToken ct)
    {
        if (rootIds.Count == 0)
        {
            return [];
        }

        using var conn = _db.CreateConnection();
        return (await DisplayWorkProjectionReadRepository.QueryTvEpisodeSkeletonAsync(conn, rootIds, ct)).ToList();
    }

    internal async Task<IReadOnlyList<DisplayWorkRow>> LoadAlbumTrackRowsAsync(IReadOnlySet<Guid> roots, CancellationToken ct)
    {
        var tracks = await new CollectionBrowseReadRepository(_db).ReadReadyMusicWorkIdsAsync(ct, roots);
        using var conn = _db.CreateConnection();
        return DisplayWorkProjectionReadRepository.QueryTrackRows(conn, tracks, ct).ToList();
    }

    internal async Task<IReadOnlyList<DisplayWorkRow>> LoadPageRowsAsync(Guid id, DetailRowScope scope, CancellationToken ct,
        IReadOnlyCollection<Guid>? memberIds = null)
    {
        using var conn = _db.CreateConnection();
        if (scope == DetailRowScope.Season)
        {
            // A season opens the whole show, including its other seasons. Follow merged season addresses.
            var show = await DetailWorkReadRepository.FindTvSeasonShowIdAsync(conn, WorkRedirects.Resolve(conn, id), ct);
            if (show is null)
            {
                return [];
            }

            id = show.Value;
        }
        var personAssets = scope == DetailRowScope.Item
            ? await DisplayWorkProjectionReadRepository.LoadPersonAssetsAsync(conn, id, ct)
            : "[]";
        var rows = DisplayWorkProjectionReadRepository.QueryPageRows(
            conn, id, scope != DetailRowScope.Item, scope == DetailRowScope.Album, personAssets, ct, memberIds).ToList();
        foreach (var row in rows)
        {
            ResolveMemberArtwork(row);
        }
        return rows;
    }

    private static void ResolveMemberArtwork(DisplayWorkRow row)
    {
        row.CoverUrl = DisplayArtworkUrlResolver.Resolve(row.CoverUrl, row.AssetId, "cover", row.CoverState);
        row.SquareUrl = DisplayArtworkUrlResolver.Resolve(row.SquareUrl, row.AssetId, "square", row.SquareState);
        row.BannerUrl = DisplayArtworkUrlResolver.Resolve(row.BannerUrl, row.AssetId, "banner", row.BannerState);
        row.BackgroundUrl = DisplayArtworkUrlResolver.Resolve(row.BackgroundUrl, row.AssetId, "background", row.BackgroundState);
    }

    public async Task<IReadOnlyList<DisplayWorkRow>> LoadAsync(CancellationToken ct, int limit = int.MaxValue, Guid? detailId = null, DisplayRecentGroupFilter? groups = null, bool lean = false)
    {
        var startedAt = Stopwatch.GetTimestamp();
        using var conn = _db.CreateConnection();
        var personAssetIds = detailId.HasValue ? await DisplayWorkProjectionReadRepository.LoadPersonAssetsAsync(conn, detailId.Value, ct) : "[]";

        var rows = (await DisplayWorkProjectionReadRepository.QueryWorkRowsAsync(conn, limit, detailId, personAssetIds, groups?.RootIds, groups?.WorkIds, lean, ct)).ToList();
        var pseudonymNames = DisplayWorkProjectionReadRepository.QueryPseudonymNames(conn, ct)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hiddenLogos = MediaEngine.Storage.Artwork.ArtworkAssetRepository.HiddenLogos(conn);
        foreach (var row in rows)
        {
            row.Author = NormalizeContributorList(row.Author, pseudonymNames, preferCollectivePseudonym: true);
            row.Artist = NormalizeContributorList(row.Artist, pseudonymNames, preferCollectivePseudonym: false);
            row.Director = NormalizeContributorList(row.Director, pseudonymNames, preferCollectivePseudonym: false);
            ResolveMemberArtwork(row);
            row.LogoUrl = hiddenLogos.Contains(row.AssetId) || hiddenLogos.Contains(row.WorkId) || hiddenLogos.Contains(row.RootWorkId)
                ? null : DisplayArtworkUrlResolver.Resolve(row.LogoUrl, row.AssetId, "logo", row.LogoState);
            row.RootCoverUrl = DisplayArtworkUrlResolver.Resolve(row.RootCoverUrl, row.AssetId, "cover", row.RootCoverState);
            row.RootSquareUrl = DisplayArtworkUrlResolver.Resolve(row.RootSquareUrl, row.AssetId, "square", row.RootSquareState);
            row.RootBannerUrl = DisplayArtworkUrlResolver.Resolve(row.RootBannerUrl, row.AssetId, "banner", row.RootBannerState);
            row.RootBackgroundUrl = DisplayArtworkUrlResolver.Resolve(row.RootBackgroundUrl, row.AssetId, "background", row.RootBackgroundState);
            if (row.CollectionId is { } collection && hiddenLogos.Contains(collection))
            {
                row.CollectionLogoUrl = null;
            }

            row.RootLogoUrl = hiddenLogos.Contains(row.RootWorkId) ? null : DisplayArtworkUrlResolver.Resolve(row.RootLogoUrl, row.AssetId, "logo", row.RootLogoState);
        }

        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        PerformanceMetrics.DatabaseReadDurationMs.Record(
            elapsed.TotalMilliseconds,
            new KeyValuePair<string, object?>("operation", "display.works"));
        if (elapsed >= TimeSpan.FromSeconds(1))
        {
            _logger?.LogWarning(
                "Database read {Operation} took {ElapsedMs} ms with limit {Limit}, returned {ItemCount}",
                "display.works",
                elapsed.TotalMilliseconds,
                limit,
                rows.Count);
        }
        else
        {
            _logger?.LogDebug(
                "Database read {Operation} took {ElapsedMs} ms with limit {Limit}, returned {ItemCount}",
                "display.works",
                elapsed.TotalMilliseconds,
                limit,
                rows.Count);
        }

        return rows;
    }

    private static string? NormalizeContributorList(
        string? value,
        IReadOnlySet<string> pseudonymNames,
        bool preferCollectivePseudonym)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var names = value
            .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (preferCollectivePseudonym)
        {
            var pseudonyms = names.Where(pseudonymNames.Contains).ToList();
            if (pseudonyms.Count > 0)
            {
                names = pseudonyms;
            }
        }

        return string.Join("; ", names);
    }
}
