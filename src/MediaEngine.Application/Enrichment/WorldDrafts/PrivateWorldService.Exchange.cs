using System.Text.Json;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    internal async Task<PrivateWorld?> BrowseAsync(Guid? title, Guid owner, Func<Guid, Task<bool>> access,
        SpoilerLevel level, CancellationToken ct)
    {
        using var store = new PrivateWorldStore(database);
        store.Observe();
        var sources = new List<MediaEngine.Contracts.Details.WorldSource>();
        WorldLink[] links = [];
        foreach (var file in store.Candidates(title, owner))
        {
            if (!Guid.TryParse(file.Library, out var library) || string.IsNullOrWhiteSpace(file.Hash) ||
                !await access(file.Asset) || await IngestionAvailability.IsUpdatingAsync(database, file.Work, ct))
            {
                continue;
            }

            var scope = new StoryAccount(owner, library, file.Work, file.Work);
            var share = store.Household(owner, file);
            var facts = share?.Hash == file.Hash ? JsonSerializer.Deserialize<WorldChange[]>(share.State) : null;
            var view = Lens(scope, file, store.Read(file, owner), facts ?? [], level, new(owner, file.Position));
            if (view.Links.Length == 0)
            {
                continue;
            }

            sources.Add(Source(file, true));
            if (title != null)
            {
                links = view.Links;
            }
        }
        if (!store.Unchanged)
        {
            return null;
        }

        return title != null && sources.Count == 1
            ? new("", sources[0].Asset, links, Sources: [.. sources])
            : new("", null, [], Sources: [.. sources]);
    }

    internal async Task<LensView?> LensAsync(Guid asset, LensRequest request, Func<Task<bool>> access,
        Func<Task<SpoilerLevel>> preference, CancellationToken ct, int recapAfterDays = 7,
        Func<Guid, string, string, Task<IReadOnlyList<BookParagraph>>>? loadBook = null,
        Func<Guid, Task<IReadOnlySet<Guid>>>? notebookCopies = null)
    {
        using var store = new PrivateWorldStore(database);
        store.Observe();
        if (!await access() || store.Resolve(asset, request.Profile) is not { } file || file.Asset != asset ||
            string.IsNullOrWhiteSpace(file.Hash) || !Guid.TryParse(file.Library, out var library) ||
            await IngestionAvailability.IsUpdatingAsync(database, file.Work, ct))
        {
            return null;
        }

        LensPosition? position = null;
        if (request.Source != null)
        {
            var resolved = ResolvePosition(store, file, request);
            if (resolved is null)
            {
                return null;
            }

            (request, position) = resolved.Value;
        }
        var level = await preference();
        var scope = new StoryAccount(request.Profile, library, file.Work, file.Work);
        var household = store.Household(request.Profile, file);
        var shared = household?.Hash == file.Hash ? JsonSerializer.Deserialize<WorldChange[]>(household.State) : null;
        var result = Lens(scope, file, store.Read(file, request.Profile), shared ?? [], level, request);
        var marks = store.Marks(file, request.Profile, request.Seconds is >= 0 ? request.Seconds : null,
            request.Page is > 0 ? request.Page : null, request.Locator);
        var events = result.Links.Where(x => x.Forward && x.Placement is { } p && (p.Kind switch
        {
            "time" => p.Position <= request.Seconds && p.Position > request.Seconds - 45,
            "page" => p.Position == request.Page,
            "text" => p.Locator != null && p.Locator == request.Locator,
            _ => false
        })).Select(x => new LensMark("World", x.Name, null));
        var book = await ReadBookAsync(store, file, request, level, loadBook, ct);
        if (book != null && (!await access() || await preference() != level))
        {
            return null;
        }
        var memory = request.Recall
            ? await MemoryAsync(store, file, request, level, result.Links, ct, book, notebookCopies) : null;
        var scene = SceneProjector.Read(store, file, request.Seconds, ct);
        // These facts have no passage or timestamp. They cannot establish an encounter,
        // appear in recap evidence or authorize a reveal in a protected profile.
        if (level == SpoilerLevel.Everything)
        {
            result = result with { Links = [.. result.Links, .. TitleLinks(file, store.TitleReferences(file))] };
        }
        if (book != null)
        {
            var known = result.Links.Where(x => x.Forward).Select(x => x.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            result = result with { Links = [.. result.Links, .. book.Links.Where(x => !known.Contains(x.Forward ? x.Target : x.Name))] };
        }
        var returning = recapAfterDays > 0 && store.Returning(file, request.Profile, recapAfterDays);
        return store.Unchanged ? result with
        {
            Work = file.Work,
            Memory = memory,
            Scene = scene,
            OfferRecap = returning && position is null,
            Position = position,
            Media = file.Media,
            Marks = marks.Select(x => new LensMark(x.Category, x.Label, x.Personal)).Concat(events).ToArray()
        } : null;
    }

    private static IEnumerable<WorldLink> TitleLinks(WorldFile file, IReadOnlyList<TitleReference> references)
    {
        foreach (var item in references.DistinctBy(x => (x.Field, x.Item)))
        {
            if (MediaEngine.Domain.Entities.FictionalEntity.ReadableLabel(item.Label) is not { } name)
            {
                continue;
            }
            var (relation, label, inverse, type) = item.Field switch
            {
                "characters" => ("Character", "Character", "Character in", "individual"),
                "narrative_location" => ("Setting", "Set in", "Setting of", "place"),
                "set_in_period" => ("Period", "Set during", "Period of", "period"),
                "main_subject" => ("Subject", "Subject", "Subject of", "topic"),
                "fictional_universe" => ("Universe", "Set in universe", "Universe of", "world"),
                "franchise" => ("Franchise", "Part of franchise", "Includes", "franchise"),
                "series" => ("Series", "Part of series", "Includes", "series"),
                "based_on" => ("BasedOn", "Based on", "Source for", "work"),
                "derivative_work" => ("DerivativeWork", "Has derivative work", "Derived from", "work"),
                "genre" => ("Genre", "Genre", "Genre of", "topic"),
                _ => throw new InvalidOperationException("Unsupported title reference."),
            };
            var id = MediaEngine.Domain.Services.Hashing.DeterministicGuid($"lens-title:{file.Work:N}:{item.Field}:{item.Item}");
            var entry = MediaEngine.Domain.Services.Hashing.DeterministicGuid($"lens-item:{file.Work:N}:{item.Item}");
            var source = $"Library metadata · Wikidata {item.Item}";
            yield return new(id, file.Work, file.Label, label, entry, name, "work", source, "", Relation: relation);
            yield return new(id, entry, name, inverse, file.Work, file.Label, type, source, "", false, relation);
        }
    }

    internal async Task<bool> CopyAsync(Guid asset, LensCopy copy, Func<Task<bool>> access, CancellationToken ct)
    {
        using var store = new PrivateWorldStore(database);
        store.Observe();
        if (!await access() || copy.Category is not ("Shared" or "World") ||
            copy.Category == "World" && copy.Recipient != copy.Profile ||
            copy.Category == "Shared" && (copy.Recipient == copy.Profile || !store.SameHousehold(copy.Profile, copy.Recipient)) ||
            !copy.Remove && !Valid(copy.Label, 80) ||
            store.Resolve(asset, copy.Profile) is not { } file || file.Asset != asset ||
            string.IsNullOrWhiteSpace(file.Hash) || await IngestionAvailability.IsUpdatingAsync(database, file.Work, ct))
        {
            return false;
        }

        return await store.CopyMarkAsync(file, copy.Profile, copy.Recipient, copy.Bookmark, copy.Category,
            copy.Label, copy.Remove, ct);
    }

    internal static LensView Lens(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> personal,
        WorldChange[] household, SpoilerLevel level, LensRequest request)
    {
        var position = level == SpoilerLevel.Everything ? 100 :
            request.Percent is >= 0 and <= 100 ? request.Percent : null;
        var copy = file with { Position = position };
        var now = DateTimeOffset.UtcNow;
        var own = Project(scope, copy, personal, now);
        var shared = Project(scope, copy, household, now);
        var links = own.Links.ToList();
        var entries = links.GroupBy(x => (x.Type, x.Name)).Where(g => g.DistinctBy(x => x.From).Count() == 1).ToDictionary(g => g.Key, g => g.First().From);
        var ids = shared.Links.DistinctBy(x => x.From).ToDictionary(x => x.From,
            x => entries.GetValueOrDefault((x.Type, x.Name), x.From));
        var overrides = links.Where(x => x.Forward).Select(x => (x.From, x.Relation, x.To)).ToHashSet();
        foreach (var link in shared.Links)
        {
            var from = ids[link.From];
            var to = ids[link.To];
            if (!overrides.Contains(link.Forward ? (from, link.Relation, to) : (to, link.Relation, from)))
            {
                links.Add(link with { From = from, To = to, Article = own.Links.FirstOrDefault(x => x.From == from)?.Article ?? link.Article });
            }
        }

        // A coarse percentage must not expose an anchored event beyond the actual page or timestamp.
        if (level != SpoilerLevel.Everything && (request.Seconds != null || request.Page != null || request.Locator != null))
        {
            var later = links.Where(link => link.Forward && link.Placement is { } placement && !Reached(placement, request))
                .Select(link => link.From).ToHashSet();
            links.RemoveAll(link => later.Contains(link.From) || later.Contains(link.To));
        }

        // A one-off reveal never joins the graph or changes its paths, names, or pictures.
        var hidden = Active(personal).Concat(household).Where(x => x.Relation != "Merge" &&
            x.Reveal.HasValue && !(position >= x.Reveal)).OrderBy(x => x.Reveal).ThenBy(x => x.Operation).Take(1).ToArray();
        var selected = hidden.FirstOrDefault(x => x.Operation == request.Reveal);
        var detail = selected == null ? null :
            selected.Relation == "Article" ? new WorldLink(selected.Operation, selected.Character!.Value,
                selected.Person!, "·", selected.Character.Value, selected.Vessel!, selected.Subject,
                selected.Citation!, selected.Accepted, Relation: "Article", Article: Article(selected)) : Project(scope, file with { Position = 100 },
            [selected with { Illustration = null, Origin = null }], now).Links.FirstOrDefault(x => x.Forward);
        return new(file.Label, SpoilerLevels.ToWire(level), links.ToArray(), hidden.Select(x => x.Operation).ToArray(), detail);
    }

    internal async Task<PrivateWorld?> TransferAsync(Guid asset, WorldTransfer transfer,
        Func<Task<Guid?>> authorize, CancellationToken ct)
    {
        using var store = new PrivateWorldStore(database);
        store.Observe();
        if (await authorize() is not Guid owner || store.Resolve(asset, owner) is not { } file ||
            file.Asset != asset || !Guid.TryParse(file.Library, out var library) || string.IsNullOrWhiteSpace(file.Hash) ||
            await IngestionAvailability.IsUpdatingAsync(database, file.Work, ct))
        {
            return null;
        }

        var scope = new StoryAccount(owner, library, file.Work, file.Work);
        var rows = store.Read(file, owner);
        var now = DateTimeOffset.UtcNow;
        var view = Project(scope, file, rows, now);
        if (transfer.Version != view.Version || !store.Unchanged)
        {
            return null;
        }

        if (transfer.Article is { } article)
        {
            if (transfer.Event != null || transfer.Import != null || transfer.Recipient != null ||
                transfer.Selection != null || transfer.Revision != null)
            {
                return null;
            }

            var change = WriteArticle(view, rows, article, now);
            return change != null && await store.AppendAsync(file, owner, change, ct) ? view : null;
        }

        if (transfer.Event is { } moment)
        {
            if (transfer.Import != null || transfer.Recipient != null || moment.Reveal is < 1 or > 100 ||
                moment.Participants is not { Length: <= 50 } || store.ReadAnchor(file, owner, moment.Bookmark) is not { } anchor)
            {
                return null;
            }

            var place = view.Links.FirstOrDefault(x => x.From == moment.Place);
            if (place == null || view.Links.Any(x => x.Name == moment.Name))
            {
                return null;
            }

            var facts = new List<PortableWorldFact>
            {
                new(moment.Name, "event", "TakesPlace", null, place.Name, place.Type, moment.Reference, moment.Reveal,
                    new(anchor.AnchorKind!, anchor.AnchorPosition, anchor.AnchorKind == "text" ? anchor.AnchorLocator : null))
            };
            foreach (var id in moment.Participants.Distinct())
            {
                var person = view.Links.FirstOrDefault(x => x.From == id);
                if (person == null)
                {
                    return null;
                }

                facts.Add(new(person.Name, person.Type, "Participates", null, moment.Name, "event", moment.Reference, moment.Reveal));
            }
            // Resolve the event just created within this transaction. Return only the original protected view.
            var staged = Stage(scope, file with { Position = 100 }, rows, facts.ToArray(), now, localEvent: true);
            if (staged != null && (staged[0].Craft != moment.Place || !moment.Participants.ToHashSet().SetEquals(staged.Skip(1).Select(x => x.Character!.Value))))
            {
                return null;
            }

            return staged != null && await store.AppendBatchAsync(file, owner, staged, ct) ? view : null;
        }

        if (transfer.Recipient is Guid recipient && transfer.Import == null)
        {
            if (!store.SameHousehold(owner, recipient))
            {
                return null;
            }

            if (transfer.Selection == null)
            {
                return new(store.Household(recipient, file)?.Version ?? "", null, []);
            }

            if (transfer.Selection.Length > 100 || transfer.Revision == null)
            {
                return null;
            }

            var facts = new List<WorldChange>();
            var ids = new Dictionary<Guid, Guid>();
            Guid Map(Guid id) => ids.TryGetValue(id, out var value) ? value : ids[id] = Guid.NewGuid();
            foreach (var id in transfer.Selection.Distinct())
            {
                var link = view.Links.FirstOrDefault(x => x.Id == id && x.Forward && x.Origin == null);
                if (link == null)
                {
                    return null;
                }

                facts.Add(new()
                {
                    Operation = Guid.NewGuid(),
                    Revision = facts.Count + 1,
                    Accepted = now.ToString("O"),
                    Character = Map(link.From),
                    Craft = Map(link.To),
                    Person = link.Name,
                    Vessel = link.Target,
                    Subject = link.Type,
                    Kind = view.Links.First(x => x.From == link.To).Type,
                    Role = link.Role ?? "",
                    Relation = link.Relation,
                    Citation = link.Reference,
                    Reveal = link.Reveal
                });
            }
            return await store.PublishAsync(recipient, file, transfer.Revision,
                facts.Count == 0 ? null : JsonSerializer.Serialize(facts), ct) ? view : null;
        }
        if (transfer.Recipient != null || transfer.Import is not { Facts.Length: > 0 and <= 100 } package)
        {
            return null;
        }

        var changes = ImportStory(scope, file, rows, package, now);
        return changes != null && await store.AppendBatchAsync(file, owner, changes, ct) ? view : null;
    }

    internal static List<WorldChange>? Stage(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> rows,
        PortableWorldFact[] facts, DateTimeOffset now, bool localEvent = false)
    {
        var all = rows.ToList();
        var view = Project(scope, file, rows, now);
        foreach (var fact in facts)
        {
            // Portable files carry no position proof. Only reviewed introductions can cross editions.
            if (fact == null || !localEvent && fact.Reveal != null || fact.Relation is "Merge" or "Article")
            {
                return null;
            }

            Guid? Find(string name, string type) => view.Links.FirstOrDefault(x => x.Name == name && x.Type == type)?.From;
            var edit = new CrewEdit(view.Version, Guid.NewGuid(), Character: Find(fact.Name, fact.Subject),
                Name: fact.Name, Craft: Find(fact.Target, fact.Type), Vessel: fact.Target, Type: fact.Type,
                Role: fact.Role, Reference: fact.Reference, Confirmed: true, Introduction: fact.Reveal == null, Reveal: fact.Reveal,
                Subject: fact.Subject, Relation: fact.Relation);
            view = Prepare(scope, file, all, edit, now, out var change);
            if (change == null)
            {
                return null;
            }

            if (fact.Placement is { } point)
            {
                if (!localEvent || fact.Relation != "TakesPlace" || fact.Reveal == null || !ValidPlacement(point, file.Media))
                {
                    return null;
                }
                change = change with { AnchorKind = point.Kind, AnchorPosition = point.Position, AnchorLocator = point.Locator };
            }
            all.Add(change);
        }
        return all.Skip(rows.Count).ToList();
    }
}
