using System.Xml.Linq;
using MediaEngine.Domain.Services;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    private static string TextLanguage(XElement element, string fallback)
    {
        foreach (var node in element.AncestorsAndSelf())
        {
            if (((string?)node.Attribute(XNamespace.Xml + "lang") ?? (string?)node.Attribute("lang")) is { } tag)
            {
                var code = LensVocabulary.LanguageCode(tag);
                return code.Length == 0 ? "unknown" : code;
            }
        }
        return fallback;
    }

    private sealed record Sentence(int Start, int End, string Language, string[] Clues, bool Eligible);

    // A source line wrap inside a text node is whitespace. Only the
    // separators inserted between blocks represent paragraph boundaries.
    private static bool SentenceStop(string text, int index, HashSet<int> breaks)
    {
        var c = text[index];
        if (c != '.')
        {
            return c is '!' or '?' or '…' || c == '\n' && breaks.Contains(index);
        }
        var start = index;
        while (start > 0 && char.IsLetter(text[start - 1]))
        {
            start--;
        }
        if (index == start || index - start > 4 || !char.IsUpper(text[start]))
        {
            return true;
        }
        var next = index + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next]) && !breaks.Contains(next))
        {
            next++;
        }
        return next == text.Length || !char.IsUpper(text[next]) ||
            index - start > 1 && text[start..index] is not ("Mr" or "Mrs" or "Ms" or "Dr" or "Rev" or "Mme" or "Mlle" or "Prof" or "St");
    }

    // Keep original UTF-16 boundaries even when an idiom collapses to one
    // clue. An incomplete sentence at the lookahead limit is never a match.
    private static IEnumerable<Sentence> Sentences(Passage passage, CancellationToken ct)
    {
        var text = passage.Text;
        var breaks = new HashSet<int>();
        for (var i = 1; i < passage.Chunks.Count; i++)
        {
            var previous = passage.Chunks[i - 1];
            if (previous.Offset + previous.Length < passage.Chunks[i].Offset)
            {
                breaks.Add(passage.Chunks[i].Offset - 1);
            }
        }
        var chunk = 0;
        for (var start = 0; start < text.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var end = start;
            while (end < text.Length && !SentenceStop(text, end, breaks))
            {
                end++;
            }
            if (end == text.Length && passage.Truncated)
            {
                yield break;
            }
            var next = end + 1;
            while (start < end && !char.IsLetterOrDigit(text[start]))
            {
                start++;
            }
            while (end > start && !char.IsLetterOrDigit(text[end - 1]))
            {
                end--;
            }
            if (end > start)
            {
                while (passage.Chunks[chunk].Offset + passage.Chunks[chunk].Length <= start)
                {
                    chunk++;
                }
                var language = passage.Chunks[chunk].Language;
                while (chunk + 1 < passage.Chunks.Count && passage.Chunks[chunk + 1].Offset < end)
                {
                    if (passage.Chunks[++chunk].Language != language)
                    {
                        language = "mixed";
                    }
                }
                var clues = end - start > 4000 ? null :
                    LensVocabulary.PassageConcepts(Tokens(text[start..end].Normalize().Replace("’", "").Replace("'", ""))
                        .Select(m => m.Value.ToLowerInvariant()).ToArray(), language);
                yield return new(start, end, language, clues ?? [], clues != null);
            }
            start = next;
        }
    }

    private static Highlight? MatchScene(Stream original, Stream alternate, Passage passage,
        int start, int end, CancellationToken ct)
    {
        var text = passage.Text;
        var suffix = end > start && text[end - 1] is '.' or '!' or '?' or '…';
        while (start < end && !char.IsLetterOrDigit(text[start]))
        {
            start++;
        }
        while (end > start && !char.IsLetterOrDigit(text[end - 1]))
        {
            end--;
        }
        var units = Sentences(passage, ct).SkipWhile(s => s.End <= start).TakeWhile(s => s.Start < end).Take(5).ToArray();
        if (units.Length is 0 or > 4 || units[0].Start != start || units[^1].End != end ||
            units.Any(s => s.Language != units[0].Language || !s.Eligible))
        {
            return null;
        }
        var clues = units.SelectMany(s => s.Clues).ToArray();
        // Time and place can move in translation. A single verb can move
        // too (e.g. German inversion), but participants must keep their
        // order. For multiple actions retain their positions among them.
        static bool Setting(string key) => key is "dawn" or "dusk" or "midnight" or "castle" or "forest" or
            "river" or "bridge" or "harbor" or "station" or "lighthouse" or "school" or "hospital" or "house" or "morning" or "evening";
        if (units.Any(s => s.Clues.Length == 0) ||
            clues.Where(k => !k.StartsWith('#')).Distinct().Count() < 5 || !clues.Any(k => k.StartsWith('@')) ||
            !clues.Any(Setting) || clues.Count(k => !k.StartsWith('@') && !k.StartsWith('#') && !Setting(k)) < 2)
        {
            var evidence = EditionEvidence.Create(original, alternate, passage, units, ct);
            if (evidence == null)
            {
                return ParallelTranslation(original, alternate, passage, units, suffix, ct);
            }
            var expected = units.SelectMany(s => evidence.Keys(passage, s, true)).ToArray();
            return UniqueScene(original, false, evidence)?.Locator == passage.Range(start, end)
                ? UniqueScene(alternate, suffix, evidence) : null;

            Highlight? UniqueScene(Stream stream, bool punctuation, EditionEvidence pair) =>
                Scan(stream, punctuation, expected.Length, pair, candidate => candidate.SequenceEqual(expected));
        }
        var singleAction = clues.Count(k => k.StartsWith('@')) == 1;
        bool Movable(string key) => Setting(key) || singleAction && key.StartsWith('@');
        var ordered = clues.Where(k => !Movable(k)).ToArray();
        var settings = clues.Where(Movable).Order(StringComparer.Ordinal).ToArray();
        bool SameEvent(IEnumerable<string> candidate) =>
            candidate.Where(k => !Movable(k)).SequenceEqual(ordered) &&
            candidate.Where(Movable).Order(StringComparer.Ordinal).SequenceEqual(settings);
        if (Scan(original, false, clues.Length, null, SameEvent)?.Locator != passage.Range(start, end))
        {
            return null;
        }
        return Scan(alternate, suffix, clues.Length, null, SameEvent);

        Highlight? Scan(Stream stream, bool punctuation, int count, EditionEvidence? pair,
            Func<IEnumerable<string>, bool> matches)
        {
            Highlight? found = null;
            var remaining = 100000;
            foreach (var p in Passages(stream, ct))
            {
                var window = new Queue<Sentence>();
                foreach (var unit in Sentences(p, ct))
                {
                    if (--remaining < 0)
                    {
                        return null;
                    }
                    var sentence = pair == null ? unit :
                        unit with { Clues = pair.Keys(p, unit, ReferenceEquals(stream, original)) };
                    if (window.TryPeek(out var head) && head.Language != sentence.Language)
                    {
                        window.Clear();
                    }
                    if (sentence.Clues.Length == 0)
                    {
                        window.Clear();
                        continue;
                    }
                    window.Enqueue(sentence);
                    while (window.Count > 4 || window.Sum(s => s.Clues.Length) > count)
                    {
                        window.Dequeue();
                    }
                    if (window.Count == 0 || window.Peek().Start >= p.StartLimit ||
                        window.Sum(s => s.Clues.Length) != count)
                    {
                        continue;
                    }
                    var candidate = window.SelectMany(s => s.Clues);
                    if (!matches(candidate))
                    {
                        continue;
                    }

                    var left = window.Peek().Start;
                    var right = sentence.End;
                    if (punctuation && right < p.Text.Length && p.Text[right] is '.' or '!' or '?' or '…')
                    {
                        right++;
                    }
                    if (found != null || right - left > 4000 || pair != null && window.Any(s => pair.UsedAsExample(p, s)) ||
                        p.Range(left, right) is not { } locator)
                    {
                        return null;
                    }
                    found = new(locator, p.Text[left..right]);
                }
            }
            return found;
        }
    }
}
