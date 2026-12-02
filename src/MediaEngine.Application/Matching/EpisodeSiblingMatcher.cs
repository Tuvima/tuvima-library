using System.Globalization;
using MediaEngine.Application.Libraries.Moves;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Providers.Services;

namespace MediaEngine.Application.Matching;

/// <summary>
/// "Match the other episodes in this season by number" (universal editor v3, WP4 and D4): once one episode is matched into a show, the
/// other episodes in its folder season take the same season of that show by their own episode numbers. A read says how many that is
/// (<see cref="PreviewAsync"/>); the edit session's <c>sibling_match</c> change does it (<see cref="ApplyAsync"/>) through the very write the
/// retail-match action uses, one episode at a time, never moving an episode out of its folder.
/// </summary>
public interface IEpisodeSiblingMatcher
{
    /// <summary>The other episodes of the item's folder season and the episode of the chosen season each would take. Null when the item is not a TV episode.</summary>
    Task<EpisodeSiblingMatchPreviewDto?> PreviewAsync(Guid entityId, string seriesId, int seasonNumber, LibraryMoveAccess canEdit, CancellationToken ct);

    /// <summary>The plain-English reason the match cannot be done, or null when it can.</summary>
    Task<string?> CheckAsync(Guid entityId, EpisodeSiblingMatchTarget target, LibraryMoveAccess canEdit, CancellationToken ct);

    /// <summary>Matches every other episode that has its number in the chosen season. Throws, naming how many were matched, when any fails.</summary>
    Task ApplyAsync(Guid entityId, EpisodeSiblingMatchTarget target, LibraryMoveAccess canEdit, CancellationToken ct);
}

/// <summary>The rules of the by-number match that need no provider, kept apart so they can be tested directly.</summary>
public static class EpisodeSiblingMatchPlan
{
    /// <summary>The most episodes one folder season is read for (a season longer than this is matched in the first part and the rest left).</summary>
    public const int MaxSiblings = 100;

    /// <summary>One other episode of the folder season, as the owned-children read says it.</summary>
    public sealed record Sibling(Guid EntityId, string SourceFileName, string? Number);

    /// <summary>
    /// Pairs each other episode that has an episode number of 1 or more with the episode of the chosen season that has the same number.
    /// An episode without a number is left out altogether (nothing to match it by); one whose number the season does not have is kept as
    /// a row that was not found, so the person sees why it is not counted. Season 0 is an ordinary, explicit season.
    /// </summary>
    public static IReadOnlyList<EpisodeSiblingMatchRowDto> Pair(
        Guid chosenEntityId,
        IEnumerable<Sibling> siblings,
        IReadOnlyDictionary<int, TvMatchBrowserEpisodeDto> seasonEpisodesByNumber)
    {
        var rows = new List<EpisodeSiblingMatchRowDto>();
        foreach (var sibling in siblings)
        {
            if (sibling.EntityId == chosenEntityId
                || !int.TryParse(sibling.Number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                || number < 1)
            {
                continue;
            }

            var found = seasonEpisodesByNumber.TryGetValue(number, out var target);
            rows.Add(new EpisodeSiblingMatchRowDto
            {
                EntityId = sibling.EntityId,
                SourceFileName = sibling.SourceFileName,
                EpisodeNumber = number,
                TargetEpisodeId = found ? target!.EpisodeId : null,
                TargetTitle = found ? target!.Title : null,
                Found = found,
            });
        }

        return rows.OrderBy(row => row.EpisodeNumber).ThenBy(row => row.SourceFileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The retail-match request for an episode of the chosen season: the same one the Match tool stages for a chosen episode.</summary>
    public static ReplaceRetailMatchRequestDto RequestFor(TvMatchBrowserEpisodeDto episode) => new()
    {
        TargetKind = "item",
        TargetFieldGroup = "show_episode",
        TargetScopeId = "episode",
        ProviderId = WellKnownProviders.Tvdb.ToString("D"),
        ProviderName = "tvdb",
        ProviderItemId = episode.EpisodeId,
        CoverUrl = episode.ImageUrl,
        RequiredFields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [MetadataFieldConstants.ShowName] = episode.ShowName,
            [MetadataFieldConstants.SeasonNumber] = episode.SeasonNumber.ToString(CultureInfo.InvariantCulture),
            [MetadataFieldConstants.EpisodeNumber] = episode.EpisodeNumber.ToString(CultureInfo.InvariantCulture),
            [MetadataFieldConstants.EpisodeTitle] = episode.Title,
        },
        BridgeIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [BridgeIdKeys.TvdbId] = episode.SeriesId,
            [BridgeIdKeys.TvdbEpisodeId] = episode.EpisodeId,
        },
    };
}
