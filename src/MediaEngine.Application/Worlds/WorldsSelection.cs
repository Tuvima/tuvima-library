using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Enums;

namespace MediaEngine.Application.Worlds;

// DEC-581. Local prototype only. No registration, transport, automatic lookup or playback.
// A trusted local reader supplies freshly authorized copies and confirmed public mappings.
// Never populate references from raw claims, filenames or an incoming list of assets.
internal interface IWorldsLocalReader
{
    WorldsViewer? CurrentViewer();
    IEnumerable<WorldsCopy> AccessibleCopies(RequestAuthority authority, string reference);
}

internal sealed record WorldsViewer(RequestAuthority Authority, Guid? IndividualAdultOwnerId);
internal sealed record WorldsCopy(Work Work, Edition Edition, MediaAsset Asset, string WorkReference, string EditionReference);
internal sealed record LocalChoice(Guid WorkId, Guid EditionId, Guid AssetId);
internal sealed record WorldsLookup(string Medium, string Reference);

// A pending choice stays in the viewer's local session. A new choice is needed after
// cancellation, access loss or a profile switch. Only the two public fields may leave.
internal sealed class WorldsSelection
{
    private readonly WorldsViewer _viewer;
    private readonly LocalChoice _choice;
    private readonly WorldsLookup _lookup;
    private int _consumed;

    private WorldsSelection(WorldsViewer viewer, LocalChoice choice, WorldsLookup lookup) =>
        (_viewer, _choice, _lookup) = (viewer, choice, lookup);

    public static WorldsSelection? Preview(IWorldsLocalReader reader, LocalChoice choice, WorldsLookup lookup)
    {
        var viewer = reader.CurrentViewer();
        return Eligible(viewer) && Resolve(reader, viewer!, lookup).Contains(choice)
            ? new WorldsSelection(viewer!, choice, lookup) : null;
    }

    public WorldsLookup? Confirm(IWorldsLocalReader reader, bool approved)
    {
        if (Interlocked.Exchange(ref _consumed, 1) != 0 || !approved || reader.CurrentViewer() != _viewer)
        {
            return null;
        }
        return Resolve(reader, _viewer, _lookup).Contains(_choice) ? _lookup : null;
    }

    // Inbound links only offer local options. A restricted viewer can still use
    // ordinary Library access, but cannot initiate an outgoing lookup.
    public static IReadOnlyList<LocalChoice> Open(IWorldsLocalReader reader, WorldsLookup lookup) =>
        reader.CurrentViewer() is { } viewer ? Resolve(reader, viewer, lookup) : [];

    private static bool Eligible(WorldsViewer? viewer) =>
        viewer is { Authority.ActiveProfileIsRestricted: false, IndividualAdultOwnerId: { } owner }
        && owner == viewer.Authority.AccountId;

    private static IReadOnlyList<LocalChoice> Resolve(IWorldsLocalReader reader, WorldsViewer viewer, WorldsLookup lookup)
    {
        var authority = viewer.Authority;
        if (authority is not
            {
                PrincipalKind: PrincipalKind.Human, IsAuthenticated: true,
                HasHumanContext: true, AccountEnabled: true, ActiveProfileInUserHousehold: true
            }
            || string.IsNullOrWhiteSpace(lookup.Reference))
        {
            return [];
        }

        var media = lookup.Medium switch { "film" => MediaType.Movies, "book" => MediaType.Books, _ => MediaType.Unknown };
        if (media == MediaType.Unknown)
        {
            return [];
        }

        var choices = new HashSet<LocalChoice>();
        foreach (var (work, edition, asset, workReference, editionReference) in reader.AccessibleCopies(authority, lookup.Reference))
        {
            if (work.MediaType != media || work.Id == Guid.Empty || edition.Id == Guid.Empty || asset.Id == Guid.Empty
                || edition.WorkId != work.Id || asset.EditionId != edition.Id
                || !work.Editions.Contains(edition) || !edition.MediaAssets.Contains(asset)
                || (lookup.Reference != workReference && lookup.Reference != editionReference))
            {
                continue;
            }
            choices.Add(new LocalChoice(work.Id, edition.Id, asset.Id));
        }
        return reader.CurrentViewer() == viewer ? choices.ToArray() : [];
    }
}
