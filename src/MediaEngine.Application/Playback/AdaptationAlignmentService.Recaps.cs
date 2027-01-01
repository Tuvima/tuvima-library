using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.Display;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed partial class AdaptationAlignmentService
{
    // Episode order alone is not evidence. Only withhold an automatic opening
    // match when an accessible earlier episode of this show repeats a long line.
    private async Task<bool> RepriseAsync(AdaptationSource source, long start, string caption,
        IReadOnlyDictionary<Guid, DisplayWorkRow> visible, CancellationToken ct)
    {
        if (start >= 90000 || !visible.TryGetValue(source.Screen, out var current) ||
            current.RootWorkId == Guid.Empty || MediaTypeClassifier.Classify(current.MediaType) != MediaType.TV ||
            !int.TryParse(current.SeasonNumber, out var season) || season < 1 ||
            !int.TryParse(current.EpisodeNumber, out var episode) || episode < 1)
        {
            return false;
        }
        var earlier = visible.Values.Where(x => x.RootWorkId == current.RootWorkId && x.WorkId != current.WorkId &&
            MediaTypeClassifier.Classify(x.MediaType) == MediaType.TV &&
            int.TryParse(x.SeasonNumber, out var s) && s > 0 &&
            int.TryParse(x.EpisodeNumber, out var e) && e > 0 && (s < season || s == season && e < episode))
            .Select(x => x.AssetId).ToHashSet();
        if (earlier.Count == 0)
        {
            return false;
        }
        var peers = store.LinkedAssets(source.Book, true, earlier, ct);
        if (peers.Length > 64)
        {
            return true;
        }
        foreach (var id in peers)
        {
            ct.ThrowIfCancellationRequested();
            if (store.Resolve(id, source.Book, null, false)?.Track is not Guid track)
            {
                continue;
            }
            var lines = await subtitles.GetLinesAsync(track, ct);
            if (lines.Count <= 12000 && lines.Sum(l => (long)l.Text.Length) <= 1000000 &&
                RepeatsDialogue(caption, lines, ct))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool RepeatsDialogue(string caption, IReadOnlyList<SubtitleLine> earlier, CancellationToken ct)
    {
        var words = ReadingSyncIndex.Words(caption);
        if (words.Length < 9)
        {
            return false;
        }
        var recent = new Queue<string>();
        long last = -1;
        foreach (var cue in earlier.OrderBy(l => l.StartMs))
        {
            ct.ThrowIfCancellationRequested();
            if (cue.StartMs < 90000 || cue.EndMs <= cue.StartMs || cue.EndMs - cue.StartMs > 15000 ||
                cue.Text.Contains('♪') || cue.Text.Length > 400)
            {
                recent.Clear();
                continue;
            }
            if (cue.StartMs - last is < 0 or > 3000)
            {
                recent.Clear();
            }
            last = cue.EndMs;
            foreach (var word in ReadingSyncIndex.Words(cue.Text))
            {
                recent.Enqueue(word);
                if (recent.Count == 9)
                {
                    if (words.Contains(recent.Peek()) && words.AsSpan().IndexOf(recent.ToArray()) >= 0)
                    {
                        return true;
                    }
                    recent.Dequeue();
                }
            }
        }
        return false;
    }
}
