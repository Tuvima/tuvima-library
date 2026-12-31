namespace MediaEngine.Contracts.Playback;

// Phone requests use the followed file, never just a work or series id.
public sealed record StoryMomentRequest(Guid ProfileId, Guid WorkId, double PositionSeconds,
    bool IncludeChoices = false, string? Search = null, bool Suggest = false, bool RevealKeptScene = false,
    bool CompareVersions = false, ReadingSyncMatchDto? SelectedRecording = null, int? BookSpine = null, int? BookWord = null);

public sealed record StoryBookmarkLink(Guid ProfileId, Guid Scene, Guid? Narration, Guid? RemoveNarration = null);

public sealed record StoryMark(Guid Id, Guid Asset, Guid Work, string Title, string? Label, double Seconds);

public sealed record StoryMoment(StoryMark Mark, StoryMark[] Related, ReadingSyncMatchDto? Passage);

public sealed record StoryMention(string Term, ReadingSyncMatchDto Passage);

/// <summary>Explicit, transient reveal of one previously reviewed scene. Never persisted as a bookmark.</summary>
public sealed record KeptScenePassage(string Title, long StartMs, string? Heading, string Text);

public sealed record VersionSide(string Kind, string Title, int? Chapter = null, long? AtMs = null, string? Text = null);
public sealed record VersionComparison(VersionSide First, VersionSide Second, ReadingSyncMatchDto? Narration = null,
    VersionSide? OtherCut = null, EditionPosition? Passage = null, Guid? BookAsset = null,
    Guid? ScreenAsset = null, Guid? ScreenWork = null, bool Reordered = false, bool Automatic = false,
    AdaptationReview? Suggestion = null);

public sealed record StoryMoments(StoryMoment[] Saved, StoryMark[] Choices,
    ReadingSyncMatchDto? Current, StoryMention[] Mentions, KeptScenePassage? KeptScene = null,
    VersionComparison? Comparison = null);
