using MediaEngine.Contracts.Activity;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Display;

/// <summary>Manual copies and activity must use the same currently visible assets as the player.</summary>
internal sealed class PersonalReviewService(ReaderStatisticsRepository repository, TimeProvider clock)
{
    internal async Task<(PersonalReview? Review, bool Conflict)> UpdateAsync(
        Guid profile, ReviewAction action, IEnumerable<DisplayWorkRow> authorized, CancellationToken ct)
    {
        var visible = authorized
            .Where(row => SeriesMissingItemVisibility.PolicyKey(row.MediaType) != null)
            .ToArray();
        var assets = visible.DistinctBy(row => row.AssetId).ToDictionary(row => row.AssetId, row => row.WorkId);
        var titles = visible.DistinctBy(row => row.WorkId)
            .Select(row => new ReviewTitle(row.WorkId, row.Title, SeriesMissingItemVisibility.PolicyKey(row.MediaType)!))
            .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (action.Save is { } copy)
        {
            if (!titles.Any(t => t.WorkId == copy.WorkId))
            {
                return (null, false);
            }

            if (!await repository.SaveCopyAsync(profile, copy, clock.GetLocalNow(), ct))
            {
                return (null, true);
            }
        }
        else if (action.Options is { } options)
        {
            await repository.SaveReviewOptionsAsync(profile, options, ct);
        }

        return (repository.Review(profile, action.Year, titles, assets, clock.LocalTimeZone, ct), false);
    }
}
