using MediaEngine.Contracts.Details;
using MediaEngine.Web.Services.WatchTogether;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Web.Components.Details;

public partial class DetailPage
{
    // "Watch together…" in a film's or episode's "..." menu (watch-together spec D6). The Engine decides who may take part; the page only offers it
    // for something that plays: a film, an episode, or a video opened from Watch.

    private bool CanWatchTogether =>
        Model is not null
        && !_removed
        && Guid.TryParse(Model.Id, out _)
        && (Model.EntityType is DetailEntityType.Movie or DetailEntityType.TvEpisode
            || (Model.EntityType == DetailEntityType.Work && Model.PresentationContext == DetailPresentationContext.Watch));

    /// <summary>The "..." menu entries the page adds for what it is: a set's Export and Remove, and Watch together for something that plays.</summary>
    private IReadOnlyList<DetailAction>? MenuExtraActions
    {
        get
        {
            var set = SetMenuActions;
            if (!CanWatchTogether)
            {
                return set;
            }

            return set is null ? [WatchTogetherDetailAction.Action] : [.. set, WatchTogetherDetailAction.Action];
        }
    }

    private async Task OpenWatchTogetherAsync()
    {
        if (Model is null || !CanWatchTogether || !Guid.TryParse(Model.Id, out var workId)
            || Services.GetService<WatchTogetherLauncher>() is not { } launcher)
        {
            return;
        }

        await launcher.OpenAsync(workId, Model.Title);
    }
}
