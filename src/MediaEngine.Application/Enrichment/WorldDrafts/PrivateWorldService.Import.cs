using System.Text.Json;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    // Keep only the chosen edition. Rollback changes the visible layer, never the high-water mark.
    private sealed record Snapshot(string World, long Revision, string Digest, string Key, string Pin,
        WorldMatch Match, SocialEntry[] Entries);
    private sealed record Installed(Snapshot Latest, Snapshot? Previous, bool RolledBack)
    {
        public Snapshot? Active => RolledBack ? Previous : Latest;
    }

    private static string Slot(WorldFile file) =>
        $"social/{Convert.ToHexString(file.Asset.ToByteArray(bigEndian: true))}/{Digest(new { file.Work, file.Edition, file.Hash, file.Library })}";

    private bool Trusted(Snapshot snapshot) =>
        SocialPackage.Pin(configuration, snapshot.Key) is { } pin && Digest(pin) == snapshot.Pin;

    private static IEnumerable<WorldMatch> Matches(SocialEntry entry, string media)
    {
        if (entry.Continuity.ToLowerInvariant() is "novel" or "novels" or "books" &&
            media is not ("Books" or "Audiobooks"))
        {
            yield break;
        }
        if (entry.Continuity.ToLowerInvariant() is "tv" or "television" && media != "TV")
        {
            yield break;
        }
        foreach (var edition in entry.EquivalentEditions.Prepend(entry.Edition))
        {
            yield return new(Digest(new { entry.Work, entry.Continuity, entry.Language, edition }),
                entry.Work, entry.Continuity, entry.Language, edition);
        }
    }

    private async Task<PrivateWorld?> ImportAsync(PrivateWorldStore store, WorldFile file, Guid owner,
        PrivateWorld view, WorldImport request, DateTimeOffset now, CancellationToken ct)
    {
        var name = Slot(file);
        var slot = store.GetSlot(owner, name);
        var installed = slot == null ? null : JsonSerializer.Deserialize<Installed>(slot.State);
        var last = installed?.Latest;
        var before = installed?.Active;
        var same = false;
        WorldMatch[] choices;
        Installed proposed;
        if (request.Rollback)
        {
            if (request.File != null || installed is not { RolledBack: false } ||
                installed.Previous is { } old && (!Trusted(old) || old.Entries.Any(x => !x.Current(now))))
            {
                return view with { Error = "Rollback" };
            }
            choices = [];
            proposed = installed with { RolledBack = true };
        }
        else
        {
            if (request.File == null)
            {
                return null;
            }
            var package = SocialPackage.Verify(request.File, configuration, now, out var digest, out var error);
            if (package == null)
            {
                return view with { Error = error };
            }
            if (last != null && (last.World != package.World || last.Revision > package.Revision ||
                last.Revision == package.Revision && last.Digest != digest))
            {
                return view with { Error = "Older" };
            }

            choices = last == null
                ? package.Entries.SelectMany(e => Matches(e, file.Media)).Distinct().ToArray()
                : [last.Match];
            if (choices.Length == 0)
            {
                return view with { Error = "Mismatch" };
            }
            var match = request.Match == null && choices.Length == 1 ? choices[0] :
                choices.SingleOrDefault(x => x.Id == request.Match);
            if (match == null && request.Match != null)
            {
                return view with { Error = "Mismatch" };
            }
            if (match == null)
            {
                return view with { Review = new(package.World, package.KeyId, package.Revision, digest, choices, [], [], [], null, false) };
            }

            var selected = package.Entries.Where(e => Matches(e, file.Media).Contains(match)).ToArray();
            var latest = new Snapshot(package.World, package.Revision, digest, package.KeyId,
                Digest(SocialPackage.Pin(configuration, package.KeyId)), match, selected);
            same = last?.Digest == digest && installed!.RolledBack == false && Trusted(last);
            // A withdrawal or a change in supporting sources must also apply to retained history.
            var removed = package.Removals.Select(x => x.Id).ToHashSet();
            var live = selected.ToDictionary(x => x.Id);
            var previous = before == null ? null : before with
            {
                Entries = before.Entries.Where(e => !removed.Contains(e.Id) && e.Current(now) &&
                    live.TryGetValue(e.Id, out var next) && e.Evidence.All(next.Evidence.Contains)).ToArray()
            };
            proposed = new(latest, previous, false);
        }

        var current = proposed.Active ?? proposed.Latest;
        var household = store.Household(owner, file);
        var shared = household?.Hash == file.Hash ? JsonSerializer.Deserialize<WorldChange[]>(household.State) : null;
        string[] Describe(Snapshot? s) => s == null || !Trusted(s) ? [] :
            s.Entries.Where(e => e.Current(now)).Select(e => e.Description).ToArray();
        var confirmation = Digest(new
        {
            owner,
            file,
            view.Version,
            imported = slot?.Version,
            sharedVersion = household?.Version,
            current.Digest,
            current.Match,
            request.Rollback
        });
        var review = new WorldReview(current.World, current.Key, current.Revision, current.Digest, choices,
            Describe(before), Describe(proposed.Active),
            [.. view.Links.Where(x => x.Forward).Select(x => $"{x.Name} · {x.Label} · {x.Target}"),
             .. (shared ?? []).Where(x => x.Reveal == null).Select(x => $"{x.Person} · {x.Role} · {x.Vessel}")],
            confirmation, same);
        if (!store.Unchanged)
        {
            return null;
        }
        if (request.Confirm == null || same)
        {
            return view with { Review = review };
        }
        if (request.Confirm != confirmation || proposed.Active is { } active && !Trusted(active))
        {
            return null;
        }
        var update = new WorldSlot(name, Guid.NewGuid().ToString("N"), JsonSerializer.Serialize(proposed));
        return await store.CommitAsync(owner, now.ToUnixTimeSeconds(), [update], ct)
            ? view with { Review = review with { Unchanged = true } } : null;
    }

    private (WorldChange[] Facts, LensMark[] Marks) Community(PrivateWorldStore store, WorldFile file,
        Guid owner, IReadOnlyList<WorldChange> personal, WorldChange[] household, SpoilerLevel level)
    {
        if (store.GetSlot(owner, Slot(file)) is not { } slot ||
            JsonSerializer.Deserialize<Installed>(slot.State)?.Active is not { } snapshot || !Trusted(snapshot))
        {
            return ([], []);
        }

        var local = Active(personal).Concat(household).Where(x => x.Relation == "Crew")
            .Select(x => (x.Person?.Trim().ToUpperInvariant(), x.Vessel?.Trim().ToUpperInvariant())).ToHashSet();
        var facts = new List<WorldChange>();
        var marks = new List<LensMark>();
        var now = DateTimeOffset.UtcNow;
        Guid Identity(string type, string name) => new(Convert.FromHexString(Digest(new { snapshot.World, snapshot.Match, type, name })[..32]));
        foreach (var entry in snapshot.Entries)
        {
            // A chapter label is context, never a measured page or playback position.
            if (!entry.Current(now) || entry.Spoiler != "opening" && level != SpoilerLevel.Everything)
            {
                continue;
            }
            if (entry.Kind == "bookmark")
            {
                marks.Add(new("World", $"{entry.Anchor} · {entry.Value} · {entry.Credit} · {entry.Citation}", null));
                continue;
            }
            if (local.Contains((entry.Person.Trim().ToUpperInvariant(), entry.Subject.Trim().ToUpperInvariant())))
            {
                continue;
            }
            var role = entry.Kind == "crew" ? "crew" : entry.Value.ToLowerInvariant().Replace(' ', '_');
            facts.Add(new()
            {
                Operation = entry.Id,
                Revision = entry.Revision,
                Person = entry.Person,
                Vessel = entry.Subject,
                Character = Identity("person", entry.Person),
                Craft = Identity("ship", entry.Subject),
                Kind = "spacecraft",
                Role = role,
                Citation = entry.Citation,
                Origin = WorldReview.Publisher,
                Accepted = entry.At.ToString("O")
            });
        }
        return ([.. facts], [.. marks]);
    }
}
