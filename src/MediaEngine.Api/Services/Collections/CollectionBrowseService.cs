using MediaEngine.Api.Services.Display;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Paging;
using MediaEngine.Contracts.Search;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using static MediaEngine.Application.Collections.CollectionResponseFormatting;
using CollectionDto = MediaEngine.Contracts.Collections.CollectionDto;
using ParentCollectionDto = MediaEngine.Contracts.Collections.ParentCollectionDto;
using RelatedCollectionsResponse = MediaEngine.Contracts.Collections.RelatedCollectionsResponse;

namespace MediaEngine.Api.Services.Collections;

/// <summary>
/// Reads the collection lists and the links between collections (the whole list, search, parents, children and related ones),
/// leaving out every Work the viewer cannot see. Moved out of <c>CollectionEndpoints</c> unchanged (health pass WP19).
/// </summary>
internal sealed class CollectionBrowseService(
    ICollectionBrowseReadService browseReadService,
    ICollectionSearchReadService searchReadService,
    IDisplayProjectionReadService display,
    ICollectionRepository collectionRepo)
{
    public async Task<List<CollectionDto>> GetAllAsync(CancellationToken ct)
    {
        var collections = await browseReadService.GetAllAsync(ct);
        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        return collections
            .Select(collection => FilterCollection(collection, visibleWorkIds))
            .Where(collection => collection.Works.Count > 0)
            .ToList();
    }

    public async Task<List<SearchResultDto>> SearchAsync(string? q, CancellationToken ct)
    {
        var results = await searchReadService.SearchAsync(q, ct);
        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        return results.Where(result => visibleWorkIds.Contains(result.WorkId)).ToList();
    }

    public async Task<List<ParentCollectionDto>> GetParentsAsync(CancellationToken ct)
    {
        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var allCollections = (await collectionRepo.GetAllAsync(ct))
            .Where(collection => collection.Works.Any(work => visibleWorkIds.Contains(work.Id)))
            .ToList();

        var parentIds = allCollections
            .Where(h => h.ParentCollectionId.HasValue)
            .Select(h => h.ParentCollectionId!.Value)
            .Distinct()
            .ToHashSet();

        var parents = allCollections
            .Where(h => parentIds.Contains(h.Id))
            .Select(h =>
            {
                var children = allCollections.Where(c => c.ParentCollectionId == h.Id).ToList();
                // Aggregate media types across all works in child collections
                var mediaTypes = children
                    .SelectMany(c => c.Works)
                    .Where(work => visibleWorkIds.Contains(work.Id))
                    .Select(w => w.MediaType.ToString())
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(t => t)
                    .ToList();

                return new ParentCollectionDto
                {
                    Id = h.Id,
                    UniverseId = h.UniverseId,
                    DisplayName = h.DisplayName,
                    Description = h.Description,
                    WikidataQid = h.WikidataQid,
                    ParentCollectionId = null,
                    UniverseStatus = h.UniverseStatus.ToStorageValue(),
                    CreatedAt = h.CreatedAt,
                    ChildCollectionCount = children.Count,
                    MediaTypes = string.Join(", ", mediaTypes),
                    TotalWorks = children.Sum(c => c.Works.Count(work => visibleWorkIds.Contains(work.Id))),
                };
            })
            .OrderBy(h => h.DisplayName)
            .ToList();

        return parents;
    }

    public async Task<List<CollectionChildSummary>> GetChildrenAsync(Guid id, CancellationToken ct)
    {
        var children = await collectionRepo.GetChildCollectionsAsync(id, ct);
        var result = children.Select(h => new CollectionChildSummary(
            h.Id,
            h.DisplayName,
            h.ParentCollectionId,
            h.CreatedAt,
            h.UniverseStatus.ToStorageValue())).ToList();

        return result;
    }

    public async Task<CollectionOutcome<CollectionParentResponse>> GetParentAsync(Guid id, CancellationToken ct)
    {
        var collection = await collectionRepo.GetByIdAsync(id, ct);
        if (collection is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        if (!collection.ParentCollectionId.HasValue)
        {
            return new CollectionParentResponse(null);
        }

        var parent = await collectionRepo.GetByIdAsync(collection.ParentCollectionId.Value, ct);
        if (parent is null)
        {
            return new CollectionParentResponse(null);
        }

        return new CollectionParentResponse(
            new ParentCollectionSummary(
                parent.Id,
                parent.DisplayName,
                parent.CreatedAt,
                parent.UniverseStatus.ToStorageValue()));
    }

    public async Task<CollectionOutcome<RelatedCollectionsResponse>> GetRelatedAsync(Guid id, PagedRequest page, CancellationToken ct)
    {
        var visibleWorkIds = await display.LoadVisibleWorkIdsAsync(ct);
        var dtos = (await collectionRepo.GetAllAsync(ct))
            .Select(collection => FilterCollection(collection.ToContract(), visibleWorkIds))
            .Where(collection => collection.Works.Count > 0)
            .ToList();

        var target = dtos.FirstOrDefault(h => h.Id == id);
        if (target is null)
        {
            return CollectionOutcome.NotFound($"Collection '{id}' not found.");
        }

        int take = page.Limit;

        var targetSeries = GetCanonical(target.Works.FirstOrDefault(), "series");
        var targetAuthor = GetCanonical(target.Works.FirstOrDefault(), "author");
        var targetGenre = GetCanonical(target.Works.FirstOrDefault(), "genre");

        var result = new List<CollectionDto>();
        var seen = new HashSet<Guid> { id };
        string reason = string.Empty;
        string title = string.Empty;

        // Stage 1: same series
        if (!string.IsNullOrWhiteSpace(targetSeries))
        {
            var matches = dtos
                .Where(h => !seen.Contains(h.Id) &&
                       string.Equals(GetCanonical(h.Works.FirstOrDefault(), "series"),
                           targetSeries, StringComparison.OrdinalIgnoreCase))
                .Take(take)
                .ToList();
            if (matches.Count > 0)
            {
                result.AddRange(matches);
                matches.ForEach(h => seen.Add(h.Id));
                reason = "Same Series";
                title = $"More in {targetSeries}";
            }
        }

        // Stage 2: same author
        if (result.Count < take && !string.IsNullOrWhiteSpace(targetAuthor))
        {
            var matches = dtos
                .Where(h => !seen.Contains(h.Id) &&
                       string.Equals(GetCanonical(h.Works.FirstOrDefault(), "author"),
                           targetAuthor, StringComparison.OrdinalIgnoreCase))
                .Take(take - result.Count)
                .ToList();
            if (matches.Count > 0)
            {
                if (result.Count == 0) { reason = "Same Creator"; title = $"More by {targetAuthor}"; }
                result.AddRange(matches);
                matches.ForEach(h => seen.Add(h.Id));
            }
        }

        // Stage 3: same genre
        if (result.Count < take && !string.IsNullOrWhiteSpace(targetGenre))
        {
            var targetGenreFirst = targetGenre.Split(',', ';')[0].Trim();
            var matches = dtos
                .Where(h => !seen.Contains(h.Id) &&
                       (GetCanonical(h.Works.FirstOrDefault(), "genre") ?? string.Empty)
                           .Contains(targetGenreFirst, StringComparison.OrdinalIgnoreCase))
                .Take(take - result.Count)
                .ToList();
            if (matches.Count > 0)
            {
                if (result.Count == 0) { reason = "Shared Metadata"; title = $"More {targetGenreFirst}"; }
                result.AddRange(matches);
                matches.ForEach(h => seen.Add(h.Id));
            }
        }

        if (result.Count == 0)
        {
            title = "Related media";
        }

        return new RelatedCollectionsResponse
        {
            SectionTitle = title,
            Reason = reason,
            Collections = result,
        };
    }

    private static CollectionDto FilterCollection(
        CollectionDto collection,
        IReadOnlySet<Guid> visibleWorkIds) =>
        new()
        {
            Id = collection.Id,
            UniverseId = collection.UniverseId,
            DisplayName = collection.DisplayName,
            ParentCollectionId = collection.ParentCollectionId,
            UniverseStatus = collection.UniverseStatus,
            CreatedAt = collection.CreatedAt,
            Works = collection.Works.Where(work => visibleWorkIds.Contains(work.Id)).ToList(),
        };
}
