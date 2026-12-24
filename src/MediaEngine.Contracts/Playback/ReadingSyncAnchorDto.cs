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
public sealed record ReadingSyncTargetDto(Guid? BookId, bool Pending);

public sealed record ReadingSyncMatchDto(Guid BookId, Guid AudioId, Guid AudioWorkId, ReadingSyncAnchorDto Anchor);
