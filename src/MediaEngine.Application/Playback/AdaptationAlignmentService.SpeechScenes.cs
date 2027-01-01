using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    // Whisper supplies word timings. Form short utterances for retrieval only.
    // The speech cache retains positions, never audio or recognized dialogue.
    internal static AdaptationCandidate[] AddSpeechScenes(DialogueBook book, AdaptationCandidate[] original,
        IReadOnlyList<SubtitleLine> words, CancellationToken ct, string? audioLanguage = null)
    {
        if (words.Count > 100000 || words.Sum(w => (long)w.Text.Length) > 1000000)
        {
            return original;
        }
        var cues = new List<SubtitleLine>();
        var sorted = words.OrderBy(w => w.StartMs).ToArray();
        for (var first = 0; first < sorted.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var last = first;
            while (last + 1 < sorted.Length && last - first < 31 &&
                sorted[last + 1].StartMs - sorted[last].EndMs is >= 0 and <= 1500 &&
                sorted[last + 1].EndMs - sorted[first].StartMs <= 12000)
            {
                last++;
            }
            cues.Add(new(cues.Count, sorted[first].StartMs, sorted[last].EndMs,
                string.Join(" ", sorted[first..(last + 1)].Select(w => w.Text.Trim()))));
            first = last + 1;
        }

        var results = original.ToList();
        var possible = book.SpokenPairs(sorted, ct)
            .Concat(book.Rewrites(cues, null, null, null, ct, audioLanguage).Select(p => p.Item))
            .Concat(book.ContextMatches(cues, null, null, null, ct, audioLanguage).Select(p => p.Item));
        foreach (var item in possible)
        {
            if (results.Count >= 60)
            {
                break;
            }
            if (!results.Any(c => c.Screen.Start < item.Screen.End + 1000 && item.Screen.Start < c.Screen.End + 1000 ||
                c.Book.SpineIndex == item.Book.SpineIndex && c.Book.Start <= item.Book.End && item.Book.Start <= c.Book.End))
            {
                results.Add(item with { Index = results.Count });
            }
        }
        return results.OrderBy(c => c.Screen.Start).Select((c, i) => c with { Index = i }).ToArray();
    }
}
