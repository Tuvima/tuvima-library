using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    // A parallel track can locate dialogue in another language without machine
    // translation. Only expose the default track. Timing alone never enables a jump.
    internal static SubtitleLine? ParallelCaption(IReadOnlyList<SubtitleLine> lines, Quote quote, long? through)
    {
        var cues = lines.Where(c => c.StartMs < quote.End && c.EndMs > quote.Start)
            .OrderBy(c => c.StartMs).Take(4).ToArray();
        if (cues.Length is 0 or > 3 || cues[0].StartMs < 0 || cues[^1].EndMs > through ||
            Math.Abs(cues[0].StartMs - quote.Start) > 250 || Math.Abs(cues[^1].EndMs - quote.End) > 250 ||
            cues[^1].EndMs - cues[0].StartMs > 15000)
        {
            return null;
        }
        for (var i = 0; i < cues.Length; i++)
        {
            var cue = cues[i];
            if (cue.EndMs <= cue.StartMs || cue.Text.Length > 400 || string.IsNullOrWhiteSpace(cue.Text) ||
                cue.Text.Contains('♪') || cue.Text.Contains('[') ||
                i > 0 && (cue.StartMs < cues[i - 1].EndMs || cue.StartMs - cues[i - 1].EndMs > 2000))
            {
                return null;
            }
        }
        var text = string.Join(" ", cues.Select(c => c.Text));
        return text.Length <= 600 ? new(0, cues[0].StartMs, cues[^1].EndMs, text) : null;
    }

    private async Task<Dialogue?> ParallelAsync(MediaEngine.Storage.Playback.AdaptationSource source,
        DialogueBook book, IReadOnlyList<SubtitleLine> lines, (Guid Id, string Language, string Stamp) track,
        StoryMomentRequest request, long at, CancellationToken ct)
    {
        var other = await subtitles.GetLinesAsync(track.Id, ct);
        if (other.Count is 0 or > 12000 || other.Sum(x => (long)x.Text.Length) > 1000000)
        {
            return null;
        }
        var quotes = book.Quotes(other, request.BookSpine, request.BookWord, at, ct).Take(65).ToArray();
        if (quotes.Length is 0 or > 64)
        {
            return null;
        }
        var best = quotes.MaxBy(q => q.Length)!;
        if (quotes.Any(q => q.Spine != best.Spine || q.Start < best.Start || q.End > best.End ||
            q.Word < best.Word || q.Word + q.Length > best.Word + best.Length) ||
            ParallelCaption(lines, best, request.BookSpine == null ? at : null) is not { } cue ||
            request.BookSpine == null && at - cue.StartMs >= 45000 ||
            book.QuotedPassage(best, request.BookWord) is not { } passage ||
            book.Preview(passage, ct) is not { } preview ||
            !store.DialogueTracks(source.Screen).Contains(track))
        {
            return null;
        }
        var item = new AdaptationCandidate(0, new(PlacementKind.Time, cue.StartMs, cue.EndMs),
            passage, AlignmentEvidence.Similarity, 0, 0, 0);
        return new(source, item, preview.Text, cue.Text, cue.StartMs, cue.EndMs, true);
    }

    internal sealed partial class DialogueBook
    {
        internal EditionPosition? QuotedPassage(Quote quote, int? word)
        {
            var words = _words[quote.Spine];
            var offset = Math.Max(0, quote.Word - 25);
            var span = words[offset..Math.Min(words.Length, offset + 90)];
            return word < offset || word >= offset + span.Length ? null :
                new(PlacementKind.Passage, offset, offset + span.Length - 1, quote.Spine, ReadingSyncIndex.Check(span));
        }
    }
}
