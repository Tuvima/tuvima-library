using MediaEngine.Contracts.Universe;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.ReadServices;

/// <summary>
/// Builds what a Universe holds besides its Works: seven kinds of thing as rails of picture tiles, and the Timeline
/// (Universe contents spec WP5). Everything is limited to what the profile may see, and the spoiler rule that already
/// protects Characters now protects every kind (spec P7): a thing the profile has not reached is left out (only the
/// number is told), and one that cannot be placed is listed by name only. A thing added by hand has no Work to be
/// spoiled by, so it is always shown. Concepts show only when an approved Fandom Lore source exists for the Universe,
/// or when added by hand (spec P8).
/// </summary>
public sealed partial class UniverseContentsReadService(
    IFictionalEntityRepository entities,
    IEntityAssetRepository assets,
    IPluginLoreRepository pluginLore,
    IEntityRelationshipRepository relationships,
    CharacterSpoilerService spoilers,
    CharacterMediaReader media)
{
    /// <summary>Tiles sent per rail; the section's count still tells the full number.</summary>
    public const int MaxTilesPerSection = 40;

    /// <summary>The sections in the order the page shows them, with the screen name of each.</summary>
    internal static readonly IReadOnlyList<(string Key, string Label, string Kind)> SectionOrder =
    [
        ("characters", "Characters", FictionalEntityType.Character),
        ("factions", "Factions", FictionalEntityType.Organization),
        ("places", "Places", FictionalEntityType.Location),
        ("events", "Events", FictionalEntityType.Event),
        ("objects", "Objects", FictionalEntityType.Object),
        ("species", "Species", FictionalEntityType.Species),
        ("concepts", "Concepts", FictionalEntityType.Concept),
    ];

    /// <summary>Null when the Universe has nothing the profile may see.</summary>
    public async Task<UniverseContentsDto?> BuildAsync(
        string universeQid,
        IReadOnlySet<string> visibleWorkQids,
        Profile? profile,
        CancellationToken ct = default)
    {
        var all = await entities.GetByUniverseAsync(universeQid, ct).ConfigureAwait(false);
        if (all.Count == 0)
        {
            return null;
        }

        var classified = await ClassifyAsync(universeQid, all, visibleWorkQids, profile, ct).ConfigureAwait(false);
        var shown = classified.Shown;
        var hiddenCount = classified.HiddenCount;
        var visibleLinks = classified.VisibleLinks;
        var story = classified.View.Story;

        if (shown.Count == 0 && classified.Narration == null)
        {
            return null;
        }

        var pictures = await LoadPicturesAsync(shown.Select(item => item.Entity.Id), classified.UserLinks, ct).ConfigureAwait(false);

        var sections = new List<UniverseContentsSectionDto>();
        var rails = SectionOrder.Append(("mentions", "Mentioned only", FictionalEntityType.Character));
        foreach (var (key, label, kind) in rails)
        {
            var members = shown
                .Where(item => item.Entity.EntitySubType == kind && classified.ReferenceOnly.Contains(item.Entity.Id) == (key == "mentions"))
                .OrderBy(item => item.NoPlotDetails)
                .ThenBy(item => item.Entity.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (members.Count == 0)
            {
                continue;
            }

            sections.Add(new UniverseContentsSectionDto
            {
                Key = key,
                Label = label,
                Count = members.Count,
                Tiles = members.Take(MaxTilesPerSection).Select(item => ToTile(item.Entity, item.NoPlotDetails, pictures)).ToList(),
            });
        }

        // Timeline: Events always, plus any other thing whose story date is known. Hand-added things carry no dates.
        var candidates = new List<UniverseTimelineBuilder.Candidate>();
        foreach (var (entity, noPlot) in shown)
        {
            if (noPlot || entity.AddedByUser)
            {
                continue;
            }

            var own = visibleLinks[entity.Id].ToList();
            var storyYear = own
                .Select(link => UniverseTimelineBuilder.ParseYear(link.StartTime) ?? UniverseTimelineBuilder.ParseYear(link.NarrativeTimeIndex))
                .Where(year => year is not null)
                .Min();
            if (entity.EntitySubType != FictionalEntityType.Event && storyYear is null)
            {
                continue;
            }

            int? releaseYear = null;
            string? workLabel = null;
            foreach (var link in own)
            {
                foreach (var row in story.RowsFor(link.WorkQid))
                {
                    if (int.TryParse(row.Year, out var year) && (releaseYear is null || year < releaseYear))
                    {
                        releaseYear = year;
                        workLabel = story.Describe(link.WorkQid)?.Label;
                    }
                }
            }

            var sectionKey = SectionOrder.First(section => section.Kind == entity.EntitySubType).Key;
            pictures.TryGetValue(entity.Id, out var picture);
            candidates.Add(new UniverseTimelineBuilder.Candidate(
                entity.Id, entity.Label, sectionKey, picture?.PictureUrl, storyYear, releaseYear, workLabel));
        }

        return new UniverseContentsDto
        {
            Narration = classified.Narration,
            Sections = sections,
            Links = await LoadLinksAsync(sections, classified.View, ct).ConfigureAwait(false),
            Timeline = UniverseTimelineBuilder.Build(candidates),
            HiddenCount = hiddenCount,
        };
    }

    private async Task<IReadOnlyList<UniverseLinkDto>> LoadLinksAsync(
        List<UniverseContentsSectionDto> sections, CharacterSpoilerView view, CancellationToken ct)
    {
        var tiles = sections.Where(s => s.Key is "characters" or "objects" or "places")
            .SelectMany(s => s.Tiles)
            .Where(t => !t.NoPlotDetails && !t.AddedByUser && !string.IsNullOrWhiteSpace(t.Qid))
            .DistinctBy(t => t.Qid, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(t => t.Qid!, t => t.Id, StringComparer.OrdinalIgnoreCase);
        if (tiles.Count < 2)
        {
            return [];
        }

        // One bounded local read. Match the detail view's work and spoiler gates on both endpoints.
        var facts = await relationships.GetByUniverseAsync(tiles.Keys,
            [RelationshipType.Crew, RelationshipType.CrewOf, RelationshipType.Orbits,
                RelationshipType.LocatedIn, RelationshipType.PartOf], ct).ConfigureAwait(false);
        return facts.Where(edge => tiles.ContainsKey(edge.SubjectQid) && tiles.ContainsKey(edge.ObjectQid)
                && edge.SubjectQid != edge.ObjectQid
                && (string.IsNullOrEmpty(edge.ContextWorkQid) || view.Story.VisibleQids.Contains(edge.ContextWorkQid))
                && (view.Level == SpoilerLevel.Everything
                    || !edge.Qualifiers.Any(q => q.QualifierType == GraphQualifierType.SpoilerForWork)))
            .Select(edge => new UniverseLinkDto(tiles[edge.SubjectQid], tiles[edge.ObjectQid], edge.RelationshipTypeValue))
            .Distinct().ToList();
    }

    /// <summary>What a profile may see of a Universe's things: the ones shown (some by name only), how many are held back, and their visible appearances.</summary>
    private sealed record Classified(
        IReadOnlyList<(FictionalEntity Entity, bool NoPlotDetails)> Shown,
        int HiddenCount,
        ILookup<Guid, FictionalEntityWorkLink> VisibleLinks,
        IReadOnlyDictionary<Guid, FictionalEntityUserLinks> UserLinks,
        CharacterSpoilerView View,
        ILookup<Guid, CharacterMediaReader.Evidence> Local,
        HashSet<Guid> ReferenceOnly,
        NarrationCoverageDto? Narration);

    /// <summary>
    /// Applies the one visibility rule to every thing of a Universe: hand-hidden things are skipped, Concepts need Fandom Lore
    /// (unless added by hand), hand-added things are always shown, and everything else follows the spoiler rule.
    /// </summary>
    private async Task<Classified> ClassifyAsync(
        string universeQid,
        IReadOnlyList<FictionalEntity> all,
        IReadOnlySet<string> visibleWorkQids,
        Profile? profile,
        CancellationToken ct)
    {
        var allIds = all.Select(entity => entity.Id).ToList();
        var links = await entities.GetWorkLinksAsync(allIds, ct).ConfigureAwait(false);
        var visibleLinks = links.Where(link => visibleWorkQids.Contains(link.WorkQid)).ToLookup(link => link.FictionalEntityId);
        var userLinks = await entities.GetUserLinksAsync(allIds, ct).ConfigureAwait(false);
        var view = await spoilers.LoadAsync(profile, ct).ConfigureAwait(false);
        var scan = profile is null
            ? new CharacterMediaReader.ScanResult([], null)
            : await media.ReadAsync(universeQid, all, visibleWorkQids, view, profile.Id, ct).ConfigureAwait(false);
        var local = scan.Hits
            .Where(hit => view.Level == SpoilerLevel.Everything ||
                !links.Any(l => l.FictionalEntityId == hit.Person && !string.IsNullOrEmpty(l.SpoilerForWorkQid)))
            .ToLookup(hit => hit.Person);
        var showConcepts = (await pluginLore.GetApprovedSourcesAsync(universeQid, ct).ConfigureAwait(false)).Count > 0;

        var shown = new List<(FictionalEntity Entity, bool NoPlotDetails)>();
        var referenceOnly = new HashSet<Guid>();
        var hiddenCount = 0;
        foreach (var entity in all)
        {
            if (FictionalEntity.ReadableLabel(entity.Label) is null ||
                (userLinks.TryGetValue(entity.Id, out var mine) && mine.IsHidden))
            {
                continue;
            }

            if (entity.EntitySubType == FictionalEntityType.Concept && !showConcepts && !entity.AddedByUser)
            {
                continue;
            }

            if (entity.AddedByUser)
            {
                shown.Add((entity, false));
                continue;
            }

            var own = view.VisibleAppearances(visibleLinks[entity.Id].ToList(), entity.EntitySubType == FictionalEntityType.Character).ToList();
            if (own.Count == 0)
            {
                // A mention cannot unlock a character, a biography or a relationship.
                if (local[entity.Id].Any(hit => hit.Appears))
                {
                    shown.Add((entity, view.Level != SpoilerLevel.Everything));
                }
                else if (view.Level == SpoilerLevel.Everything && local.Contains(entity.Id))
                {
                    referenceOnly.Add(entity.Id);
                    shown.Add((entity, false));
                }
                continue;
            }

            switch (view.Evaluate(own))
            {
                case CharacterVisibility.Hidden:
                    hiddenCount++;
                    break;
                case CharacterVisibility.NoPlotDetails:
                    shown.Add((entity, true));
                    break;
                default:
                    shown.Add((entity, false));
                    break;
            }
        }

        return new Classified(shown, hiddenCount, visibleLinks, userLinks, view, local, referenceOnly, scan.Narration);
    }

    private static UniverseContentsTileDto ToTile(
        FictionalEntity entity,
        bool noPlotDetails,
        IReadOnlyDictionary<Guid, EntityPictures> pictures)
    {
        pictures.TryGetValue(entity.Id, out var picture);
        return new UniverseContentsTileDto
        {
            Id = entity.Id,
            Label = entity.Label,
            Qid = entity.AddedByUser ? null : entity.WikidataQid,
            PictureUrl = picture?.PictureUrl,
            PictureSource = picture?.PictureSource,
            LogoUrl = picture?.LogoUrl,
            AddedByUser = entity.AddedByUser,
            NoPlotDetails = noPlotDetails,
        };
    }

    private sealed record EntityPictures(string? PictureUrl, string? PictureSource, string? LogoUrl);

    private async Task<IReadOnlyDictionary<Guid, EntityPictures>> LoadPicturesAsync(IEnumerable<Guid> ids,
        IReadOnlyDictionary<Guid, FictionalEntityUserLinks> links, CancellationToken ct)
    {
        var rows = await assets.GetPreferredByEntitiesAsync(ids.Select(id => id.ToString()).ToList(), ct).ConfigureAwait(false);
        var result = new Dictionary<Guid, EntityPictures>();
        foreach (var group in rows.Where(row => Guid.TryParse(row.EntityId, out _)).GroupBy(row => Guid.Parse(row.EntityId)))
        {
            // Only pictures stored on this machine are addressed; nothing is fetched from a provider for the page.
            var available = links.TryGetValue(group.Key, out var mine) && mine.HideProviderArtwork
                ? group.Where(row => row.IsUserOverride)
                : group;
            var main = available.FirstOrDefault(row => row.AssetTypeValue == "CharacterPortrait" && !string.IsNullOrWhiteSpace(row.LocalImagePath));
            var logo = available.FirstOrDefault(row => row.AssetTypeValue == "Logo" && !string.IsNullOrWhiteSpace(row.LocalImagePath));
            if (main is null && logo is null)
            {
                continue;
            }

            result[group.Key] = new EntityPictures(
                main is null ? null : $"/stream/artwork/{main.Id:D}?size=m",
                main is null ? null : SourceOf(main),
                logo is null || (main?.IsUserOverride == true && !logo.IsUserOverride) ? null : $"/stream/artwork/{logo.Id:D}?size=m");
        }

        return result;
    }

    private static string SourceOf(EntityAsset asset)
    {
        if (asset.IsUserOverride)
        {
            return "you";
        }

        return asset.SourceProvider?.Contains("fandom", StringComparison.OrdinalIgnoreCase) == true ? "fandom" : "wikidata";
    }
}
