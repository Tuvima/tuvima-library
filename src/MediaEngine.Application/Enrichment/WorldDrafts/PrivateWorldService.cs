using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using MediaEngine.Contracts.Details;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using SkiaSharp;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService(IDatabaseConnection database,
    Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
{
    internal async Task<PrivateWorld?> ExecuteAsync(Guid? title, CrewEdit? edit,
        Func<Task<Guid?>> resolveOwner, Func<Guid, Task<bool>> canEdit, CancellationToken ct)
    {
        using var store = new PrivateWorldStore(database);
        store.Observe();
        if (await resolveOwner() is not Guid owner || title == null && edit != null)
        {
            return null;
        }

        var candidates = store.Candidates(title, owner);
        var allowed = new List<WorldFile>();
        foreach (var candidate in candidates)
        {
            if (Guid.TryParse(candidate.Library, out var libraryId) && libraryId != Guid.Empty &&
                await canEdit(candidate.Asset) && !await IngestionAvailability.IsUpdatingAsync(database, candidate.Work, ct))
            {
                allowed.Add(candidate);
            }
        }

        if (title == null || allowed.Count > 1)
        {
            if (edit != null)
            {
                return null;
            }

            var sources = new List<MediaEngine.Contracts.Details.WorldSource>();
            foreach (var source in allowed)
            {
                var account = new StoryAccount(owner, Guid.Parse(source.Library), source.Work, source.Work);
                var visible = Project(account, source, store.Read(source, owner), DateTimeOffset.UtcNow).Guide != null;
                if (visible || title != null)
                {
                    sources.Add(Source(source, visible));
                }
            }
            var repeats = sources.GroupBy(x => x.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            for (var i = 0; i < sources.Count; i++)
            {
                if (repeats.Contains(sources[i].Label))
                {
                    sources[i] = sources[i] with { Label = $"{sources[i].Label} · {sources[i].Asset.ToString("N")[..6]}" };
                }
            }
            return store.Unchanged ? new PrivateWorld("", null, [], Sources: sources.ToArray()) : null;
        }
        if (allowed.SingleOrDefault() is not { } file)
        {
            return null;
        }

        var library = Guid.Parse(file.Library);
        var rows = store.Read(file, owner);
        var scope = new StoryAccount(owner, library, file.Work, file.Work);
        var result = Prepare(scope, file, rows, edit, DateTimeOffset.UtcNow, out var change);
        if (change is null ? !store.Unchanged : !await store.AppendAsync(file, owner, change, ct))
        {
            return new PrivateWorld("", null, [], Error: "Refresh the title and compare your changes.");
        }
        return result with { Sources = [Source(file, result.Guide != null) with { CopyKey = PlacementKey(file) }], Rules = Rules };
    }

    private static MediaEngine.Contracts.Details.WorldSource Source(WorldFile file, bool visible) =>
        new(file.Asset, file.Label, visible, Work: file.Work);

    internal static readonly Dictionary<string, EntryClass> Types = WorldVocabulary.Sample.Current.ToDictionary(x => x.Type!);

    private static readonly WorldRule[] Rules = (from relation in Enum.GetValues<Relation>()
                                                 from a in Types.Values
                                                 from b in Types.Values
                                                 let label = WorldConnections.Describe(a, b, new(Guid.Empty, relation, Guid.Empty, relation == Relation.Crew ? "crew" : null))
                                                 where label != null
                                                 group (a, b) by (relation, label.Value.Item1) into pairs
                                                 select new WorldRule(pairs.Key.relation.ToString(), pairs.Key.Item2,
                                                     pairs.Select(x => x.a.Type!).Distinct().ToArray(), pairs.Select(x => x.b.Type!).Distinct().ToArray())).ToArray();

    // Decode only bounded user-supplied stills. Persist one metadata-free 2x thumbnail for a 48px slot.
    private static string? Thumbnail(string value)
    {
        if (value.Length > 1400000)
        {
            return null;
        }

        var buffer = new byte[1048576];
        if (!Convert.TryFromBase64String(value, buffer, out var length))
        {
            return null;
        }

        using var stream = new MemoryStream(buffer, 0, length);
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg)
            || codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096
            || codec.Info.Width * codec.Info.Height > 8000000)
        {
            return null;
        }

        using var image = SKBitmap.Decode(codec);
        if (image == null)
        {
            return null;
        }

        using var tile = new SKBitmap(96, 96);
        using var canvas = new SKCanvas(tile);
        var scale = 96f / Math.Max(image.Width, image.Height);
        var dx = (96 - image.Width * scale) / 2;
        var dy = (96 - image.Height * scale) / 2;
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(image, new SKRect(dx, dy, 96 - dx, 96 - dy), new SKSamplingOptions(SKFilterMode.Linear));
        using var data = tile.Encode(SKEncodedImageFormat.Png, 90);
        return data == null ? null : Convert.ToBase64String(data.ToArray());
    }

    private static string Digest<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static PrivateWorld Prepare(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> rows,
        CrewEdit? edit, DateTimeOffset now, out WorldChange? change)
    {
        change = null;
        var view = Project(scope, file, rows, now);
        if (edit == null)
        {
            return view;
        }

        var fingerprint = Digest(edit);
        var previous = rows.FirstOrDefault(r => r.Operation == edit.Operation);
        if (previous != null && previous.Fingerprint == fingerprint)
        {
            return view with { Receipt = previous.Operation };
        }

        if (previous != null || edit.Version != view.Version || edit.Operation == Guid.Empty)
        {
            return view with { Error = "This guide changed. Compare the current version before saving." };
        }

        var row = new WorldChange
        {
            Guide = rows.FirstOrDefault()?.Guide ?? Guid.NewGuid(),
            Operation = edit.Operation,
            Revision = (rows.LastOrDefault()?.Revision ?? 0) + 1,
            Accepted = now.ToString("O"),
            Fingerprint = fingerprint,
            Reverses = edit.Undo
        };
        if (edit.Undo is Guid undo)
        {
            if (!view.Links.Any(x => x.Id == undo || x.Article?.Id == undo) && view.Joins?.Any(x => x.Id == undo) != true)
            {
                return view with { Error = "Change unavailable." };
            }
        }
        else
        {
            var join = edit.Relation == "Merge";
            if (!edit.Confirmed || !Valid(edit.Name, 80) || !Valid(edit.Vessel, 80) || !Valid(edit.Reference, 160) ||
                edit.Type == null || edit.Subject == null || !Types.TryGetValue(edit.Subject, out var a) ||
                !Types.TryGetValue(edit.Type, out var b) || !(edit.Introduction ? edit.Reveal == null : edit.Reveal is >= 1 and <= 100) ||
                edit.Character != null && edit.Character == edit.Craft ||
                (join ? edit.Character == null || edit.Craft == null || a != b || edit.Replace != null ||
                        edit.Illustration != null || view.Links.Any(x => x.From == edit.Character && x.To == edit.Craft) ||
                        view.Joins!.Any(x => x.Into == edit.Character || x.Into == edit.Craft)
                    : !Enum.TryParse<Relation>(edit.Relation, out var relation) || relation.ToString() != edit.Relation ||
                        WorldConnections.Describe(a, b, new(Guid.Empty, relation, Guid.Empty, edit.Role)) == null))
            {
                return view with { Error = "Check the entry types, connection, source and visibility." };
            }

            if (!Matches(view.Links, edit.Character, edit.Name!, edit.Subject) ||
                !Matches(view.Links, edit.Craft, edit.Vessel!, edit.Type) ||
                edit.Character == null && edit.Craft == null && edit.Name!.Trim().Equals(edit.Vessel!.Trim(), StringComparison.OrdinalIgnoreCase) ||
                edit.Replace is Guid replace && !view.Links.Any(x => x.Id == replace))
            {
                return view with { Error = "Select the existing entry or use a distinct name. Check the change is still available." };
            }
            var picture = edit.Illustration == null ? null : Thumbnail(edit.Illustration);
            if (edit.Illustration != null && picture == null)
            {
                return view with { Error = "Choose a smaller PNG or JPEG illustration." };
            }

            row = row with
            {
                Character = edit.Character ?? Guid.NewGuid(),
                Craft = edit.Craft ?? Guid.NewGuid(),
                Person = edit.Name!.Trim(),
                Vessel = edit.Vessel!.Trim(),
                Role = edit.Role ?? "",
                Subject = edit.Subject,
                Relation = edit.Relation,
                Illustration = picture,
                Replaces = edit.Replace?.ToString(),
                Kind = edit.Type,
                Citation = edit.Reference!.Trim(),
                Reveal = edit.Reveal
            };
            if (view.Links.Any(x => x.From == row.Character && x.To == row.Craft && x.Id != edit.Replace &&
                (x.Forward || x.Relation is "Sibling" or "Partner") && x.Relation == edit.Relation && x.Role == edit.Role && x.Reference == row.Citation))
            {
                return view with { Error = "This connection already has that reference." };
            }
        }
        change = row;
        return Project(scope, file, [.. rows, row], now) with { Receipt = row.Operation };
    }

    private static bool Valid(string? value, int length) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);

    private static bool Matches(WorldLink[] options, Guid? selected, string name, string kind) =>
        selected == null ? !options.Any(x => string.Equals(x.Name.Normalize(), name.Trim().Normalize(), StringComparison.OrdinalIgnoreCase))
            : options.Any(x => x.From == selected && x.Name == name.Trim() && x.Type == kind);

    private static PrivateWorld Project(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> rows, DateTimeOffset now)
    {
        var current = Active(rows).Where(row => row.Reveal == null || file.Position is >= 0 and <= 100 && file.Position >= row.Reveal).ToArray();
        var live = current.Where(x => x.Relation is not ("Merge" or "Article")).ToArray();
        var entries = live.SelectMany(x => new[]
        {
            new GuideEntry(x.Character!.Value, scope, Types[x.Subject], x.Person!),
            new GuideEntry(x.Craft!.Value, scope, Types[x.Kind!], x.Vessel!)
        }).DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        var position = file.Position is >= 0 and <= 100 ? (long?)file.Position : null;
        var reader = new ReaderView(scope, file.Edition, position, now, entries.Keys.ToFrozenSet());
        var ids = new WorldIdentities(scope, entries.Values);
        var joins = new List<WorldJoin>();
        foreach (var row in current.Where(x => x.Relation == "Merge"))
        {
            var from = row.Character!.Value;
            var into = row.Craft!.Value;
            if (ids.Merge(from, into, ids.Revision) is not { } merged)
            {
                continue;
            }

            ids = merged;
            joins.Add(new(row.Operation, from, entries[from].Name, into, entries[into].Name, row.Citation!, row.Accepted));
        }
        // An article is evidence on one identity. It cannot create a vertex or an edge.
        var articles = current.Where(x => x.Relation == "Article" && entries.ContainsKey(x.Character!.Value))
            .GroupBy(x => ids.Resolve(x.Character!.Value))
            .ToDictionary(g => g.Key, g => Article(g.Last()));
        var pictures = live.Where(x => x.Illustration != null).GroupBy(x => x.Character!.Value)
            .ToDictionary(x => x.Key, x => x.Last().Illustration);
        var graph = new WorldConnections(ids, reader, live.Select(x =>
            new Assertion(scope, new(x.Character!.Value, Enum.Parse<Relation>(x.Relation), x.Craft!.Value, x.Role == "" ? null : x.Role),
                [new(x.Operation, x.Revision, x.Citation!, DateTimeOffset.MaxValue)], true,
                file.Edition, x.Reveal, x.Reveal == null)));
        var links = new List<WorldLink>();
        var byId = live.ToDictionary(x => x.Operation);
        foreach (var entry in entries.Values)
        {
            foreach (var link in graph.Links(entry.Id))
            {
                foreach (var source in link.Sources)
                {
                    var row = byId[source.Source];
                    links.Add(new(source.Source, entry.Id, entry.Name, link.Label, link.To, entries[link.To].Name,
                        entry.Class.Type!, source.Reference, row.Accepted,
                        ids.Resolve(row.Character!.Value) == entry.Id, row.Relation, link.Fact.Role, row.Reveal,
                        pictures.GetValueOrDefault(entry.Id), row.Origin, articles.GetValueOrDefault(entry.Id), Placement(row)));
                }
            }
        }

        var version = Digest(new { scope, file, last = rows.LastOrDefault()?.Operation });
        return new(version, links.Count == 0 ? null : rows[0].Guide, links.OrderBy(x => byId[x.Id].Revision).ToArray(), Joins: joins.ToArray());
    }

    private static List<WorldChange> Active(IReadOnlyList<WorldChange> rows)
    {
        var reversed = rows.Where(x => x.Reverses.HasValue).Select(x => x.Reverses).ToHashSet();
        // Walk backwards so undoing a correction restores the evidence it replaced.
        var current = new List<WorldChange>();
        foreach (var row in rows.Reverse())
        {
            if (row.Reverses != null || reversed.Contains(row.Operation))
            {
                continue;
            }

            if (Guid.TryParse(row.Replaces, out var old))
            {
                reversed.Add(old);
            }

            current.Add(row);
        }
        current.Reverse();
        return current;
    }
}
