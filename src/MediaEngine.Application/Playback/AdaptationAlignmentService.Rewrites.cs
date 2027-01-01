using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    internal sealed partial class DialogueBook
    {
        // Deliberately small English action families. These are retrieval clues,
        // never evidence that two events have the same outcome or participants.
        private static string Key(string word) => word switch
        {
            "save" or "saved" or "rescued" or "rescue" or "saving" => "@rescue",
            "escape" or "escaped" or "flee" or "fled" or "escaping" => "@escape",
            "steal" or "stole" or "stolen" or "stealing" => "@steal",
            "kill" or "killed" or "murder" or "murdered" or "slain" or "slew" => "@kill",
            "burned" or "burn" or "burnt" or "burning" => "@burn",
            "abandon" or "abandoned" or "deserted" => "@abandon",
            "conceal" or "concealed" or "hid" or "hidden" or "hide" => "@hide",
            "destroy" or "destroyed" or "wrecked" => "@destroy",
            "kidnap" or "kidnapped" or "abducted" => "@abduct",
            "arrest" or "arrested" or "captured" or "capture" => "@capture",
            "returned" or "return" or "returning" => "@return",
            "discover" or "discovered" or "found" or "find" => "@find",
            "warn" or "warned" or "warning" => "@warn",
            "promised" or "promise" or "swore" or "vowed" => "@promise",
            "ship" or "boat" or "vessel" => "ship",
            "harbour" or "port" or "harbor" => "harbor",
            "sunrise" or "dawn" or "daybreak" => "dawn",
            "sunset" or "dusk" or "nightfall" => "dusk",
            "child" or "kid" => "child",
            "letter" or "message" or "note" => "letter",
            "road" or "street" => "road",
            "house" or "home" => "house",
            "with" or "from" or "that" or "this" or "they" or "them" or "their" or "there" or
            "were" or "have" or "what" or "when" or "where" or "your" or "would" or "will" or
            "could" or "some" or "then" or "been" or "about" or "just" or "into" or "after" or
            "before" or "beside" or "near" or "said" or "only" or "more" or "than" or "through" => "",
            _ => word.Length is >= 4 and <= 60 ? word : ""
        };

        private static bool Negative(string word) =>
            word is "no" or "not" or "never" or "without" or "cannot" or "wont" or "cant" ||
            word is "didnt" or "doesnt" or "dont" or "couldnt" or "wouldnt" or "wasnt" or "isnt" or "shouldnt";

        // Outside the action vocabulary, require a longer ordered sequence.
        // Ignore intervening words, but never count the same clue twice.
        private static bool SameSequence(IEnumerable<string> dialogue, string[] local, HashSet<string> shared)
        {
            if (shared.Count < 6)
            {
                return false;
            }
            var cursor = 0;
            foreach (var key in dialogue.Select(Key).Where(shared.Contains).Distinct())
            {
                while (cursor < local.Length && Key(local[cursor]) != key)
                {
                    cursor++;
                }
                if (cursor == local.Length)
                {
                    return false;
                }
                cursor++;
            }
            return true;
        }

        private string[][]? _sceneWords;
        private Dictionary<string, (int Spine, int Word)>? _anchors;

        // Two independently unique landmarks must be close together in both
        // sources. Repeated landmarks cannot disambiguate a flashback or refrain.
        private Dictionary<string, (int Spine, int Word)> Anchors(CancellationToken ct)
        {
            if (_anchors != null)
            {
                return _anchors;
            }
            _sceneWords = new string[_words.Length][];
            var map = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
            for (var s = 0; s < _words.Length; s++)
            {
                ct.ThrowIfCancellationRequested();
                _sceneWords[s] = SceneWords(_words[s], Language);
                for (var w = 0; w < _words[s].Length; w++)
                {
                    var key = Key(_sceneWords[s][w]);
                    if (key.Length > 0 && !key.StartsWith('@') && !map.TryAdd(key, (s, w)))
                    {
                        map[key] = (-1, -1);
                    }
                }
            }
            return _anchors = map;
        }

        internal IEnumerable<(AdaptationCandidate Item, string Text)> Rewrites(IReadOnlyList<SubtitleLine> lines,
            int? spine, int? word, long? at, CancellationToken ct, string? trackLanguage = null)
        {
            var anchors = Anchors(ct);
            var timed = lines.OrderBy(l => l.StartMs).ToArray();
            var language = LanguageCode(trackLanguage);
            var tokens = timed.Select(l => SceneWords(ReadingSyncIndex.Words(l.Text), language)).ToArray();
            var unique = tokens.SelectMany(t => t).Select(Key).CountBy(k => k)
                .Where(p => p.Value == 1 && anchors.TryGetValue(p.Key, out var a) && a.Spine >= 0)
                .ToDictionary(p => p.Key, p => anchors[p.Key]);
            for (var i = 0; i < timed.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var start = timed[i].StartMs;
                if (start < 0 || spine == null && (start > at || at - start >= 45000))
                {
                    continue;
                }
                var keys = new HashSet<string>(StringComparer.Ordinal);
                for (var j = i; j < timed.Length && j <= i + 2; j++)
                {
                    var cue = timed[j];
                    if (cue.EndMs <= cue.StartMs || cue.EndMs - start > 15000 || cue.EndMs > 86400000 ||
                        j > i && (cue.StartMs < timed[j - 1].EndMs || cue.StartMs - timed[j - 1].EndMs > 2000) ||
                        spine == null && cue.EndMs > at || cue.Text.Length > 400 || cue.Text.Contains('♪') ||
                        cue.Text.Contains('[') || tokens[j].Length is 0 or > 40 || tokens[j].Any(Negative))
                    {
                        break;
                    }
                    keys.UnionWith(tokens[j].Select(Key));
                    keys.Remove("");
                    if (keys.Count < 4)
                    {
                        continue;
                    }
                    var hits = keys.Where(unique.ContainsKey).Select(k => unique[k]).ToArray();
                    if (hits.Length < 2 || hits.Any(a => a.Spine != hits[0].Spine))
                    {
                        continue;
                    }
                    var section = hits[0].Spine;
                    var first = hits.Min(h => h.Word);
                    var last = hits.Max(h => h.Word);
                    if (last - first > 28 || spine != null && section != spine)
                    {
                        continue;
                    }
                    var words = _words[section];
                    var offset = Math.Max(0, first - 30);
                    var span = words[offset..Math.Min(words.Length, offset + 90)];
                    if (spine != null && (word == null || word < offset || word >= offset + span.Length))
                    {
                        continue;
                    }
                    var local = _sceneWords![section][Math.Max(0, first - 10)..Math.Min(words.Length, last + 11)];
                    var shared = local.Select(Key).Where(keys.Contains).ToHashSet();
                    var similar = shared.Count >= 5 && shared.Count * 4 >= keys.Count * 3 &&
                        (shared.Any(k => k.StartsWith('@')) || SameSequence(tokens[i..(j + 1)].SelectMany(t => t), local, shared));
                    if (local.Any(Negative) || !similar && !SharedEvent(shared, keys, local) ||
                        !tokens[i].Select(Key).Any(shared.Contains) || !tokens[j].Select(Key).Any(shared.Contains))
                    {
                        continue;
                    }
                    var text = string.Join(" ", timed[i..(j + 1)].Select(l => l.Text));
                    var phrase = ReadingSyncIndex.Words(text);
                    if (span.AsSpan().IndexOf(phrase) >= 0 || Enumerable.Range(0, Math.Max(0, phrase.Length - 8))
                        .Any(k => span.AsSpan().IndexOf(phrase.AsSpan(k, 9)) >= 0))
                    {
                        continue;
                    }
                    yield return (new(0, new(PlacementKind.Time, start, cue.EndMs),
                        new(PlacementKind.Passage, offset, offset + span.Length - 1, section, ReadingSyncIndex.Check(span)),
                        AlignmentEvidence.Similarity, shared.Count, 0, Math.Round((double)shared.Count / keys.Count, 4)), text);
                    break;
                }
            }
        }
    }
}
