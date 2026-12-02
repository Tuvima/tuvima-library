using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

/// <summary>
/// Reads, for a whole Needs Review list at once, the family each row's Work sits in and the pictures the Engine can really serve. Every
/// question is one batched query over the ids given (never one query per row): the asset to Work map, the climb up <c>parent_work_id</c> to
/// the top parent, the family titles, and which Works hold a cover.
/// </summary>
public sealed class NeedsReviewRowContextReadService(IDatabaseConnection db) : INeedsReviewRowContextReadService
{
    private readonly NeedsReviewRowContextReadRepository _reads = new(db);

    public Task<NeedsReviewRowContexts> ReadAsync(
        IReadOnlyCollection<Guid> assetIds, IReadOnlyCollection<Guid> workIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(assetIds);
        ArgumentNullException.ThrowIfNull(workIds);
        ct.ThrowIfCancellationRequested();
        if (assetIds.Count == 0 && workIds.Count == 0)
        {
            return Task.FromResult(NeedsReviewRowContexts.Empty);
        }

        var rows = _reads.Read(assetIds, workIds);
        var assetWorks = rows.AssetWorks;
        var tops = rows.Tops;
        var titles = rows.Titles;
        var covers = rows.Covers;

        NeedsReviewRowContext ForWork(Guid workId, string? coverUrl)
        {
            if (!tops.TryGetValue(workId, out var top))
            {
                return new NeedsReviewRowContext(workId, null, null, null, coverUrl);
            }

            // A top parent with no title is no family a person could name: the row shows on its own, like one with no parent.
            if (!titles.TryGetValue(top, out var title) || string.IsNullOrWhiteSpace(title))
            {
                return new NeedsReviewRowContext(workId, null, null, null, coverUrl);
            }

            var familyCover = covers.TryGetValue(top, out var cover) && cover.HasAny != 0 ? $"/stream/entity/work/{top:D}/cover" : null;
            return new NeedsReviewRowContext(workId, top, title, familyCover, coverUrl);
        }

        var byAsset = new Dictionary<Guid, NeedsReviewRowContext>();
        foreach (var row in assetWorks)
        {
            // The asset cover route serves the preferred cover of the file's cover owner: the Work itself for books, audiobooks and comics,
            // otherwise its top parent (an episode shows its show's picture). It serves from disk only, so require a saved copy.
            var owner = IsSelfScoped(row.MediaType) || !tops.TryGetValue(row.WorkId, out var top) ? row.WorkId : top;
            var coverUrl = covers.TryGetValue(owner, out var cover) && cover.HasLocal != 0 ? $"/stream/{row.AssetId:D}/cover" : null;
            byAsset[row.AssetId] = ForWork(row.WorkId, coverUrl);
        }

        var byWork = new Dictionary<Guid, NeedsReviewRowContext>();
        foreach (var workId in workIds.Distinct())
        {
            byWork[workId] = ForWork(workId, null);
        }

        return Task.FromResult(new NeedsReviewRowContexts { ByAsset = byAsset, ByWork = byWork });
    }

    // The same split the asset cover route makes (ArtworkOwnerResolver.ResolveArtworkOwnerEntityIdAsync).
    private static bool IsSelfScoped(string? mediaType) =>
        string.Equals(mediaType, "Books", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Audiobooks", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "Comics", StringComparison.OrdinalIgnoreCase);
}
