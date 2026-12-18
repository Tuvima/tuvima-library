namespace MediaEngine.Contracts.Playback;

/// <summary>A matched narration excerpt. Spine and word positions are zero-based. Times belong to one audio file.</summary>
public sealed record ReadingSyncAnchorDto(
    int SpineIndex, int FirstWord, int LastWord, long StartMs, long EndMs, int MatchedWords);
