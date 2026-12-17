using MediaEngine.Contracts.Details;

namespace MediaEngine.Web.Components.Details;

/// <summary>Keep the selected run separate from supplementary holdings.</summary>
public static class SeriesOwnedCount
{
    /// <summary>The owned titles of the numbered Series run, across all of its sections.</summary>
    public static int InRun(SequencePlacementViewModel placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return placement.Groups.Count > 0
            ? placement.Groups.Sum(group => group.OwnedCount)
            : OwnedEntries(placement.OrderedItems);
    }

    /// <summary>The owned titles listed as "Also in this world".</summary>
    public static int InAlsoInThisWorld(SequencePlacementViewModel placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return OwnedEntries(placement.AlsoInThisWorld);
    }

    /// <summary>The one total: the numbered run and "Also in this world" together.</summary>
    public static int Of(SequencePlacementViewModel placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var run = InRun(placement);
        // A wider server count is useful for a paged list only when all holdings belong to this scope.
        return placement.AlsoInThisWorld.Count == 0 ? Math.Max(placement.OwnedCount ?? 0, run) : run;
    }

    public static int KnownTotal(SequencePlacementViewModel placement)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var mainItems = placement.OrderedItems.Sum(Weight);
        var run = Math.Max(placement.TotalKnownItems ?? 0, mainItems);
        return Math.Max(run, Of(placement));
    }

    // An entry for one file that covers two episodes ("E19-20: A + B") stands for both: episodes count every episode a file covers.
    private static int Weight(SequenceItemViewModel item) => Math.Max(1, item.EpisodeCount);

    private static int OwnedEntries(IEnumerable<SequenceItemViewModel> items) => items.Where(item => item.IsOwned).Sum(Weight);
}
