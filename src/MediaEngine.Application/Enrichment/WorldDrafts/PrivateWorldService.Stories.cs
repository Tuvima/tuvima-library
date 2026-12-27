using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    // Scope the comparison to World files. Do not ship the library fingerprint, path or local IDs.
    internal static string? PlacementKey(WorldFile file) =>
        string.IsNullOrWhiteSpace(file.Hash) ? null : Digest(new { format = "world-placement-2", file.Media, file.Hash });

    internal static List<WorldChange>? ImportStory(StoryAccount scope, WorldFile file, IReadOnlyList<WorldChange> rows,
        WorldFileExchange package, DateTimeOffset now)
    {
        if (package.Facts is not { Length: > 0 and <= 100 } || package.Facts.Any(x => x == null))
        {
            return null;
        }

        if (package.Format == 1 && package.CopyKey == null)
        {
            return package.Facts.Any(x => x.Placement != null) ? null : Stage(scope, file, rows, package.Facts, now);
        }

        if (package.Format != 2 || package.CopyKey == null || package.CopyKey != PlacementKey(file))
        {
            return null;
        }

        // Rebuild in file order with fresh identities. Reject collisions with existing entries,
        // including ones the reader hasn't reached. A name is never an automatic cross-guide match.
        var existing = Active(rows).Where(x => x.Relation is not ("Merge" or "Article"))
            .SelectMany(x => new[] { x.Person!, x.Vessel! }).Select(x => x.Normalize()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (package.Facts.Any(x => !Valid(x.Name, 80) || !Valid(x.Target, 80) ||
            existing.Contains(x.Name.Trim().Normalize()) || existing.Contains(x.Target.Trim().Normalize())))
        {
            return null;
        }

        return Stage(scope, file with { Position = 100 }, rows, package.Facts, now, localEvent: true);
    }

    private static PortableWorldPlacement? Placement(WorldChange row) => row.AnchorKind == null ? null :
        new(row.AnchorKind, row.AnchorPosition, row.AnchorLocator);

    internal static bool ValidPlacement(PortableWorldPlacement anchor, string media) =>
        double.IsFinite(anchor.Position) && anchor.Position >= 0 && anchor.Kind switch
        {
            "time" => media is "Movies" or "TV" or "Music" or "Audiobooks" && anchor.Locator == null,
            "page" => media is "Books" or "Comics" && anchor.Position is >= 1 and <= int.MaxValue &&
                anchor.Position == Math.Truncate(anchor.Position) && anchor.Locator == null,
            // CFI assertions can contain excerpts. Only a numeric point can travel.
            "text" => media == "Books" && anchor.Locator is { Length: > 0 and <= 4096 } cfi &&
                cfi.StartsWith("epubcfi(", StringComparison.Ordinal) && cfi.AsSpan(8, cfi.Length - 8).IndexOfAnyExcept("0123456789/!:)") < 0 &&
                ReaderLocation.TryParse(cfi) != null,
            _ => false
        };

    private static WorldArticle Article(WorldChange row) =>
        new(row.Operation, row.Vessel!, row.Role!, row.Citation!, row.Reveal, row.Accepted);

    internal static WorldChange? WriteArticle(PrivateWorld view, IReadOnlyList<WorldChange> rows,
        WorldArticleEdit edit, DateTimeOffset now)
    {
        var entry = view.Links.FirstOrDefault(x => x.From == edit.Entry);
        if (entry == null || view.Guide == null || !Valid(edit.Introduction, 1200) || !Valid(edit.Reference, 160) ||
            edit.Aliases == null || edit.Aliases.Length > 240 || edit.Aliases.Any(char.IsControl) ||
            (edit.SafeFromStart ? edit.Reveal != null : edit.Reveal is not (>= 1 and <= 100)) ||
            entry.Article?.Id != edit.Replace ||
            Active(rows).Any(x => x.Relation == "Article" && x.Character == edit.Entry && x.Operation != edit.Replace))
        {
            return null;
        }

        // Store a unary statement in the existing reversible evidence log. Its object is text,
        // never a second graph entry. The same revision and access checks apply as for links.
        return new WorldChange
        {
            Guide = view.Guide.Value,
            Operation = Guid.NewGuid(),
            Accepted = now.ToString("O"),
            Revision = rows[^1].Revision + 1,
            Fingerprint = Digest(edit),
            Relation = "Article",
            Character = entry.From,
            Craft = entry.From,
            Person = entry.Name,
            Subject = entry.Type,
            Kind = entry.Type,
            Vessel = edit.Introduction.Trim(),
            Role = edit.Aliases.Trim(),
            Citation = edit.Reference.Trim(),
            Reveal = edit.Reveal,
            Replaces = edit.Replace?.ToString()
        };
    }
}
