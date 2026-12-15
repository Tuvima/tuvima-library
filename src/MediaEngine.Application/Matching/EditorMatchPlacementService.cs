using System.Globalization;
using MediaEngine.Application.Libraries.Moves;
using MediaEngine.Contracts.Editing;
using MediaEngine.Contracts.Library;
using MediaEngine.Contracts.Matching;
using MediaEngine.Domain;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Matching;

/// <summary>
/// Works out, before anything is saved, where applying a match would put the item and its file (universal editor v5, D8): the album,
/// season or series the chosen record names, found among the places the Library already has, and whether the file sits in a Managed folder
/// that moves by itself. A match never creates a place. A Read-only or As-is folder never gets a file move; the match still applies there.
/// Reads only: the places and the previews are the Library move's own, so what the person is shown is what Save changes will do.
/// </summary>
public sealed class EditorMatchPlacementService(
    ILibraryMoveService moves,
    ILibraryMoveRepository moveItems,
    IItemCanonicalRepository items,
    IAutoOrganizeService organizer,
    ICanonicalValueRepository canonicals) : IEditorMatchPlacement
{
    /// <summary>Null when no such item is in the Library.</summary>
    public async Task<EditorMatchPlacementDto?> PlanAsync(
        Guid entityId, ItemCanonicalRetailCandidateDto candidate, LibraryMoveActor actor, LibraryMoveAccess canEdit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var context = await items.ResolveWorkAssetContextAsync(entityId, ct).ConfigureAwait(false);
        if (context is null)
        {
            return null;
        }

        var proposed = ProposedParentOf(candidate, context.MediaType);
        LibraryMoveDestination? current = null;
        LibraryMoveDestination? target = null;
        string? blocked = null;
        var music = string.Equals(context.MediaType, "Music", StringComparison.OrdinalIgnoreCase);
        if (proposed is not null)
        {
            var places = await moves.GetDestinationsAsync(entityId, PlaceQuery(proposed), canEdit, ct).ConfigureAwait(false);
            if (!places.IsSuccess)
            {
                blocked = places.Refusal!.Message;
            }
            else
            {
                current = places.Value!.CurrentDestination;
                if (music && candidate.BridgeIds.TryGetValue(BridgeIdKeys.MusicBrainzReleaseId, out var release))
                {
                    target = await ResolveReleaseAsync(release, canEdit, ct).ConfigureAwait(false);
                    if (target is null)
                    {
                        blocked = $"Could not identify one editable album for this release of {proposed.Label}. Check the album match first.";
                    }
                }
                else
                {
                    var matches = places.Value.Destinations.Where(place => IsSamePlace(proposed, place.Label, place.ParentLabel));
                    target = music ? matches.Take(2).ToList() switch { [var only] => only, _ => null } : matches.FirstOrDefault();
                }

                if (blocked is null && target is null && (current is null || !IsSamePlace(proposed, current.Label, current.ParentLabel)))
                {
                    blocked = $"There is no {proposed.Label} in your library yet, so it stays where it is.";
                }
            }
        }

        // The item moves only to a place other than the one it sits in; places are compared by id, never by their labels.
        if (target is not null && current is not null && target.Id == current.Id)
        {
            target = null;
        }

        var file = await PlanFileAsync(entityId, target, actor, canEdit, ct).ConfigureAwait(false);
        int? keeps = null;
        if (target is not null && current is not null)
        {
            var siblings = await moveItems.GetChildrenAsync(current.Id, ct).ConfigureAwait(false);
            keeps = Math.Max(0, siblings.Count(child => child.WorkId != entityId));
        }

        return new EditorMatchPlacementDto
        {
            AlbumUnresolved = music && blocked is not null,
            DestinationId = target?.Id,
            ParentLabel = target is null ? null : Describe(target),
            CurrentParentLabel = current is null ? null : Describe(current),
            CurrentParentId = current?.Id,
            CurrentParentKeeps = keeps,
            Position = target is not null && string.Equals(context.MediaType, "Music", StringComparison.OrdinalIgnoreCase) ? TrackNumberOf(candidate) : null,
            Managed = file.Managed,
            FromPath = file.From,
            ToPath = file.To,
            BlockedReason = blocked ?? file.Blocked,
        };
    }

    // A track can carry the same bridge as its parent. Only editable album works qualify,
    // including albums whose local title differs from the release or falls outside the first page.
    private async Task<LibraryMoveDestination?> ResolveReleaseAsync(string release, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        if (!Guid.TryParse(release, out var id))
        {
            return null;
        }

        var ids = await canonicals.FindByValueAsync(BridgeIdKeys.MusicBrainzReleaseId, id.ToString("D"), ct).ConfigureAwait(false);
        LibraryMoveDestination? found = null;
        foreach (var workId in ids.Distinct())
        {
            var info = await moveItems.GetDestinationAsync(workId, ct).ConfigureAwait(false);
            if (info is not { Kind: LibraryMoveKinds.Album } || !await canEdit(workId, LibraryMoveRight.Write, ct).ConfigureAwait(false))
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = new LibraryMoveDestination { Id = workId, Kind = info.Kind, Label = info.Label, ParentLabel = info.ParentLabel };
        }

        return found;
    }

    private sealed record FilePlan(bool Managed, string? From, string? To, string? Blocked);

    // Whether the item's file would follow: with a new place, the Library move's own preview says; otherwise the organiser's plan for the
    // file as it sits now. Only a Managed folder moves; any other folder keeps its file and says why.
    private async Task<FilePlan> PlanFileAsync(Guid entityId, LibraryMoveDestination? target, LibraryMoveActor actor, LibraryMoveAccess canEdit, CancellationToken ct)
    {
        if (target is not null)
        {
            var preview = await moves.PreviewAsync(
                new LibraryMovePreviewRequest { ItemIds = [entityId], DestinationId = target.Id }, actor, canEdit, ct).ConfigureAwait(false);
            var row = preview.IsSuccess ? preview.Value!.Rows.FirstOrDefault() : null;
            if (row is null)
            {
                return new FilePlan(false, null, null, preview.IsSuccess ? null : preview.Refusal!.Message);
            }

            return FilesCannotMove(row)
                ? new FilePlan(false, null, null, row.BlockedReason ?? row.FileNote)
                : new FilePlan(true, row.FileChange?.From, row.FileChange?.To, null);
        }

        var item = (await moveItems.GetItemsAsync([entityId], ct).ConfigureAwait(false)).FirstOrDefault();
        var assetId = item?.AssetIds.FirstOrDefault();
        if (assetId is not { } id || id == Guid.Empty)
        {
            return new FilePlan(false, null, null, null);
        }

        var plan = await organizer.PlanRefileAsync(id, null, ct).ConfigureAwait(false);
        return plan.Disposition switch
        {
            AssetRefileDisposition.Moves => new FilePlan(true, plan.CurrentPath, plan.TargetPath, null),
            // The file already has the right place; the match may still rename it once the new details are saved.
            AssetRefileDisposition.AlreadyFits => new FilePlan(true, null, null, null),
            _ => new FilePlan(false, null, null, plan.Reason),
        };
    }

    /// <summary>Whether a move preview says the file cannot move (a blocked reason, or a note with no file change).</summary>
    internal static bool FilesCannotMove(LibraryMovePreviewRow row) =>
        !string.IsNullOrWhiteSpace(row.BlockedReason) || (row.FileChange is null && !string.IsNullOrWhiteSpace(row.FileNote));

    private static string Describe(LibraryMoveDestination place) =>
        string.IsNullOrWhiteSpace(place.ParentLabel) ? place.Label : $"{place.Label} ({place.ParentLabel})";

    internal sealed record ProposedParent(string Label, string? ParentLabel);

    // The place a result names, in the words the Library's own places use: the album a song is on, "Season 2" of the show an episode is in,
    // the series a title is in. Null when the result names none.
    internal static ProposedParent? ProposedParentOf(ItemCanonicalRetailCandidateDto candidate, string mediaType)
    {
        if (string.Equals(mediaType, "Music", StringComparison.OrdinalIgnoreCase))
        {
            var album = Field(candidate, MetadataFieldConstants.Album);
            return album is null ? null : new ProposedParent(album, Field(candidate, MetadataFieldConstants.Artist));
        }

        if (string.Equals(mediaType, "TV", StringComparison.OrdinalIgnoreCase))
        {
            var show = Field(candidate, MetadataFieldConstants.ShowName);
            if (show is null)
            {
                return null;
            }

            var season = Field(candidate, MetadataFieldConstants.SeasonNumber);
            return season is not null && int.TryParse(season, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? new ProposedParent(number == 0 ? "Specials" : $"Season {number.ToString(CultureInfo.InvariantCulture)}", show)
                : new ProposedParent(show, null);
        }

        var series = Field(candidate, MetadataFieldConstants.Series);
        return series is null ? null : new ProposedParent(series, null);
    }

    // The track a song takes in the album it moves to: the chosen track's own number.
    private static int? TrackNumberOf(ItemCanonicalRetailCandidateDto candidate) =>
        int.TryParse(Field(candidate, MetadataFieldConstants.TrackNumber), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= EditSessionPosition.MaxNumber
            ? number
            : null;

    private static string PlaceQuery(ProposedParent proposed) =>
        proposed.Label.StartsWith("Season ", StringComparison.OrdinalIgnoreCase) || string.Equals(proposed.Label, "Specials", StringComparison.OrdinalIgnoreCase)
            ? proposed.ParentLabel ?? proposed.Label
            : proposed.Label;

    internal static bool IsSamePlace(ProposedParent proposed, string label, string? parentLabel)
    {
        var sameLabel = string.Equals(proposed.Label.Trim(), label.Trim(), StringComparison.OrdinalIgnoreCase)
                        || (string.Equals(proposed.Label, "Specials", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(label.Trim(), "Season 0", StringComparison.OrdinalIgnoreCase));
        return sameLabel
               && (proposed.ParentLabel is null
                   || parentLabel is null
                   || string.Equals(proposed.ParentLabel.Trim(), parentLabel.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static string? Field(ItemCanonicalRetailCandidateDto candidate, string key)
    {
        if (candidate.RequiredFields.TryGetValue(key, out var required) && !string.IsNullOrWhiteSpace(required))
        {
            return required.Trim();
        }

        return candidate.SuggestedFields.TryGetValue(key, out var suggested) && !string.IsNullOrWhiteSpace(suggested) ? suggested.Trim() : null;
    }
}
