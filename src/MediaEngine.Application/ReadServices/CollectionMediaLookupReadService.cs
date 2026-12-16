using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Domain.Entities;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Application.ReadServices;

public sealed class CollectionMediaLookupReadService(IDatabaseConnection db) : ICollectionMediaLookupReadService
{
    private readonly CollectionMediaLookupReadRepository _reads = new(db);

    public async Task<List<CollectionResolvedItemDto>> ResolveMetadataAsync(
        IReadOnlyList<Guid> workIds,
        CancellationToken ct)
    {
        if (workIds.Count == 0)
        {
            return [];
        }

        var rows = await _reads.ReadResolvedMetadataAsync(workIds, ct).ConfigureAwait(false);

        var byId = rows.ToDictionary(row => row.WorkId);
        return workIds.Where(byId.ContainsKey).Select(workId =>
        {
            var row = byId[workId];
            return new CollectionResolvedItemDto
            {
                EntityId = row.WorkId,
                FormatIdentity = row.FormatIdentity,
                Title = row.Title,
                Creator = row.Creator,
                MediaType = row.MediaType,
                CoverUrl = row.CoverAssetId.HasValue
                    ? $"/stream/artwork/{row.CoverAssetId.Value:D}"
                    : !string.IsNullOrWhiteSpace(row.CoverUrl)
                        ? row.CoverUrl
                        : row.AssetId.HasValue ? $"/stream/{row.AssetId.Value:D}/cover" : null,
                Year = row.Year,
            };
        }).ToList();
    }

    public async Task<Dictionary<string, int>> CountMediaTypesAsync(
        IReadOnlyList<Guid> workIds,
        CancellationToken ct)
    {
        if (workIds.Count == 0)
        {
            return [];
        }

        var rows = await _reads.ReadMediaTypeCountsAsync(workIds, ct).ConfigureAwait(false);

        return rows.ToDictionary(
            row => row.MediaType,
            row => checked((int)row.ItemCount),
            StringComparer.OrdinalIgnoreCase);
    }

    public async Task<List<CollectionMediaLookupDto>> LookupAsync(
        string? query,
        string? mediaTypes,
        IReadOnlySet<Guid> existingWorkIds,
        IReadOnlySet<Guid> allowedWorkIds,
        int? offset,
        int? limit,
        CancellationToken ct)
    {
        if (allowedWorkIds.Count == 0)
        {
            return [];
        }

        var take = Math.Clamp(limit ?? 24, 1, 100);
        var skip = Math.Max(0, offset ?? 0);
        var normalizedQuery = (query ?? string.Empty).Trim();
        var searchLike = string.IsNullOrWhiteSpace(normalizedQuery) ? null : $"%{normalizedQuery}%";
        var requestedMediaTypes = (mediaTypes ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        var rows = await _reads.LookupAsync(searchLike, requestedMediaTypes, allowedWorkIds, take, skip, ct).ConfigureAwait(false);

        return rows
            .GroupBy(row => row.WorkId)
            .Select(group => group.First())
            .Select(row => new CollectionMediaLookupDto
            {
                WorkId = row.WorkId,
                Title = row.Title,
                Subtitle = BuildLookupSubtitle(row),
                Creator = row.Creator,
                MediaType = row.MediaType,
                Year = row.Year,
                ArtworkUrl = IsTvContainer(row.WorkKind, row.MediaType)
                ? row.RootArtworkUrl
                : !string.IsNullOrWhiteSpace(row.ArtworkUrl)
                    ? row.ArtworkUrl
                    : row.AssetId.HasValue ? $"/stream/{row.AssetId.Value}/cover" : null,
                ParentContext = BuildLookupParentContext(row),
                Route = BuildLookupRoute(row),
                AlreadyInCollection = existingWorkIds.Contains(row.WorkId),
            }).ToList();
    }

    public async Task<List<CollectionItemDto>> ResolveItemsAsync(
        Guid collectionId,
        IReadOnlyList<CollectionItem> items,
        CancellationToken ct,
        IReadOnlySet<Guid>? allowedWorkIds = null,
        bool songsAreMembers = false)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var rows = await _reads.ResolveItemsAsync(collectionId, items, allowedWorkIds, songsAreMembers, ct).ConfigureAwait(false);

        return rows
            .GroupBy(row => row.WorkId)
            .Select(group => group.OrderBy(row => row.SortOrder).First())
            .Select(row => new CollectionItemDto
            {
                Id = Guid.ParseExact(row.ItemId, "D"),
                WorkId = row.WorkId,
                Title = row.Title,
                Creator = row.Creator,
                MediaType = row.MediaType,
                CoverUrl = row.CoverAssetId.HasValue
                ? $"/stream/artwork/{row.CoverAssetId.Value:D}"
                : !string.IsNullOrWhiteSpace(row.CoverUrl)
                    ? row.CoverUrl
                    : row.AssetId.HasValue ? $"/stream/{row.AssetId.Value:D}/cover" : null,
                SortOrder = row.SortOrder,
                DetailRoute = BuildResolvedItemRoute(row),
                AssetId = row.AssetId,
            }).ToList();
    }

