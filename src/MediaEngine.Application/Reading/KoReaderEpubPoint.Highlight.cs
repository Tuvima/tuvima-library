using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    private sealed record Chunk(string Path, int Offset, int Length, string Id, string Language);
    private sealed record Passage(string Text, List<Chunk> Chunks, int StartLimit, bool Truncated = false)
    {
        internal int? Offset(Match point)
        {
            if (!int.TryParse(point.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            {
                return null;
            }
            var path = $"/6/{point.Groups[1].Value}!/4{point.Groups[3].Value}/{point.Groups["chunk"].Value}";
            var chunk = Chunks.Find(c => c.Path == path);
            if (chunk == null || offset > chunk.Length || point.Groups[2].Success && point.Groups[2].Value != chunk.Id)
            {
                return null;
            }
            var index = chunk.Offset + offset;
            return index < Text.Length && char.IsLowSurrogate(Text[index]) ? null : index;
        }

        // Foliate ranges share an element path. At a formatting boundary the
        // start belongs to the following text and the end to the preceding text.
        internal string? Range(int start, int end)
        {
            var a = Chunks.First(c => start < c.Offset + c.Length);
            var b = Chunks.Last(c => end > c.Offset);
            if (start < a.Offset || end > b.Offset + b.Length)
            {
                return null;
            }
            var common = 0;
            for (var i = 0; i < Math.Min(a.Path.Length, b.Path.Length) && a.Path[i] == b.Path[i]; i++)
            {
                if (a.Path[i] == '/')
                {
                    common = i;
                }
            }
            return FormattableString.Invariant($"epubcfi({a.Path[..common]},{a.Path[common..]}:{start - a.Offset},{b.Path[common..]}:{end - b.Offset})");
        }
    }

    // A range can start in one spine item and finish in a later item. Own
    // each start exactly once, looking ahead only far enough for a saved
    // highlight plus its nearby context. Never bridge an unreadable section.
    private static IEnumerable<Passage> Passages(Stream stream, CancellationToken ct)
    {
        var pending = new Queue<Passage>();
        var length = 0;
        foreach (var next in ChapterRuns(stream, ct).Append(null))
        {
            if (next != null)
            {
                pending.Enqueue(next);
                length += next.Text.Length;
            }
            while (pending.TryPeek(out var first) && (next == null || length - first.Text.Length >= 8192))
            {
                pending.Dequeue();
                length -= first.Text.Length;
                if (pending.Count == 0)
                {
                    yield return first;
                    continue;
                }

                var text = new StringBuilder(first.Text);
                var chunks = new List<Chunk>(first.Chunks);
                foreach (var following in pending)
                {
                    var take = Math.Min(following.Text.Length, first.Text.Length + 8192 - text.Length - 1);
                    if (take <= 0)
                    {
                        break;
                    }
                    if (take < following.Text.Length && char.IsLowSurrogate(following.Text[take]))
                    {
                        take--;
                    }
                    text.Append('\n');
                    foreach (var chunk in following.Chunks)
                    {
                        if (chunk.Offset >= take)
                        {
                            break;
                        }
                        chunks.Add(chunk with { Offset = text.Length + chunk.Offset, Length = Math.Min(chunk.Length, take - chunk.Offset) });
                    }
                    text.Append(following.Text, 0, take);
                    if (take < following.Text.Length)
                    {
                        break;
                    }
                }
                yield return new(text.ToString(), chunks, first.Text.Length, text.Length < first.Text.Length + length + pending.Count);
            }
        }
    }

    private static IEnumerable<Passage?> ChapterRuns(Stream stream, CancellationToken ct)
    {
        XNamespace ns = "http://www.w3.org/1999/xhtml";
        var visited = 0;
        foreach (var (step, id, body, navigation, language) in Chapters(stream, ct))
        {
            if (navigation || body.Descendants(ns + "script").Any() || Excluded(body) || !body.HasElements)
            {
                yield return null;
                continue;
            }
            // Build a continuous reading order, retaining each node's own UTF-16
            // offsets. A null row is a hard boundary, never invisible filler.
            var run = new StringBuilder();
            var paths = new List<Chunk>();
            foreach (var row in Walk(body, FormattableString.Invariant($"/6/{step}!/4"), 0))
            {
                if (row == null)
                {
                    if (paths.Count > 0)
                    {
                        yield return new(run.ToString(), paths, run.Length);
                        paths = [];
                        run.Clear();
                    }
                    yield return null;
                    continue;
                }
                if (run.Length > 0)
                {
                    run.Append('\n');
                }
                foreach (var chunk in row.Chunks)
                {
                    paths.Add(chunk with { Offset = chunk.Offset + run.Length });
                }
                run.Append(row.Text);
            }

            if (paths.Count > 0)
            {
                yield return new(run.ToString(), paths, run.Length);
            }
            else
            {
                yield return null;
            }

            IEnumerable<Passage?> Walk(XElement parent, string path, int depth)
            {
                ct.ThrowIfCancellationRequested();
                if (++visited > 200000 || depth > 48)
                {
                    throw new InvalidDataException();
                }
                if (parent.Name.LocalName is "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                {
                    var text = new StringBuilder();
                    var chunks = new List<Chunk>();
                    if (Append(parent, path, depth) && text.Length > 0)
                    {
                        yield return new(text.ToString(), chunks, text.Length);
                    }
                    else
                    {
                        yield return null;
                    }

                    bool Append(XElement element, string prefix, int level)
                    {
                        var n = 1;
                        var previousText = false;
                        foreach (var part in element.Nodes())
                        {
                            if (++visited > 200000 || level > 48)
                            {
                                throw new InvalidDataException();
                            }
                            if (part is XElement child)
                            {
                                if (!Inline(child) || Excluded(child) ||
                                    !Append(child, FormattableString.Invariant($"{prefix}/{n + 1}"), level + 1))
                                {
                                    return false;
                                }
                                n += 2;
                                previousText = false;
                            }
                            else if (part is XText value && !previousText && value.Value.Length <= 8192 - text.Length)
                            {
                                chunks.Add(new(FormattableString.Invariant($"{prefix}/{n}"), text.Length, value.Value.Length, id,
                                    TextLanguage(element, language)));
                                text.Append(value.Value);
                                previousText = true;
                            }
                            else
                            {
                                return false;
                            }
                        }
                        return true;
                    }
                    yield break;
                }

                var index = 0;
                foreach (var part in parent.Nodes())
                {
                    if (part is not XElement child)
                    {
                        if (part is XText text && !string.IsNullOrWhiteSpace(text.Value))
                        {
                            yield return null;
                        }
                        continue;
                    }
                    index += 2;
                    if (!Excluded(child) && child.Name.LocalName is "section" or "div" or "article" or "blockquote" or
                        "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                    {
                        foreach (var row in Walk(child, FormattableString.Invariant($"{path}/{index}"), depth + 1))
                        {
                            yield return row;
                        }
                    }
                    else
                    {
                        yield return null;
                    }
                }
            }
        }

        bool Excluded(XElement node) => node.Name.Namespace != ns || node.Attribute("hidden") != null ||
            node.Attribute("style") != null || string.Equals((string?)node.Attribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex HighlightWord = new(@"[\p{L}\p{N}\p{M}]+",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private static Match[] Tokens(string text)
    {
        var tokens = HighlightWord.Matches(text).Take(100001).ToArray();
        return tokens.Length <= 100000 ? tokens : throw new InvalidDataException();
    }

    private sealed record Selection(string[] Words, int First, int Count, string Text, string Prefix, string Suffix,
        string Paragraph, int ParagraphOffset);
    internal sealed record Highlight(string Locator, string? ChangedText);

    internal static Highlight? FindHighlight(Stream original, Stream alternate, string cfi, CancellationToken ct)
    {
        if (cfi.Length > 2048 || !cfi.EndsWith(')') || cfi[..^1].Split(',') is not [var path, var from, var to])
        {
            return null;
        }
        var a = BookPoint.Match(path + from + ")");
        var b = BookPoint.Match(path + to + ")");
        if (!a.Success || !b.Success || (!path.Contains('!') && path != "epubcfi(/6"))
        {
            return null;
        }
        foreach (var p in Passages(original, ct))
        {
            if (p.Offset(a) is not int start || start >= p.StartLimit || p.Offset(b) is not int end || end <= start || end - start > 4000)
            {
                continue;
            }
            var tokens = Tokens(p.Text);
            var first = Array.FindIndex(tokens, m => m.Index + m.Length > start);
            var last = Array.FindLastIndex(tokens, m => m.Index < end);
            if (first < 0 || last < first || tokens[first].Index < start || tokens[last].Index + tokens[last].Length > end)
            {
                return null;
            }

            var words = tokens.Select(Key).ToArray();
            var frame = Frame(p.Text, tokens, words, first, last);
            var selection = new Selection(words, first, last - first + 1, p.Text[start..end],
                p.Text[start..tokens[first].Index], p.Text[(tokens[last].Index + tokens[last].Length)..end],
                frame.Text, frame.Offset);
            // Verify both directions so two identical selections cannot collapse
            // to one reference when the other edition removes one occurrence.
            if (p.Range(start, end) is not { } expected || UniqueHighlight(original, selection, ct, out _)?.Locator != expected)
            {
                return null;
            }
            var match = UniqueHighlight(alternate, selection, ct, out var complete);
            return match != null || !complete ? match :
                MatchScene(original, alternate, p, start, end, ct);
        }
        return null;
    }

    // An imported quote has no verified surroundings. Require its entire
    // word sequence, with enough detail to avoid matching a short refrain.
    internal static Highlight? FindExcerpt(Stream target, string excerpt, CancellationToken ct)
    {
        if (excerpt.Length > 4000)
        {
            return null;
        }
        var text = excerpt.Trim();
        var tokens = Tokens(text);
        var words = tokens.Select(Key).ToArray();
        if (words.Length < 8 || words.Where(w => w.Length >= 4).Distinct().Take(4).Count() < 4)
        {
            return null;
        }
        var selection = new Selection(words, 0, words.Length, text, text[..tokens[0].Index],
            text[(tokens[^1].Index + tokens[^1].Length)..], "", 0);
        return UniqueHighlight(target, selection, ct, out _, exactOnly: true);
    }

    private static string Key(Match word) => word.Value.Normalize().ToUpperInvariant();

    // Short selections may rely on a whole unchanged paragraph. Do not
    // require the rest of the chapter to match just because it shares a run.
    private static (string Text, int Offset) Frame(string text, Match[] tokens, string[] words, int first, int last)
    {
        var left = first;
        var right = last;
        while (left > 0 &&
            !text.AsSpan(tokens[left - 1].Index, tokens[left].Index - tokens[left - 1].Index).Contains('\n'))
        {
            left--;
        }
        while (right + 1 < tokens.Length &&
            !text.AsSpan(tokens[right].Index, tokens[right + 1].Index - tokens[right].Index).Contains('\n'))
        {
            right++;
        }
        return (string.Join(" ", words, left, right - left + 1), first - left);
    }

    private static Highlight? UniqueHighlight(Stream stream, Selection source, CancellationToken ct, out bool complete, bool exactOnly = false)
    {
        complete = false;
        Highlight? result = null;
        var selected = source.Words.AsSpan(source.First, source.Count);
        var work = 0;
        foreach (var p in Passages(stream, ct))
        {
            var tokens = Tokens(p.Text);
            var words = tokens.Select(Key).ToArray();
            for (var i = 0; i < words.Length && tokens[i].Index < p.StartLimit; i++)
            {
                if (i % 256 == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }
                var left = 0;
                while (left < 4 && left < i && left < source.First &&
                    words[i - left - 1] == source.Words[source.First - left - 1])
                {
                    left++;
                }
                var first = words[i] == selected[0];
                var anchored = !exactOnly && source.Count is >= 8 and <= 512 &&
                    (left == 4 || words.AsSpan(i).StartsWith(selected[..3]));
                if (!first && !anchored)
                {
                    continue;
                }
                if ((work += source.Count) > 4000000)
                {
                    return null;
                }
                var radius = exactOnly ? 0 : anchored ? source.Count / 2 : 1;
                for (var size = Math.Max(1, source.Count - radius); size <= source.Count + radius && i + size <= words.Length; size++)
                {
                    var span = words.AsSpan(i, size);
                    var sameEnds = first && span[^1] == selected[^1];
                    if (!anchored && !sameEnds)
                    {
                        continue;
                    }
                    var right = 0;
                    var after = source.First + source.Count;
                    while (right < 4 && i + size + right < words.Length && after + right < source.Words.Length &&
                        words[i + size + right] == source.Words[after + right])
                    {
                        right++;
                    }
                    if (selected.SequenceEqual(span))
                    {
                        if (size + left + right < 8 &&
                            Frame(p.Text, tokens, words, i, i + size - 1) != (source.Paragraph, source.ParagraphOffset))
                        {
                            continue;
                        }
                    }
                    else if (exactOnly)
                    {
                        continue;
                    }
                    else if (!LightEdit(selected, span, sameEnds, left, right))
                    {
                        if (!anchored || size < 8 || !(right == 4 || span.EndsWith(selected[^3..])))
                        {
                            continue;
                        }
                        if ((work += size * source.Count) > 4000000)
                        {
                            return null;
                        }
                        if (!Rewritten(selected, span, left == 4, right == 4))
                        {
                            continue;
                        }
                    }

                    var start = tokens[i].Index;
                    var last = tokens[i + size - 1];
                    var end = last.Index + last.Length;
                    if (p.Text.AsSpan(0, start).EndsWith(source.Prefix, StringComparison.Ordinal))
                    {
                        start -= source.Prefix.Length;
                    }
                    if (p.Text.AsSpan(end).StartsWith(source.Suffix, StringComparison.Ordinal))
                    {
                        end += source.Suffix.Length;
                    }
                    if (result != null || end - start > 4000 || p.Range(start, end) is not { } locator)
                    {
                        return null;
                    }
                    var text = p.Text[start..end];
                    result = new(locator, text == source.Text ? null : text);
                }
            }
        }
        complete = true;
        return result;
    }

    // Each boundary needs four unchanged words just outside the selection or
    // three just inside. Exclude the inside anchors from the comparison so
    // matching boilerplate alone cannot substitute for an omitted passage.
    private static bool Rewritten(ReadOnlySpan<string> a, ReadOnlySpan<string> b, bool before, bool after)
    {
        var start = before ? 0 : 3;
        var trim = after ? 0 : 3;
        a = a[start..(a.Length - trim)];
        b = b[start..(b.Length - trim)];
        if (Math.Min(a.Length, b.Length) < 4)
        {
            return false;
        }

        // Longest common subsequence allows insertions, removals and rewording
        // while requiring evidence in reading order. Keep only one score row.
        var row = new int[b.Length + 1];
        var details = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in a)
        {
            var diagonal = 0;
            for (var j = 1; j <= b.Length; j++)
            {
                var previous = row[j];
                if (word == b[j - 1])
                {
                    row[j] = diagonal + 1;
                    if (word.Length >= 4)
                    {
                        details.Add(word);
                    }
                }
                else
                {
                    row[j] = Math.Max(row[j - 1], previous);
                }
                diagonal = previous;
            }
        }
        var length = Math.Max(a.Length, b.Length);
        if (details.Count >= 3 && row[^1] * 2 >= length)
        {
            return true;
        }
        // For a heavier rewrite require unchanged context on both sides and
        // distinctive words distributed through the passage, rather than a
        // single surviving phrase beside an otherwise unrelated replacement.
        return before && after && row[^1] * 4 >= length && details.Count >= 4 && DistributedDetails(a, b);
    }

    private static bool DistributedDetails(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
    {
        // Each clue must occur once on each side. Track the longest ordered
        // chain that begins in the first third and reaches the last third.
        var chain = new int[b.Length];
        for (var i = 0; i < a.Length; i++)
        {
            var word = a[i];
            if (word.Length < 5 || a.IndexOf(word) != i || a.LastIndexOf(word) != i)
            {
                continue;
            }
            var j = b.IndexOf(word);
            if (j < 0 || b.LastIndexOf(word) != j)
            {
                continue;
            }
            var count = i * 3 < a.Length && j * 3 < b.Length ? 1 : 0;
            for (var k = 0; k < j; k++)
            {
                if (chain[k] > 0)
                {
                    count = Math.Max(count, chain[k] + 1);
                }
            }
            chain[j] = count;
            if (count >= 4 && (i + 1) * 3 > a.Length * 2 && (j + 1) * 3 > b.Length * 2)
            {
                return true;
            }
        }
        return false;
    }

    private static bool LightEdit(ReadOnlySpan<string> a, ReadOnlySpan<string> b, bool sameEnds, int left, int right)
    {
        if (!sameEnds || Math.Abs(a.Length - b.Length) > 1 || Math.Min(a.Length, b.Length) < 5 ||
            !(left >= 3 && right >= 3 || a.Length >= 10 && b.Length >= 10 && a[1] == b[1] && a[^2] == b[^2]))
        {
            return false;
        }
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }
        return a[(i + (a.Length >= b.Length ? 1 : 0))..].SequenceEqual(b[(i + (b.Length >= a.Length ? 1 : 0))..]);
    }
}
