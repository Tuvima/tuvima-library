using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Paging;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

/// <summary>
/// Owns the library work-feed projection, including hierarchy-aware metadata
/// fallback and managed artwork URLs. The endpoint remains an HTTP boundary.
/// </summary>
public sealed class LibraryWorkFeedReadService(IDatabaseConnection db) : ILibraryWorkFeedReadService
{
    private readonly LibraryWorkFeedReadRepository _reads = new(db);

    public async Task<PagedResponse<LibraryWorkListItemDto>> GetWorksAsync(
        PagedRequest page,
        CancellationToken ct = default,
        IReadOnlySet<Guid>? allowedWorkIds = null)
    {
        ct.ThrowIfCancellationRequested();
        var workRows = await _reads.ReadWorkRowsAsync(page.Limit, page.Offset, allowedWorkIds, ct).ConfigureAwait(false);

        if (workRows.Count == 0)
        {
            return new PagedResponse<LibraryWorkListItemDto>([], page.Offset, page.Limit, false);
        }

        var assetCanonicalValues = await LoadCanonicalValuesAsync(
            workRows.Select(row => row.AssetId),
            ct).ConfigureAwait(false);
        var rootCanonicalValues = await LoadCanonicalValuesAsync(
            workRows.Select(row => row.RootWorkId),
            ct).ConfigureAwait(false);
        var authorArrays = await LoadCanonicalArraysAsync(
            workRows.Select(row => row.RootWorkId),
            "author",
            ct).ConfigureAwait(false);

        // A song's artist is a multi-valued field, so it lives in the arrays, not the scalar values (issue 1315). Without it a song read
        // from here (a hand-made playlist, the player bar, Now playing) showed no artist.
        var artistArrays = await LoadCanonicalArraysAsync(
            workRows.SelectMany(row => new[] { row.AssetId, row.WorkId, row.RootWorkId }),
            "artist",
            ct).ConfigureAwait(false);

        var items = workRows.Select(row => ComposeItem(
            row,
            assetCanonicalValues,
            rootCanonicalValues,
            authorArrays,
            artistArrays)).ToList();
        return PagedResponse<LibraryWorkListItemDto>.FromPage(items, page);
    }

    private static LibraryWorkListItemDto ComposeItem(
        LibraryWorkFeedRow row,
        IReadOnlyDictionary<Guid, Dictionary<string, string>> assetCanonicalValues,
        IReadOnlyDictionary<Guid, Dictionary<string, string>> rootCanonicalValues,
        IReadOnlyDictionary<Guid, List<string>> authorArrays,
        IReadOnlyDictionary<Guid, List<string>> artistArrays)
    {
        assetCanonicalValues.TryGetValue(row.AssetId, out var assetValues);
        rootCanonicalValues.TryGetValue(row.RootWorkId, out var rootValues);

        var canonicalValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        MergeCanonicalValues(canonicalValues, assetValues, overwriteExisting: true);
        MergeCanonicalValues(canonicalValues, rootValues, overwriteExisting: false);

        if (!canonicalValues.ContainsKey("author")
            && authorArrays.TryGetValue(row.RootWorkId, out var authors)
            && authors.Count > 0)
        {
            canonicalValues["author"] = string.Join("; ", authors);
        }

        if (!canonicalValues.ContainsKey("artist"))
        {
            foreach (var entityId in new[] { row.AssetId, row.WorkId, row.RootWorkId })
            {
                if (artistArrays.TryGetValue(entityId, out var artists) && artists.Count > 0)
                {
                    canonicalValues["artist"] = string.Join("; ", artists);
                    break;
                }
            }
        }

        AddManagedArtworkFallback(canonicalValues, assetValues, rootValues, row.AssetId, "cover");
        AddManagedArtworkFallback(canonicalValues, assetValues, rootValues, row.AssetId, "background");
        AddManagedArtworkFallback(canonicalValues, assetValues, rootValues, row.AssetId, "banner");
        AddManagedArtworkFallback(canonicalValues, assetValues, rootValues, row.AssetId, "logo");

        return new LibraryWorkListItemDto
        {
            Id = row.WorkId,
            CollectionId = row.CollectionId,
            RootWorkId = row.RootWorkId,
            MediaType = row.MediaType,
            WorkKind = row.WorkKind,
            Ordinal = row.Ordinal,
            WikidataQid = GetCanonicalValue(canonicalValues, "wikidata_qid"),
            AssetId = row.AssetId,
            CreatedAt = row.FirstClaimedAt,
            CoverUrl = ResolveArtworkUrl(canonicalValues, assetValues, rootValues, row.AssetId, "cover"),
            BackgroundUrl = ResolveArtworkUrl(canonicalValues, assetValues, rootValues, row.AssetId, "background"),
            BannerUrl = ResolveArtworkUrl(canonicalValues, assetValues, rootValues, row.AssetId, "banner"),
            HeroUrl = null,
            LogoUrl = ResolveArtworkUrl(canonicalValues, assetValues, rootValues, row.AssetId, "logo"),
            CanonicalValues = canonicalValues,
        };
    }

