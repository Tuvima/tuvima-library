using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    internal sealed record Dialogue(AdaptationSource Source, AdaptationCandidate Candidate,
        string Passage, string Caption, long Start, long End, bool Possible = false);

    // The review index ranks proposals. For an automatic jump also require a
    // continuous, distinctive quotation unique across the entire book and track.
    internal sealed record Quote(int Spine, int Word, int Length, long Start, long End, string Text);

    internal sealed partial class DialogueBook(string[] sections, string? language = null)
    {
        internal string Language { get; } = LanguageCode(language);
        private readonly string[][] _words = sections.Select(ReadingSyncIndex.Words).ToArray();

        private AdaptationIndex? _index;

        internal IEnumerable<(AdaptationCandidate Item, string Text)> Exchanges(IReadOnlyList<SubtitleLine> lines,
            int? spine, int? word, long at, CancellationToken ct)
        {
            _index ??= new AdaptationIndex(sections, ct);
            foreach (var item in _index.Exchanges(lines, ct))
            {
                if (spine != null ? item.Book.SpineIndex != spine || word == null || word < item.Book.Start || word > item.Book.End :
                    item.Screen.End > at || at - item.Screen.Start >= 45000)
                {
                    continue;
                }
                var text = string.Join(" ", lines.Where(c => c.StartMs >= item.Screen.Start && c.EndMs <= item.Screen.End)
                    .OrderBy(c => c.StartMs).Select(c => c.Text));
                if (text.Length is > 0 and <= 600)
                {
                    yield return (item, text);
                }
            }
        }

        internal IEnumerable<Quote> Quotes(IReadOnlyList<SubtitleLine> lines, int? spine, int? word, long at, CancellationToken ct)
        {
            if (spine is int section && (section < 0 || section >= _words.Length || word is not >= 0 ||
                word >= _words[section].Length))
            {
                yield break;
            }

            // For a series, compare only dialogue that can occur near the selected word.
            var nearby = spine is int index
                ? _words[index].Skip(Math.Max(0, word!.Value - 89)).Take(179).ToHashSet(StringComparer.Ordinal) : null;
            var timed = lines.OrderBy(x => x.StartMs).ToArray();
            var tokens = timed.Select(x => ReadingSyncIndex.Words(x.Text)).ToArray();
            var transcript = tokens.SelectMany(x => x).ToArray();
            for (var i = 0; i < timed.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var start = timed[i].StartMs;
                if (start < 0 || spine == null && (start > at || at - start >= 45000))
                {
                    continue;
                }
                var phrase = new List<string>();
                for (var j = i; j < timed.Length && j <= i + 2; j++)
                {
                    var cue = timed[j];
                    if (cue.EndMs <= cue.StartMs || cue.EndMs - start > 15000 ||
                        j > i && (cue.StartMs < timed[j - 1].EndMs || cue.StartMs - timed[j - 1].EndMs > 2000) ||
                        spine == null && cue.EndMs > at || cue.Text.Contains('♪') || cue.Text.Length > 400 ||
                        tokens[j].Length == 0 || nearby != null && !tokens[j].All(nearby.Contains))
                    {
                        break;
                    }
                    phrase.AddRange(tokens[j]);
                    if (phrase.Count > 40)
                    {
                        break;
                    }
                    if (phrase.Count < 9 || phrase.Where(x => x.Length >= 3).Distinct().Take(6).Count() < 6)
                    {
                        continue;
                    }
                    var words = phrase.ToArray();
                    if (spine is int s && _words[s].AsSpan().IndexOf(words) < 0)
                    {
                        continue;
                    }
                    var offset = transcript.AsSpan().IndexOf(words);
                    if (offset < 0 || transcript.AsSpan(offset + 1).IndexOf(words) >= 0)
                    {
                        continue;
                    }
                    var location = Unique(words, ct);
                    if (location is not { } hit || spine != null && (hit.Spine != spine ||
                        word < hit.Word - 89 || word > hit.Word + 89))
                    {
                        continue;
                    }
                    yield return new(hit.Spine, hit.Word, words.Length, start, cue.EndMs,
                        string.Join(" ", timed[i..(j + 1)].Select(x => x.Text)));
                }
            }
        }

        private (int Spine, int Word)? Unique(string[] phrase, CancellationToken ct)
        {
            (int, int)? found = null;
            for (var i = 0; i < _words.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var first = _words[i].AsSpan().IndexOf(phrase);
                if (first < 0)
                {
                    continue;
                }
                if (found != null || _words[i].AsSpan(first + 1).IndexOf(phrase) >= 0)
                {
                    return null;
                }
                found = (i, first);
            }
            return found;
        }

        internal PassagePreview? Preview(EditionPosition position, CancellationToken ct) =>
            AdaptationPreview.Find(sections, position, null, null, ct);
    }

    internal async Task<Dialogue?> AutomaticAsync(Guid asset, StoryMomentRequest request, IReadOnlySet<Guid> visible,
        IReadOnlyDictionary<Guid, DisplayWorkRow> files, CancellationToken ct)
    {
        var reading = request.BookSpine != null;
        var ids = store.LinkedAssets(asset, reading, visible, ct);
        if (ids.Length == 0 || ids.Length > (reading ? 64 : 4))
        {
            return null;
        }
        Dialogue? found = null;
        Dialogue? possible = null;
        var ambiguous = false;
        var quoted = false;
        DialogueBook? book = null;
        var at = (long)(request.PositionSeconds * 1000);
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            var source = store.Resolve(reading ? id : asset, reading ? asset : id, null, false);
            if (source?.Track is not Guid track)
            {
                continue;
            }
            var lines = await subtitles.GetLinesAsync(track, ct);
            if (lines.Count is 0 or > 12000 || lines.Sum(x => (long)x.Text.Length) > 1000000)
            {
                continue;
            }
            if (book == null || !reading)
            {
                if (new FileInfo(source.BookPath).Length > 32 * 1024 * 1024)
                {
                    continue;
                }
                var (sections, languageTag) = await AdaptationIndex.ReadSectionsAsync(source.BookPath).ConfigureAwait(false);
                book = new DialogueBook(sections, languageTag);
            }
            var quotes = book.Quotes(lines, request.BookSpine, request.BookWord, at, ct).Take(65).ToArray();
            quoted |= quotes.Length > 0;
            if (quotes.Length == 0)
            {
                if (!quoted && !ambiguous)
                {
                    var tracks = store.DialogueTracks(source.Screen);
                    var language = LanguageCode(tracks.FirstOrDefault(t => t.Id == track).Language);
                    var matches = book.Rewrites(lines, request.BookSpine, request.BookWord, at, ct, language).Take(2).ToArray();
                    if (matches.Length == 0)
                    {
                        matches = book.ContextMatches(lines, request.BookSpine, request.BookWord, at, ct, language).Take(2).ToArray();
                    }
                    if (matches.Length == 0)
                    {
                        matches = book.Exchanges(lines, request.BookSpine, request.BookWord, at, ct).Take(2).ToArray();
                    }
                    foreach (var (item, text) in matches)
                    {
                        if (await RepriseAsync(source, item.Screen.Start, text, files, ct))
                        {
                            continue;
                        }
                        if (possible != null)
                        {
                            ambiguous = true;
                            break;
                        }
                        if (book.Preview(item.Book, ct) is { } preview)
                        {
                            possible = new(source, item, preview.Text, text, item.Screen.Start, item.Screen.End!.Value, true);
                        }
                    }
                    if (matches.Length == 0 && book.Language.Length > 0 && language.Length > 0 &&
                        book.Language != language)
                    {
                        var alternatives = tracks.Where(t => LanguageCode(t.Language) == book.Language).Take(2).ToArray();
                        if (alternatives.Length == 1 &&
                            await ParallelAsync(source, book, lines, alternatives[0], request, at, ct) is { } translated &&
                            !await RepriseAsync(source, translated.Start, translated.Caption, files, ct))
                        {
                            ambiguous = possible != null;
                            possible = translated;
                        }
                    }
                }
                continue;
            }
            if (quotes.Length > 64)
            {
                return null;
            }
            // Populate the same revisioned proposals used by the editor, never a review.
            var result = await MatchAsync(source.Screen, new(request.ProfileId, source.Book), ct);
            if (result?.Revision != source.Revision)
            {
                return null;
            }
            foreach (var item in result.Candidates.Where(x => x.Decision == AlignmentDecision.Pending &&
                x.Evidence == AlignmentEvidence.Phrase && x.PhraseLength >= 9 && !x.ContextAdjusted && !x.Corrected))
            {
                if (reading && (item.Book.SpineIndex != request.BookSpine || request.BookWord < item.Book.Start ||
                    request.BookWord > item.Book.End))
                {
                    continue;
                }
                var quote = quotes.Where(q => q.Spine == item.Book.SpineIndex && q.Word >= item.Book.Start &&
                    q.Word + q.Length - 1 <= item.Book.End && q.Start <= item.Screen.Start && item.Screen.End <= q.End)
                    .OrderByDescending(q => q.Length).FirstOrDefault();
                if (quote == null || book.Preview(item.Book, ct) is not { } preview ||
                    await RepriseAsync(source, quote.Start, quote.Text, files, ct))
                {
                    continue;
                }
                if (found != null || !store.CanSuggest(source, request.ProfileId, item))
                {
                    return null;
                }
                found = new(source, item, preview.Text, quote.Text, quote.Start, quote.End);
            }
        }
        return quoted ? found : ambiguous ? null : possible;
    }

    internal async Task<AdaptationReview?> PrepareReviewAsync(Dialogue match, Guid profile, CancellationToken ct)
    {
        var source = match.Source;
        var result = await MatchAsync(source.Screen, new(profile, source.Book), ct);
        if (result?.Revision != source.Revision)
        {
            return null;
        }
        var item = match.Candidate;
        bool Same(AdaptationCandidate c) => c.Book == item.Book && c.Screen == item.Screen;
        if (!result.Candidates.Any(Same))
        {
            if (!await store.AppendSuggestionAsync(source, item, ct))
            {
                return null;
            }
            result = store.Read(source, profile);
        }
        if (result == null || result.Candidates.FirstOrDefault(Same) is not
            { Decision: AlignmentDecision.Pending, Corrected: false } current ||
            !store.CanSuggest(source, profile, current))
        {
            return null;
        }
        return new(profile, source.Book, source.Revision, current.Index, AlignmentDecision.Pending,
            result.Version, SubtitleTrackId: source.Track);
    }
}
