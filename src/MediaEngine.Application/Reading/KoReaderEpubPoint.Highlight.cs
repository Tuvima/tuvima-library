using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    private sealed record Chunk(string Path, int Offset, int Length);
    private sealed record Paragraph(string Text, List<Chunk> Chunks, string Id)
    {
        internal int? Offset(Match point)
        {
            if (point.Groups[2].Success && point.Groups[2].Value != Id ||
                !int.TryParse(point.Groups[4].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            {
                return null;
            }
            var path = $"/6/{point.Groups[1].Value}!/4{point.Groups[3].Value}/{point.Groups["chunk"].Value}";
            var chunk = Chunks.Find(c => c.Path == path);
            if (chunk == null || offset > chunk.Length)
            {
                return null;
            }
            var index = chunk.Offset + offset;
            return index < Text.Length && char.IsLowSurrogate(Text[index]) ? null : index;
        }

        // Foliate ranges share an element path. At a formatting boundary the
        // start belongs to the following text and the end to the preceding text.
        internal string Range(int start, int end)
        {
            var a = Chunks.First(c => start < c.Offset + c.Length);
            var b = Chunks.Last(c => end > c.Offset);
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

    private static IEnumerable<Paragraph> Paragraphs(Stream stream, CancellationToken ct, string? onlyStep = null)
    {
        XNamespace ns = "http://www.w3.org/1999/xhtml";
        var visited = 0;
        foreach (var (step, id, body, navigation) in Chapters(stream, ct))
        {
            if (onlyStep != null && step.ToString(CultureInfo.InvariantCulture) != onlyStep)
            {
                continue;
            }
            if (navigation || body.Descendants(ns + "script").Any() || Excluded(body))
            {
                continue;
            }
            foreach (var paragraph in Walk(body, FormattableString.Invariant($"/6/{step}!/4"), 0))
            {
                yield return paragraph;
            }

            IEnumerable<Paragraph> Walk(XElement parent, string path, int depth)
            {
                ct.ThrowIfCancellationRequested();
                if (++visited > 200000 || depth > 48)
                {
                    throw new InvalidDataException();
                }
                if (parent.Name.LocalName == "p")
                {
                    var text = new StringBuilder();
                    var chunks = new List<Chunk>();
                    if (Append(parent, path, depth) && text.Length > 0)
                    {
                        yield return new(text.ToString(), chunks, id);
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
                                chunks.Add(new(FormattableString.Invariant($"{prefix}/{n}"), text.Length, value.Value.Length));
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
                foreach (var child in parent.Elements())
                {
                    index += 2;
                    if (!Excluded(child) && child.Name.LocalName is "section" or "div" or "article" or "blockquote" or "p")
                    {
                        foreach (var row in Walk(child, FormattableString.Invariant($"{path}/{index}"), depth + 1))
                        {
                            yield return row;
                        }
                    }
                }
            }
        }

        bool Excluded(XElement node) => node.Name.Namespace != ns || node.Attribute("hidden") != null ||
            node.Attribute("style") != null || string.Equals((string?)node.Attribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Regex HighlightWord = new(@"[\p{L}\p{N}\p{M}]+",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);

    private sealed record Selection(string[] Words, int First, int Count, string Text, string Prefix, string Suffix);
    internal sealed record Highlight(string Locator, string? ChangedText);

    internal static Highlight? FindHighlight(Stream original, Stream alternate, string cfi, CancellationToken ct)
    {
        if (cfi.Length > 2048 || !cfi.EndsWith(')') || cfi[..^1].Split(',') is not [var path, var from, var to])
        {
            return null;
        }
        var a = BookPoint.Match(path + from + ")");
        var b = BookPoint.Match(path + to + ")");
        if (!a.Success || !b.Success || !path.Contains('!'))
        {
            return null;
        }
        foreach (var p in Paragraphs(original, ct, a.Groups[1].Value))
        {
            if (p.Offset(a) is not int start || p.Offset(b) is not int end || end <= start || end - start > 4000)
            {
                continue;
            }
            var tokens = HighlightWord.Matches(p.Text).ToArray();
            var first = Array.FindIndex(tokens, m => m.Index + m.Length > start);
            var last = Array.FindLastIndex(tokens, m => m.Index < end);
            if (first < 0 || last < first || tokens[first].Index < start || tokens[last].Index + tokens[last].Length > end)
            {
                return null;
            }

            var selection = new Selection(tokens.Select(Key).ToArray(), first, last - first + 1, p.Text[start..end],
                p.Text[start..tokens[first].Index], p.Text[(tokens[last].Index + tokens[last].Length)..end]);
            // Verify both directions so two identical selections cannot collapse
            // to one reference when the other edition removes one occurrence.
            if (UniqueHighlight(original, selection, ct)?.Locator != p.Range(start, end))
            {
                return null;
            }
            return UniqueHighlight(alternate, selection, ct);
        }
        return null;
    }

    private static string Key(Match word) => word.Value.Normalize().ToUpperInvariant();

    private static Highlight? UniqueHighlight(Stream stream, Selection source, CancellationToken ct)
    {
        Highlight? result = null;
        var selected = source.Words.AsSpan(source.First, source.Count);
        var work = 0;
        foreach (var p in Paragraphs(stream, ct))
        {
            var tokens = HighlightWord.Matches(p.Text).ToArray();
            var words = tokens.Select(Key).ToArray();
            for (var i = 0; i < words.Length; i++)
            {
                if (words[i] != selected[0])
                {
                    continue;
                }
                if ((work += source.Count) > 4000000)
                {
                    return null;
                }
                var left = 0;
                while (left < 4 && left < i && left < source.First &&
                    words[i - left - 1] == source.Words[source.First - left - 1])
                {
                    left++;
                }
                for (var size = Math.Max(1, source.Count - 1); size <= source.Count + 1 && i + size <= words.Length; size++)
                {
                    var span = words.AsSpan(i, size);
                    if (span[^1] != selected[^1])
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
                    var same = selected.SequenceEqual(span);
                    var full = i == source.First && words.AsSpan().SequenceEqual(source.Words);
                    if (same)
                    {
                        if (!full && size + left + right < 8)
                        {
                            continue;
                        }
                    }
                    else if (Math.Min(size, source.Count) < 5 ||
                        !(left >= 3 && right >= 3 || size >= 10 && source.Count >= 10 &&
                            selected[1] == span[1] && selected[^2] == span[^2]) || !OneEdit(selected, span))
                    {
                        continue;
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
                    if (result != null || end - start > 4000)
                    {
                        return null;
                    }
                    var text = p.Text[start..end];
                    result = new(p.Range(start, end), text == source.Text ? null : text);
                }
            }
        }
        return result;
    }

    private static bool OneEdit(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
    {
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }
        return a[(i + (a.Length >= b.Length ? 1 : 0))..].SequenceEqual(b[(i + (b.Length >= a.Length ? 1 : 0))..]);
    }
}