    private async Task<Dictionary<Guid, Dictionary<string, string>>> LoadCanonicalValuesAsync(
        IEnumerable<Guid> entityIds,
        CancellationToken ct)
    {
        var rows = await _reads.LoadCanonicalValueRowsAsync(entityIds, ct).ConfigureAwait(false);

        return rows
            .GroupBy(row => row.EntityId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .GroupBy(row => row.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        keyGroup => keyGroup.Key,
                        keyGroup => keyGroup.Select(item => item.Value)
                            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty,
                        StringComparer.OrdinalIgnoreCase));
    }

    private async Task<Dictionary<Guid, List<string>>> LoadCanonicalArraysAsync(
        IEnumerable<Guid> entityIds,
        string key,
        CancellationToken ct)
    {
        var rows = await _reads.LoadCanonicalArrayRowsAsync(entityIds, key, ct).ConfigureAwait(false);

        return rows
            .GroupBy(row => row.EntityId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Where(row => !string.IsNullOrWhiteSpace(row.Value))
                    .OrderBy(row => row.Ordinal)
                    .Select(row => row.Value)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList());
    }

    private static void MergeCanonicalValues(
        IDictionary<string, string> target,
        IReadOnlyDictionary<string, string>? source,
        bool overwriteExisting)
    {
        if (source is null)
        {
            return;
        }

        foreach (var (key, value) in source)
        {
            if (!string.IsNullOrWhiteSpace(value) && (overwriteExisting || !target.ContainsKey(key)))
            {
                target[key] = value;
            }
        }
    }

    private static void AddManagedArtworkFallback(
        IDictionary<string, string> canonicalValues,
        IReadOnlyDictionary<string, string>? assetValues,
        IReadOnlyDictionary<string, string>? rootValues,
        Guid assetId,
        string routeSegment)
    {
        if (!canonicalValues.ContainsKey(routeSegment)
            && !canonicalValues.ContainsKey($"{routeSegment}_url")
            && HasPresentArtwork(assetValues, rootValues, $"{routeSegment}_state"))
        {
            canonicalValues[routeSegment] = $"/stream/{assetId}/{routeSegment}";
        }
    }

    private static bool HasPresentArtwork(
        IReadOnlyDictionary<string, string>? assetValues,
        IReadOnlyDictionary<string, string>? rootValues,
        string key) =>
        string.Equals(GetCanonicalValue(assetValues, key), "present", StringComparison.OrdinalIgnoreCase)
        || string.Equals(GetCanonicalValue(rootValues, key), "present", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveArtworkUrl(
        IReadOnlyDictionary<string, string> canonicalValues,
        IReadOnlyDictionary<string, string>? assetValues,
        IReadOnlyDictionary<string, string>? rootValues,
        Guid assetId,
        string routeSegment)
    {
        var canonical = GetCanonicalValue(canonicalValues, $"{routeSegment}_url")
            ?? GetCanonicalValue(canonicalValues, routeSegment);
        return !string.IsNullOrWhiteSpace(canonical)
            ? canonical
            : HasPresentArtwork(assetValues, rootValues, $"{routeSegment}_state")
                ? $"/stream/{assetId}/{routeSegment}"
                : null;
    }

    private static string? GetCanonicalValue(
        IReadOnlyDictionary<string, string>? values,
        string key) =>
        values is not null
        && values.TryGetValue(key, out var value)
        && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;
}
