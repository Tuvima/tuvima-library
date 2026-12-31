using System.Globalization;
using System.Text.RegularExpressions;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed partial class PrivateWorldService
{
    // Local events need a visible, directed link to that exact event. Credits alone are insufficient.
    private static IEnumerable<string> Participants(IEnumerable<WorldLink> visible, WorldLink moment,
        SpoilerLevel level, double? percent) => visible
        .Where(link => link.Forward && link.Relation == "Participates" && link.To == moment.From &&
            SpoilerRule.ReachedHere(level, percent, link.Reveal, true))
        .Select(link => link.Name).Distinct(StringComparer.OrdinalIgnoreCase);

    // Numeric ordering matters: /12 precedes /100. Unsupported CFIs stay unplaced. Use the
    // end of a saved range and the start of the current page so a partial passage never leaks.
    private static readonly Regex CfiSteps = new(@"^epubcfi\(/6/(\d+)(?:\[[\w.-]+\])?!((?:/\d+)+)(?::(\d+))?\)\z",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    internal static string? TextOrder(string? locator, bool end)
    {
        if (locator is not { Length: > 10 and <= 4096 } || !locator.EndsWith(')'))
        {
            return null;
        }

        var parts = locator[..^1].Split(',');
        if (parts.Length is not (1 or 3))
        {
            return null;
        }

        string? Point(string suffix)
        {
            var match = CfiSteps.Match(parts[0] + suffix + ")");
            if (!match.Success || ReaderLocation.TryParse(parts[0] + suffix + ")") is not { } spot ||
                !int.TryParse(match.Groups[1].Value, out var spine) || spine % 2 != 0)
            {
                return null;
            }

            var path = new List<string> { spot.Chapter.ToString("D10", CultureInfo.InvariantCulture) };
            foreach (var step in match.Groups[2].Value.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(step, out var index) || index <= 0)
                {
                    return null;
                }

                path.Add(index.ToString("D10", CultureInfo.InvariantCulture));
            }
            if (!int.TryParse(match.Groups[3].Success ? match.Groups[3].Value : "0", out var offset))
            {
                return null;
            }

            return string.Join("/", path) + "!" + offset.ToString("D10", CultureInfo.InvariantCulture);
        }
        if (parts.Length == 1)
        {
            return Point("");
        }

        var start = Point(parts[1]);
        var finish = Point(parts[2]);
        return start is null || finish is null || string.CompareOrdinal(start, finish) > 0 ? null : end ? finish : start;
    }

    internal static bool Reached(PortableWorldPlacement point, LensRequest request) => point.Kind switch
    {
        "time" => request.Seconds is >= 0 && point.Position >= 0 && point.Position <= request.Seconds,
        "page" => point.Position >= 1 && point.Position <= request.Page && point.Position == Math.Truncate(point.Position),
        "text" when request.Source is { Kind: "chapter", Number: int chapter } =>
            TextOrder(point.Locator, true) is { } end && int.TryParse(end.AsSpan(0, 10), out var spine) && spine + 1 < chapter,
        "text" => TextOrder(point.Locator, true) is { } saved && TextOrder(request.Locator, false) is { } here &&
            string.CompareOrdinal(saved, here) <= 0,
        _ => false,
    };

    private static bool ContainsName(string text, string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        for (var start = 0; start < text.Length;)
        {
            var index = text.IndexOf(name, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var end = index + name.Length;
            if ((index == 0 || !char.IsLetterOrDigit(text[index - 1])) &&
                (end == text.Length || !char.IsLetterOrDigit(text[end])))
            {
                return true;
            }

            start = index + 1;
        }
        return false;
    }

    private static LensMemory Memory(PrivateWorldStore store, WorldFile file, LensRequest request,
        SpoilerLevel level, WorldLink[] visible, CancellationToken ct, BookHints? book)
    {
        var term = request.Selection is { Length: <= 160 } selection ? selection.Trim() : "";
        var events = new List<LensMoment>();
        var encounters = new List<LensMoment>();
        var subjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Record(LensMoment item)
        {
            subjects.Add(item.Label);
            if (string.Equals(term, item.Label, StringComparison.OrdinalIgnoreCase))
            {
                encounters.Add(item);
            }
        }

        foreach (var link in visible.Where(link => link.Forward && link.Relation == "TakesPlace"))
        {
            if (link.Placement is not { } point ||
                !SpoilerRule.ReachedHere(level, request.Percent, link.Reveal, Reached(point, request)))
            {
                continue;
            }

            var moment = new LensMoment("Event", link.Name, point, "World", link.Reference);
            events.Add(moment);
            Record(moment);
            foreach (var name in Participants(visible, link, level, request.Percent))
            {
                Record(new("Appearance", name, point, "World", link.Name));
            }
        }

        foreach (var mark in store.Marks(file, request.Profile, request.Seconds, request.Page, request.Locator, earlier: true))
        {
            var point = new PortableWorldPlacement(mark.Kind, mark.Position, mark.Locator);
            if (Reached(point, request))
            {
                events.Add(new("Bookmark", mark.Label, point, mark.Category));
            }
        }

        if (request.IncludePassages && request.FollowDevice is null &&
            (request.Locator is not null || request.Source?.Kind == "chapter") && file.Media == "Books")
        {
            foreach (var passage in store.Passages(file, request.Profile))
            {
                ct.ThrowIfCancellationRequested();
                var point = new PortableWorldPlacement("text", 0, passage.Locator);
                if (!Reached(point, request))
                {
                    continue;
                }

                var excerpt = passage.Text.Length > 160 ? passage.Text[..160] + "…" : passage.Text;
                events.Add(new("Passage", excerpt, point, "Personal"));
                if (ContainsName(passage.Text, term))
                {
                    Record(new("Mention", term, point, "Personal"));
                }
            }
        }

        if (book != null)
        {
            foreach (var link in book.Links.Where(x => x.Forward))
            {
                subjects.Add(link.Target);
            }
            foreach (var mention in book.Mentions)
            {
                Record(mention);
            }
        }

        if (request.Seconds is double seconds && seconds >= 0 && file.Media is "Movies" or "TV")
        {
            foreach (var cue in store.Mentions(file, seconds))
            {
                ct.ThrowIfCancellationRequested();
                if (!ContainsName(cue.Text, cue.Name))
                {
                    continue;
                }

                var speaker = cue.Text.TrimStart().StartsWith(cue.Name + ":", StringComparison.OrdinalIgnoreCase);
                Record(new(speaker ? "Speaker" : "Mention", cue.Name, new("time", cue.Start / 1000d), "Subtitle"));
            }
        }

        static LensMoment[] Ordered(IEnumerable<LensMoment> moments) => moments.Distinct()
            .OrderBy(item => item.Position.Position)
            .ThenBy(item => TextOrder(item.Position.Locator, false), StringComparer.Ordinal).ToArray();
        var music = file.Media == "Music" ? store.Listening(file, request.Profile) : default;
        return new(Ordered(events), Ordered(encounters), subjects.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            music.Count > 0 ? music.Count : null, music.LastPlayed);
    }
}
