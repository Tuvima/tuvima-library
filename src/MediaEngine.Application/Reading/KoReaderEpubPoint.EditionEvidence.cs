namespace MediaEngine.Application.Reading;

internal sealed partial record KoReaderEpubPoint
{
    // This evidence belongs only to the two verified files in the current
    // request. It never becomes a dictionary entry or a saved placement.
    private sealed class EditionEvidence
    {
        private readonly Dictionary<string, string> _source = new();
        private readonly Dictionary<string, string> _target = new();
        private readonly HashSet<string> _examples = new();
        private string? _sourceLanguage;
        private string? _targetLanguage;

        private static string[] Words(Passage passage, Sentence unit) =>
            Tokens(passage.Text[unit.Start..unit.End].Normalize()).Select(m => m.Value).ToArray();

        // Skip sentence-initial capitalization. An isolated name, a chapter
        // number or a matching paragraph index cannot establish alignment.
        private static IEnumerable<string> Marks(string[] words) =>
            words.Where((w, i) => w.All(char.IsDigit) ||
                i > 0 && w.Length >= 4 && char.IsUpper(w[0]) && w.Any(char.IsLower))
                .Select(w => w.ToUpperInvariant());

        // The target is unknown while building the temporary vocabulary.
        // Reject a candidate that turns out to be one of its own examples.
        internal bool UsedAsExample(Passage passage, Sentence unit) =>
            _examples.Count != 0 && _examples.Contains(string.Join(" ", Marks(Words(passage, unit))));

        internal string[] Keys(Passage passage, Sentence unit, bool source)
        {
            if (!unit.Eligible || (source ? _sourceLanguage : _targetLanguage) is { } language && unit.Language != language)
            {
                return [];
            }
            var words = Words(passage, unit);
            var terms = source ? _source : _target;
            var details = terms.Count == 0 ? Marks(words).Select(m => "!" + m) :
                words.Select(w => terms.GetValueOrDefault(w.ToUpperInvariant())).OfType<string>();
            var keys = details.ToList();
            if (keys.Count == 0)
            {
                return [];
            }
            // Keep recognized actions, objects and numbers as vetoes even
            // when they would be too sparse to identify a scene by themselves.
            keys.AddRange(unit.Clues);
            return keys.ToArray();
        }

        internal static EditionEvidence? Create(Stream original, Stream alternate, Passage passage,
            Sentence[] units, CancellationToken ct)
        {
            var evidence = new EditionEvidence();
            var selected = units.Select(s => Words(passage, s)).ToArray();
            var marks = selected.SelectMany(Marks).Distinct().ToArray();
            if (marks.Count(m => char.IsLetter(m[0])) >= 3 &&
                marks.Any(m => m.Length >= 2 && m.All(char.IsDigit)) &&
                selected.All(w => Marks(w).Any()) && selected.Sum(w => w.Length) >= 8)
            {
                return evidence;
            }

            if (selected.SelectMany(w => w).Where(IsTerm).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 3)
            {
                return null;
            }
            var left = Anchors(original, ct);
            if (left == null || left.Count < 6)
            {
                return null;
            }
            var right = Anchors(alternate, ct);
            if (right == null)
            {
                return null;
            }
            // Exclude the highlight itself on both sides. Only unique
            // independent examples can support a correspondence.
            foreach (var words in selected)
            {
                left.Remove(string.Join(" ", Marks(words)));
            }
            var pairs = left.Where(kv => kv.Value?.Language == units[0].Language && right.GetValueOrDefault(kv.Key) != null)
                .Select(kv => (kv.Key, A: kv.Value!, B: right[kv.Key]!)).ToArray();
            if (pairs.Length < 6 || pairs.Any(p => p.B.Language != pairs[0].B.Language))
            {
                return null;
            }
            evidence._examples.UnionWith(pairs.Select(p => p.Key));
            evidence._sourceLanguage = units[0].Language;
            evidence._targetLanguage = pairs[0].B.Language;
            var forward = Signatures(pairs.Select(p => p.A).ToArray());
            var reverse = Signatures(pairs.Select(p => p.B).ToArray());
            foreach (var (signature, word) in forward)
            {
                if (word != null && reverse.GetValueOrDefault(signature) is { } equivalent)
                {
                    evidence._source.Add(word, "=" + word);
                    evidence._target.Add(equivalent, "=" + word);
                }
            }
            var keys = units.Select(s => evidence.Keys(passage, s, true)).ToArray();
            return keys.All(k => k.Length > 0) &&
                keys.SelectMany(k => k).Where(k => k.StartsWith('=')).Distinct().Count() >= 3 ? evidence : null;
        }

        private sealed record Example(string Language, string[] Terms);

        private static bool IsTerm(string word) => word.Length is >= 5 and <= 48 && word.All(char.IsLetter);

        private static Dictionary<string, Example?>? Anchors(Stream stream, CancellationToken ct)
        {
            var index = new Dictionary<string, Example?>();
            var remaining = 100000;
            var termBudget = 200000;
            foreach (var passage in Passages(stream, ct))
            {
                foreach (var unit in Sentences(passage, ct))
                {
                    if (unit.Start >= passage.StartLimit)
                    {
                        break;
                    }
                    if (--remaining < 0 || index.Count > 10000)
                    {
                        return null;
                    }
                    if (!unit.Eligible)
                    {
                        continue;
                    }
                    var words = Words(passage, unit);
                    var marks = Marks(words).ToArray();
                    if (marks.Distinct().Count() < 2 || !marks.Any(m => char.IsLetter(m[0])))
                    {
                        continue;
                    }
                    var key = string.Join(" ", marks);
                    var terms = words.Where(IsTerm).Select(w => w.ToUpperInvariant()).Except(marks).ToArray();
                    if ((termBudget -= terms.Length) < 0)
                    {
                        return null;
                    }
                    if (!index.TryAdd(key, new(unit.Language, terms)))
                    {
                        index[key] = null;
                    }
                }
            }
            return index;
        }

        // A correspondence requires the same pattern of occurrences across
        // at least three aligned sentences. Drop common terms and all ties.
        private static Dictionary<string, string?> Signatures(Example[] examples)
        {
            var occurrences = new Dictionary<string, List<int>>();
            for (var i = 0; i < examples.Length; i++)
            {
                foreach (var term in examples[i].Terms)
                {
                    if (!occurrences.TryGetValue(term, out var positions))
                    {
                        occurrences.Add(term, positions = []);
                    }
                    positions.Add(i);
                }
            }
            var result = new Dictionary<string, string?>();
            foreach (var (word, positions) in occurrences)
            {
                if (positions.Count is < 3 or > 32 || positions.Count * 2 > examples.Length)
                {
                    continue;
                }
                var signature = string.Join(",", positions);
                if (!result.TryAdd(signature, word))
                {
                    result[signature] = null;
                }
            }
            return result;
        }
    }
}
