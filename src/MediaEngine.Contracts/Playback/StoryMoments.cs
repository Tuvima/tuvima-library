namespace MediaEngine.Contracts.Playback;

// Phone requests use the followed file, never just a work or series id.
public sealed record StoryMomentRequest(Guid ProfileId, Guid WorkId, double PositionSeconds,
    bool IncludeChoices = false, string? Search = null, bool Suggest = false);

public sealed record StoryBookmarkLink(Guid ProfileId, Guid Scene, Guid? Narration, Guid? RemoveNarration = null);

public sealed record StoryMark(Guid Id, Guid Asset, Guid Work, string Title, string? Label, double Seconds);

public sealed record StoryMoment(StoryMark Mark, StoryMark[] Related, ReadingSyncMatchDto? Passage);

public sealed record StoryMention(string Term, ReadingSyncMatchDto Passage);

public sealed record StoryMoments(StoryMoment[] Saved, StoryMark[] Choices,
    ReadingSyncMatchDto? Current, StoryMention[] Mentions);
