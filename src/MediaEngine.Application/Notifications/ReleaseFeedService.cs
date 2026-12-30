using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;
using MediaEngine.Storage.Display;

namespace MediaEngine.Application.Notifications;

/// <summary>Rebuild the profile's visible timeline before accepting a follow or advancing alert state.</summary>
internal sealed class ReleaseFeedService(ReleaseRepository repository, NotificationSettingsAccessor notifications,
    TimeProvider clock)
{
    internal async Task<ReleaseFeed?> RefreshAsync(Profile profile, ReleaseAction action,
        Func<Task<IEnumerable<DisplayWorkRow>>> authorized,
        Func<HashSet<Guid>, Task<List<CollectionManagementCatalogDto>>> visibleCollections,
        Func<Task<SpoilerLevel>> spoilerLevel, CancellationToken ct)
    {
        var id = profile.Id;
        var summary = action.Operation == "Summary";
        if (summary && !repository.Watches(id))
        {
            return ReleaseTimeline.Empty();
        }
        if (summary)
        {
            action = new("Refresh");
        }

        var works = (await authorized()).DistinctBy(item => item.WorkId).ToArray();
        var groups = await visibleCollections(works.Select(item => item.WorkId).ToHashSet());
        var evidence = repository.Sources(id, works.Select(w => w.AssetId),
            groups.Where(group => !group.Hidden).Select(group => group.Id),
            works.Select(w => w.UniverseQid).OfType<string>().Distinct(), ct);
        var now = clock.GetLocalNow();
        var level = await spoilerLevel();
        var source = ReleaseTimeline.Build(works, groups, evidence, profile.IsKidsProfile, level, DateOnly.FromDateTime(now.DateTime));
        if (ReleaseAlerts.Validate(source, action) is not { } changes)
        {
            return null;
        }
        var settings = await notifications.LoadAsync(ct);
        var feed = await repository.UpdateAsync(id, changes, (stored, previous) =>
            ReleaseAlerts.Project(source, action, changes, stored, previous, now, settings), ct);
        return summary ? feed with
        {
            Topics = [],
            Items = feed.Items.Where(item => item.Alert != null).ToArray(),
        } : feed;
    }
}
