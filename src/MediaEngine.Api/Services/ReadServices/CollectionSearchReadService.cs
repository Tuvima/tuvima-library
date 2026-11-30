using MediaEngine.Application.Services;
using MediaEngine.Contracts.Search;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class CollectionSearchReadService : ICollectionSearchReadService
{
    private readonly CollectionSearchReadRepository _reads;
    private readonly ISearchIndexRepository _searchIndex;

    public CollectionSearchReadService(IDatabaseConnection db, ISearchIndexRepository searchIndex)
    {
        _reads = new CollectionSearchReadRepository(db);
        _searchIndex = searchIndex;
    }

    public async Task<List<SearchResultDto>> SearchAsync(string? query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2)
        {
            return [];
        }

        var trimmed = query.Trim();
        var matchedWorkIds = await _searchIndex.SearchAsync(trimmed, 80, ct).ConfigureAwait(false);
        if (matchedWorkIds.Count == 0)
        {
            return [];
        }

        var rows = await _reads.ReadMatchesAsync(matchedWorkIds, ct).ConfigureAwait(false);

        return rows.Select(row => new SearchResultDto
        {
            WorkId = row.WorkId,
            CollectionId = row.CollectionId,
            Title = row.Title,
            Author = row.Author,
            MediaType = row.MediaType ?? string.Empty,
            CollectionDisplayName = row.CollectionDisplayName ?? string.Empty,
            Series = row.Series,
            SeriesPosition = row.SeriesPosition,
            ShowName = row.ShowName,
            SeasonNumber = row.SeasonNumber,
            EpisodeNumber = row.EpisodeNumber,
            CoverUrl = row.CoverUrl,
            Year = row.Year,
            Description = row.Description,
            Rating = row.Rating,
        }).ToList();
    }
}
