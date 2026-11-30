using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class WorkDetailReadService(IDatabaseConnection db) : IWorkDetailReadService
{
    private readonly WorkDetailReadRepository _reads = new(db);

    public async Task<WorkDetailDto?> GetAsync(Guid workId, CancellationToken ct = default)
    {
        var rows = await _reads.ReadAsync(workId, ct);
        if (rows is null)
        {
            return null;
        }

        var row = rows.Work;
        var work = new WorkDetailDto
        {
            Id = row.Id,
            CollectionId = row.CollectionId,
            ParentWorkId = row.ParentWorkId,
            MediaType = row.MediaType,
            WorkKind = row.WorkKind,
            Ordinal = row.Ordinal,
            IsCatalogOnly = row.IsCatalogOnly,
            WikidataQid = row.WikidataQid,
            CanonicalValues = ToCanonicalValues(rows.WorkValues).SelectMany(pair => pair.Value).ToList(),
        };

        var canonicalByEntity = ToCanonicalValues(rows.EditionAndAssetValues);
        var assetsByEdition = rows.Assets
            .GroupBy(asset => asset.EditionId)
            .ToDictionary(group => group.Key, group => group.Select(asset => new EditionAssetDto
            {
                Id = asset.Id,
                EditionId = asset.EditionId,
                FilePathRoot = asset.FilePathRoot,
                Status = asset.Status,
                CanonicalValues = canonicalByEntity.GetValueOrDefault(asset.Id) ?? [],
            }).ToList());

        work.Editions.AddRange(rows.Editions.Select(edition => new EditionDto
        {
            Id = edition.Id,
            WorkId = edition.WorkId,
            FormatLabel = edition.FormatLabel,
            WikidataQid = edition.WikidataQid,
            CanonicalValues = canonicalByEntity.GetValueOrDefault(edition.Id) ?? [],
            Assets = assetsByEdition.GetValueOrDefault(edition.Id) ?? [],
        }));

        return work;
    }

    private static Dictionary<Guid, List<CanonicalValueDto>> ToCanonicalValues(IReadOnlyList<WorkDetailCanonicalValueRow> rows) =>
        rows
            .GroupBy(row => row.EntityId)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => new CanonicalValueDto
                {
                    Key = row.Key,
                    Value = row.Value,
                    WinningProviderId = row.WinningProviderId?.ToString("D"),
                    LastScoredAt = row.LastScoredAt,
                }).ToList());
}