    private static bool IsTvContainer(string? workKind, string mediaType) =>
        string.Equals(workKind, "parent", StringComparison.OrdinalIgnoreCase)
        && mediaType.Contains("TV", StringComparison.OrdinalIgnoreCase);

    private static string BuildResolvedItemRoute(ResolvedCollectionItemRow row)
    {
        if (IsTvContainer(row.WorkKind, row.MediaType))
        {
            return $"/details/tvshow/{row.WorkId:D}?context=watch";
        }

        if (string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase)
            && row.MediaType.Contains("Music", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/musicalbum/{row.WorkId:D}?context=listen";
        }

        var context = row.MediaType.Contains("TV", StringComparison.OrdinalIgnoreCase)
                      || row.MediaType.Contains("movie", StringComparison.OrdinalIgnoreCase)
            ? "watch"
            : row.MediaType.Contains("music", StringComparison.OrdinalIgnoreCase)
              || row.MediaType.Contains("audio", StringComparison.OrdinalIgnoreCase)
                ? "listen"
                : row.MediaType.Contains("comic", StringComparison.OrdinalIgnoreCase)
                    ? "comics"
                    : "read";
        return $"/details/work/{row.WorkId:D}?context={context}";
    }

    private static string? BuildLookupSubtitle(CollectionMediaLookupRow row)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.Creator))
        {
            parts.Add(row.Creator);
        }

        if (!string.IsNullOrWhiteSpace(row.Year))
        {
            parts.Add(row.Year);
        }

        if (!string.IsNullOrWhiteSpace(row.MediaType))
        {
            parts.Add(row.MediaType);
        }

        return parts.Count == 0 ? null : string.Join(" | ", parts);
    }

    private static string? BuildLookupParentContext(CollectionMediaLookupRow row)
    {
        if (string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase))
        {
            return row.MediaType.Contains("Music", StringComparison.OrdinalIgnoreCase) ? "Album"
                : row.MediaType.Contains("TV", StringComparison.OrdinalIgnoreCase) ? "Series"
                : row.MediaType.Contains("comic", StringComparison.OrdinalIgnoreCase) ? "Series"
                : row.MediaType.Contains("book", StringComparison.OrdinalIgnoreCase) ? "Series"
                : "Container";
        }

        if (row.MediaType.Contains("TV", StringComparison.OrdinalIgnoreCase))
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(row.ShowName))
            {
                parts.Add(row.ShowName);
            }

            if (!string.IsNullOrWhiteSpace(row.SeasonNumber))
            {
                parts.Add($"Season {row.SeasonNumber}");
            }

            return parts.Count == 0 ? null : string.Join(" / ", parts);
        }

        if (row.MediaType.Contains("Music", StringComparison.OrdinalIgnoreCase))
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(row.Artist))
            {
                parts.Add(row.Artist);
            }

            if (!string.IsNullOrWhiteSpace(row.Album))
            {
                parts.Add(row.Album);
            }

            return parts.Count == 0 ? null : string.Join(" / ", parts);
        }

        return null;
    }

    private static string BuildLookupRoute(CollectionMediaLookupRow row)
    {
        if (string.Equals(row.WorkKind, "parent", StringComparison.OrdinalIgnoreCase))
        {
            if (row.MediaType.Contains("TV", StringComparison.OrdinalIgnoreCase))
            {
                return $"/details/tvshow/{row.WorkId:D}?context=watch";
            }

            if (row.MediaType.Contains("Music", StringComparison.OrdinalIgnoreCase))
            {
                return $"/details/musicalbum/{row.WorkId:D}?context=listen";
            }

            if (row.MediaType.Contains("audio", StringComparison.OrdinalIgnoreCase))
            {
                return row.CollectionId.HasValue
                    ? $"/details/collection/{row.CollectionId.Value:D}?context=listen"
                    : "/listen/audiobooks?browse=series";
            }

            if (row.MediaType.Contains("comic", StringComparison.OrdinalIgnoreCase))
            {
                return row.CollectionId.HasValue
                    ? $"/details/comicseries/{row.CollectionId.Value:D}?context=comics"
                    : "/read/comics?browse=series";
            }

            if (row.MediaType.Contains("book", StringComparison.OrdinalIgnoreCase))
            {
                return row.CollectionId.HasValue
                    ? $"/details/bookseries/{row.CollectionId.Value:D}?context=read"
                    : "/read/books?browse=series";
            }
        }

        if (row.MediaType.Contains("TV", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/work/{row.WorkId:D}?context=watch";
        }

        if (row.MediaType.Contains("movie", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/work/{row.WorkId:D}?context=watch";
        }

        if (row.MediaType.Contains("music", StringComparison.OrdinalIgnoreCase))
        {
            return $"/listen/music?browse=songs&track={row.WorkId:D}";
        }

        if (row.MediaType.Contains("audio", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/work/{row.WorkId:D}?context=listen";
        }

        if (row.MediaType.Contains("comic", StringComparison.OrdinalIgnoreCase))
        {
            return $"/details/work/{row.WorkId:D}?context=comics";
        }

        return $"/details/work/{row.WorkId:D}?context=read";
    }
}
