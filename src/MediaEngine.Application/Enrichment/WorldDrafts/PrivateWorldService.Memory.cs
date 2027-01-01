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

    // Search literal words, including names the catalogue has never seen. Return
    // only the requested label and its location, never a transcript or identity.
    private static IEnumerable<double> CaptionHits(PrivateWorldStore store, WorldFile file, double seconds,
        string term, CancellationToken ct)
    {
        static string Clean(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var query = Clean(term);
        if (!query.Any(char.IsLetterOrDigit))
        {
            yield break;
        }

        var breaks = Enumerable.Range(0, query.Length).Where(i => query[i] == ' ').ToArray();
        (int Index, long Start, long End, string Text)? previous = null;
        foreach (var cue in store.EarlierDialogue(file, seconds))
        {
            ct.ThrowIfCancellationRequested();
            var text = Clean(cue.Text);
            if (previous is { } prior && cue.Index == prior.Index + 1 && cue.Start - prior.End is >= 0 and <= 1500)
            {
                foreach (var split in breaks)
                {
                    var start = prior.Text.Length - split;
                    var end = query.Length - split - 1;
                    if (start >= 0 && end <= text.Length &&
                        (start == 0 || !char.IsLetterOrDigit(prior.Text[start - 1])) &&
                        (end == text.Length || !char.IsLetterOrDigit(text[end])) &&
                        prior.Text.EndsWith(query[..split], StringComparison.OrdinalIgnoreCase) &&
                        text.StartsWith(query[(split + 1)..], StringComparison.OrdinalIgnoreCase))
                    {
                        yield return prior.Start / 1000d;
                        break;
                    }
                }
            }
            if (ContainsName(text, query))
            {
                yield return cue.Start / 1000d;
            }
            previous = (cue.Index, cue.Start, cue.End, text);
        }
    }

    private static async Task<LensMemory> MemoryAsync(PrivateWorldStore store, WorldFile file, LensRequest request,
        SpoilerLevel level, WorldLink[] visible, CancellationToken ct, BookHints? book,
        Func<Guid, Task<IReadOnlySet<Guid>>>? notebookCopies)
    {
        var term = request.Selection is { Length: <= 160 } selection ? selection.Trim() : "";
        var events = new List<LensMoment>();
        var encounters = new List<LensMoment>();
        var subjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Record(LensMoment item)
        {
            subjects.Add(item.Label);
            if (item.Kind == "Event" ? ContainsName(item.Label, term) :
                string.Equals(term, item.Label, StringComparison.OrdinalIgnoreCase))
            {
                encounters.Add(item);
            }
        }

        void Bookmark(string label, PortableWorldPlacement point, string source)
        {
            var item = new LensMoment("Bookmark", label, point, source);
            events.Add(item);
            if (ContainsName(label, term))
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
                Bookmark(mark.Label, point, mark.Category);
            }
        }

        if (request.IncludePassages && request.FollowDevice is null &&
            (request.Locator != null || request.Source?.Kind == "chapter" || request.Page != null || request.Seconds != null))
        {
            IReadOnlySet<Guid>? allowed = null;
            foreach (var passage in store.NotebookMoments(file, request.Profile))
            {
                ct.ThrowIfCancellationRequested();
                PortableWorldPlacement? point = file.Media switch
                {
                    "Books" when passage.Locator != null => new("text", 0, passage.Locator),
                    "Books" or "Comics" when passage.Page is long page => new("page", page),
                    "Movies" or "TV" or "Audiobooks" or "Music" when passage.Seconds is double at &&
                        (passage.End == null || passage.End > at && passage.End <= request.Seconds) => new("time", at),
                    _ => null,
                };
                if (point == null || !Reached(point, request))
                {
                    continue;
                }

                if (passage.Source != file.Asset)
                {
                    if (notebookCopies == null)
                    {
                        continue;
                    }
                    allowed ??= await notebookCopies(file.Work);
                    if (!allowed.Contains(file.Asset) || !allowed.Contains(passage.Source))
                    {
                        continue;
                    }
                }

                if (!string.IsNullOrWhiteSpace(passage.Label))
                {
                    Bookmark(passage.Label, point, "Personal");
                }
                if (point.Kind == "text" && !string.IsNullOrWhiteSpace(passage.Text))
                {
                    var excerpt = passage.Text.Length > 160 ? passage.Text[..160] + "…" : passage.Text;
                    events.Add(new("Passage", excerpt, point, "Personal"));
                    if (ContainsName(passage.Text, term))
                    {
                        Record(new("Mention", term, point, "Personal"));
                    }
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

        if (request.Seconds is double seconds && double.IsFinite(seconds) && seconds >= 0 && file.Media is "Movies" or "TV")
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
            if (term.Length > 0)
            {
                // Keep a tagged speaker or mention at the same instant only once.
                var known = encounters.Where(item => item.Source == "Subtitle").Select(item => item.Position.Position).ToHashSet();
                foreach (var at in CaptionHits(store, file, seconds, term, ct))
                {
                    if (known.Add(at))
                    {
                        Record(new("Mention", term, new("time", at), "Subtitle"));
                    }
                }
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
