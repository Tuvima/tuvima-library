using System.Text.Json;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class JourneyReadService : IJourneyReadService
{
    private readonly JourneyReadRepository _reads;

    public JourneyReadService(IDatabaseConnection db)
    {
        _reads = new JourneyReadRepository(db);
    }

    public Task<IReadOnlyList<JourneyItemResponse>> GetJourneyAsync(
        Guid userId,
        Guid? collectionId,
        int limit,
        CancellationToken ct) => GetAuthorizedJourneyAsync(userId, collectionId, null, limit, ct);

    public Task<IReadOnlyList<JourneyItemResponse>> GetAuthorizedJourneyAsync(
        Guid userId, Guid? collectionId, IReadOnlySet<Guid>? authorizedAssetIds, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var results = _reads.Read(userId, collectionId, authorizedAssetIds, limit).Select(Map).ToList();
        return Task.FromResult<IReadOnlyList<JourneyItemResponse>>(results);
    }

    private static JourneyItemResponse Map(JourneyRow row)
    {
        var extJson = row.ExtendedPropertiesJson;
        var extProps = string.IsNullOrEmpty(extJson)
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(extJson)
              ?? new Dictionary<string, string>();

        return new JourneyItemResponse(
            AssetId: row.AssetId,
            WorkId: row.WorkId,
            CollectionId: row.CollectionId,
            MediaType: row.MediaType,
            ProgressPct: row.ProgressPct,
            LastAccessed: DateTimeOffset.Parse(row.LastAccessed),
            ExtendedProperties: extProps,
            CollectionDisplayName: row.CollectionDisplayName,
            Title: row.Title ?? (row.CollectionDisplayName ?? "Untitled"),
            Author: row.Author,
            CoverUrl: row.CoverUrl,
            BackgroundUrl: row.BackgroundUrl,
            BannerUrl: row.BannerUrl,
            LogoUrl: row.LogoUrl,
            CoverWidthPx: row.CoverWidthPx,
            CoverHeightPx: row.CoverHeightPx,
            BackgroundWidthPx: row.BackgroundWidthPx,
            BackgroundHeightPx: row.BackgroundHeightPx,
            BannerWidthPx: row.BannerWidthPx,
            BannerHeightPx: row.BannerHeightPx,
            Narrator: row.Narrator,
            Series: row.Series,
            SeriesPosition: row.SeriesPosition,
            Description: row.Description,
            HeroUrl: null);
    }
}
