using System.Globalization;
using MediaEngine.Application.Libraries.Moves;
using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Providers.Services;

namespace MediaEngine.Application.Matching;

/// <summary>
/// "Re-match seasons and episodes" (universal editor v3, D8 item 3): once a show is matched to a different TheTVDB show, every episode the
/// library holds under it is matched again against the new show by its own season and episode number, through the very write the
/// retail-match action uses, never moving a file. An episode the new show has no slot for is not left quietly on the old show: it gets a
/// Needs Review item that says which slot was missing. Seasons need no match of their own, they follow the show and their episodes' numbers.
/// </summary>
public interface IShowChildRematcher
{
    /// <summary>How many episodes the re-match covers and how many the chosen show has a slot for. Null when the item is not a TV show.</summary>
    Task<ShowChildRematchPreviewDto?> PreviewAsync(Guid showEntityId, string seriesId, LibraryMoveAccess canEdit, CancellationToken ct);

    /// <summary>The plain-English reason the re-match cannot be done, or null when it can.</summary>
    Task<string?> CheckAsync(Guid showEntityId, ShowChildRematchTarget target, LibraryMoveAccess canEdit, CancellationToken ct);

    /// <summary>Matches each episode that has a slot and sends the rest to Needs Review. Throws, naming how many were matched, when a match fails.</summary>
    Task ApplyAsync(Guid showEntityId, ShowChildRematchTarget target, LibraryMoveAccess canEdit, CancellationToken ct);
}

/// <summary>The rules of the show re-match that need no provider, kept apart so they can be tested directly.</summary>
public static class ShowChildRematchPlan
{
    /// <summary>One episode the library holds under the show, as the owned-children read says it.</summary>
    public sealed record Child(Guid WorkId, Guid AssetId, string SourceFileName, int? Season, string? Number);

    internal sealed record Inventory(IReadOnlyList<Child> Children, bool Blocked);

    internal static async Task<Inventory?> ReadInventoryAsync(
        Func<int, Task<MediaEditorOwnedChildSearchEnvelope?>> readPage, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        var children = new List<Child>();
        var seen = new HashSet<(Guid Work, Guid Asset)>();
        int? expected = null;
        var blocked = false;
        for (var page = 1; ; page++)
        {
            var found = await readPage(page).ConfigureAwait(false);
            if (found is null)
            {
                return null;
            }

            expected ??= found.TotalCount;
            if (found.TotalCount != expected || found.Items.Count == 0 && seen.Count < expected)
            {
                return null;
            }

            foreach (var item in found.Items)
            {
                if (!seen.Add((item.WorkId, item.AssetId)))
                {
                    return null;
                }

                if (!await canEdit(item.WorkId, LibraryMoveRight.Match, ct).ConfigureAwait(false))
                {
                    blocked = true;
                    continue;
                }

                children.Add(new(item.WorkId, item.AssetId, item.SourceFileName, item.SeasonNumber, item.MatchedNumber));
            }
            if (seen.Count > expected)
            {
                return null;
            }

            if (seen.Count == expected)
            {
                return new Inventory(children, blocked);
            }
        }
    }

    /// <summary>One episode and the slot of the chosen show it takes (<see cref="Target"/> null when the show has none).</summary>
    public sealed record Row(Child Child, int Season, int Episode, TvMatchBrowserEpisodeDto? Target)
    {
        public bool Found => Target is not null;
    }

    /// <summary>
    /// Pairs each episode that has a season and an episode number of 1 or more with the chosen show's episode of the same numbers. An
    /// episode without both numbers is left out (nothing to match it by). Season 0 is an ordinary, explicit season.
    /// </summary>
    public static IReadOnlyList<Row> Pair(IEnumerable<Child> children, IReadOnlyDictionary<(int Season, int Episode), TvMatchBrowserEpisodeDto> slots)
    {
        var rows = new List<Row>();
        foreach (var child in children)
        {
            if (child.Season is not { } season || season < 0
                || !int.TryParse(child.Number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var episode)
                || episode < 1)
            {
                continue;
            }

            rows.Add(new Row(child, season, episode, slots.GetValueOrDefault((season, episode))));
        }

        return rows.OrderBy(row => row.Season).ThenBy(row => row.Episode).ThenBy(row => row.Child.SourceFileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The plain sentence on the Needs Review item of an episode the new show has no slot for.</summary>
    public static string MissingSlotDetail(string showName, int season, int episode) =>
        $"{showName} has no season {season.ToString(CultureInfo.InvariantCulture)} episode {episode.ToString(CultureInfo.InvariantCulture)}, so this episode could not be matched to it by number.";
}
