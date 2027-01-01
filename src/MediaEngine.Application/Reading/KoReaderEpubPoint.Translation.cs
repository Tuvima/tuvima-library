using System.Globalization;
using System.Text;

namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    private sealed record TranslationUnit(Sentence Unit, string[] Words, string[] Names, string[] Numbers,
        string[] Opening, string[] Closing);
    private sealed record TranslationHit(string Locator, string Excerpt, TranslationUnit[] Units);

    private static TranslationUnit TranslationTerms(Passage passage, Sentence unit)
    {
        // Normalize only comparison keys. The range and the review excerpt
        // always refer to the original text, including accents and line wraps.
        var text = passage.Text[unit.Start..unit.End].Normalize(NormalizationForm.FormD);
        var folded = new string(text.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        var words = new List<string>();
        var names = new List<string>();
        var numbers = new List<string>();
        var firstBreak = folded.IndexOf(';');
        var lastBreak = folded.LastIndexOf(';');
        var opening = new List<string>();
        var closing = new List<string>();
        foreach (var token in Tokens(folded))
        {
            var word = token.Value;
            if (char.IsDigit(word[0]))
            {
                var digits = 0;
                while (digits < word.Length && char.IsDigit(word[digits]))
                {
                    digits++;
                }
                numbers.Add(word[digits..] is "" or "st" or "nd" or "rd" or "th" ? word[..digits] : word);
            }
            else if (word.Length <= 48 && (word.Length >= 5 || word.Length == 4 && char.IsUpper(word[0])))
            {
                var key = word.ToUpperInvariant();
                words.Add(key);
                if (token.Index < firstBreak)
                {
                    opening.Add(key);
                }
                if (lastBreak >= 0 && token.Index > lastBreak)
                {
                    closing.Add(key);
                }
                if (char.IsUpper(word[0]))
                {
                    names.Add(key);
                }
            }
        }
        return new(unit, words.ToArray(), names.ToArray(), numbers.ToArray(), opening.ToArray(), closing.ToArray());
    }

    private static Highlight? ParallelTranslation(Stream original, Stream alternate, Passage passage,
        Sentence[] units, bool suffix, CancellationToken ct)
    {
        var source = units.Select(s => TranslationTerms(passage, s)).ToArray();
        if (source.Any(s => s.Words.Length < 2) || source.SelectMany(s => s.Words).Distinct().Count() < 4)
        {
            return null;
        }
        var target = FindTranslation(alternate, source, suffix, ct);
        if (target == null || FindTranslation(original, target.Units, false, ct)?.Locator !=
            passage.Range(units[0].Start, units[^1].End))
        {
            return null;
        }
        return new(target.Locator, target.Excerpt);
    }

    // Translations can split a sentence or combine several. Keep the whole
    // consecutive run supported by the selection. A partial match must not
    // pull in adjacent narration or silently lose a sentence on the way back.
    private static TranslationHit? FindTranslation(Stream stream, TranslationUnit[] source, bool suffix, CancellationToken ct)
    {
        var terms = source.SelectMany(s => s.Words).ToHashSet(StringComparer.Ordinal);
        var language = source[0].Unit.Language;
        if (language.Length == 0)
        {
            return null;
        }
        var remaining = 100000;
        TranslationHit? found = null;
        foreach (var p in Passages(stream, ct))
        {
            var run = new List<TranslationUnit>();
            foreach (var unit in Sentences(p, ct))
            {
                if (--remaining < 0)
                {
                    return null;
                }
                var next = unit.Eligible && unit.Language.Length > 0 && unit.Language != language ? TranslationTerms(p, unit) : null;
                if (next == null || next.Words.Where(terms.Contains).Distinct().Take(2).Count() < 2)
                {
                    if (!Finish())
                    {
                        return null;
                    }
                    continue;
                }
                if (run.Count < 5)
                {
                    run.Add(next);
                }
            }
            if (!Finish())
            {
                return null;
            }

            bool Finish()
            {
                // Check smaller windows too. Adjacent copies of the same
                // passage can fail the independence test as a group while
                // each is a valid (and therefore ambiguous) candidate.
                if (run.Count > 4)
                {
                    return false;
                }
                TranslationUnit[]? best = null;
                for (var size = run.Count; size > 0; size--)
                {
                    for (var i = 0; i + size <= run.Count; i++)
                    {
                        if (run[i].Unit.Start >= p.StartLimit)
                        {
                            break;
                        }
                        if (best != null && best[0].Unit.Start <= run[i].Unit.Start &&
                            best[^1].Unit.End >= run[i + size - 1].Unit.End)
                        {
                            continue;
                        }
                        var window = run.GetRange(i, size);
                        if (Correspond(source, window))
                        {
                            if (best != null)
                            {
                                return false;
                            }
                            best = window.ToArray();
                        }
                    }
                }
                if (best != null)
                {
                    var start = best[0].Unit.Start;
                    var end = best[^1].Unit.End;
                    if (suffix && end < p.Text.Length && p.Text[end] is '.' or '?' or '!' or '…')
                    {
                        end++;
                    }
                    if (found != null || end - start > 4000 || p.Range(start, end) is not { } locator)
                    {
                        return false;
                    }
                    found = new(locator, p.Text[start..end], best);
                }
                run.Clear();
                return true;
            }
        }
        return found;
    }

    private static bool Independent(IEnumerable<TranslationUnit> run, TranslationUnit unit, HashSet<string> terms) =>
        unit.Words.Where(terms.Contains).Except(run.Where(u => u != unit).SelectMany(u => u.Words)).Take(2).Count() == 2;

    private static bool Correspond(TranslationUnit[] source, List<TranslationUnit> target)
    {
        if (target.Any(t => t.Unit.Language != target[0].Unit.Language) ||
            !source.SelectMany(s => s.Numbers).SequenceEqual(target.SelectMany(t => t.Numbers)))
        {
            return false;
        }
        static IEnumerable<string> Actions(IEnumerable<TranslationUnit> span) =>
            span.SelectMany(x => x.Unit.Clues).Where(k => k.StartsWith('@'));
        if (!Actions(source).SequenceEqual(Actions(target)))
        {
            return false;
        }
        var a = source.SelectMany(s => s.Words).Distinct().ToArray();
        var b = target.SelectMany(s => s.Words).Distinct().ToArray();
        var shared = a.Intersect(b).ToArray();
        if (shared.Length < 5 && !(shared.Length == 4 && source.Length == 2 && target.Count == 2) ||
            shared.Count(w => w.Length >= 6) < 3 || shared.Length * 6 < Math.Max(a.Length, b.Length))
        {
            return false;
        }
        var common = shared.ToHashSet(StringComparer.Ordinal);
        if (source.Any(s => !Independent(source, s, common)) || target.Any(t => !Independent(target, t, common)))
        {
            return false;
        }

        // A translator can fold an extra sentence into a semicolon clause.
        // Do not silently include or lose an unsupported outer clause.
        static bool Supported(string[] clause, HashSet<string> common) =>
            clause.Length < 2 || clause.Any(common.Contains);
        if (!Supported(source[0].Opening, common) || !Supported(source[^1].Closing, common) ||
            !Supported(target[0].Opening, common) || !Supported(target[^1].Closing, common))
        {
            return false;
        }

        // A modifier can move across its noun. With six independent
        // ordered anchors, allow one lowercase word to travel farther.
        var other = b.Intersect(a).ToArray();
        for (var i = 0; i < shared.Length; i++)
        {
            if (shared[i] == other[i])
            {
                continue;
            }
            var names = source.Concat(target).SelectMany(u => u.Names).ToHashSet(StringComparer.Ordinal);
            if (shared.Length >= 7)
            {
                foreach (var moved in new[] { shared[i], other[i] })
                {
                    if (!names.Contains(moved) && shared.Where(w => w != moved).SequenceEqual(other.Where(w => w != moved)))
                    {
                        return true;
                    }
                }
            }
            return i + 1 < shared.Length && shared[i] == other[i + 1] && shared[i + 1] == other[i] &&
                !(names.Contains(shared[i]) && names.Contains(shared[i + 1])) &&
                shared.AsSpan(i + 2).SequenceEqual(other.AsSpan(i + 2));
        }
        return true;
    }
}
