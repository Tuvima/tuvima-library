namespace MediaEngine.Contracts.Playback;

/// <summary>A matched narration excerpt. Spine and word positions are zero-based. Times belong to one audio file.</summary>
public sealed record ReadingSyncAnchorDto(
    int SpineIndex, int FirstWord, int LastWord, long StartMs, long EndMs, int MatchedWords, uint WordCheck)
{
    public bool IsSentence { get; init; }

    // Short sentences require a second checksum over six consecutive verified
    // words, including the sentence. Older readers reject the short span.
    public int ContextBefore { get; init; }
    public uint? ContextCheck { get; init; }
}

/// <summary>Availability of a position check. No transcript or profile progress.</summary>
public sealed record ReadingSyncTargetDto(Guid? BookId, bool Pending)
{
    public IReadOnlyList<ReadingChapterLabelDto> ChapterLabels { get; init; } = [];
}

/// <summary>A playback-only label for an existing opening in an accessible recording.</summary>
public sealed record ReadingChapterLabelDto(Guid AudioId, int Marker, long StartMs, string Title);

/// <summary>A file time or a word in a single EPUB section. Never carries book text.</summary>
public sealed record ReadingSyncHint(Guid ProfileId, long? PositionMs, int? SpineIndex, int? Word)
{
    public const string LeadHeader = "X-Tuvima-Reading-Sync-Lead-Ms";

    // Only interpolate between verified passages in a single file. The estimate
    // selects an excerpt for Whisper and is never itself a playback destination.
    public static (Guid Audio, long Position)? Estimate(IEnumerable<ReadingSyncMatchDto> matches, int word)
    {
        var groups = matches.GroupBy(m => m.AudioId).ToArray();
        if (groups.Length != 1 || word < 0 || groups[0].Select(m => m.Anchor.SpineIndex).Distinct().Count() != 1)
        {
            return null;
        }
        var anchors = groups[0].Select(m => m.Anchor).OrderBy(a => a.FirstWord).ToArray();
        var left = anchors.LastOrDefault(a => a.FirstWord <= word);
        var right = anchors.FirstOrDefault(a => a.FirstWord > word);
        if (left == null || right == null || left.StartMs >= right.StartMs)
        {
            return null;
        }
        var fraction = (double)(word - left.FirstWord) / (right.FirstWord - left.FirstWord);
        return (groups[0].Key, left.StartMs + (long)((right.StartMs - left.StartMs) * fraction));
    }
}

public sealed record ReadingSyncMatchDto(Guid BookId, Guid AudioId, Guid AudioWorkId, ReadingSyncAnchorDto Anchor);
