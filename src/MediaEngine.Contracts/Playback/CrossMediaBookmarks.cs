namespace MediaEngine.Contracts.Playback;

/// <summary>Audience is part of identity. Identical positions never merge across audiences.</summary>
public enum BookmarkAudience { Personal, Shared, Library, World }

public enum PlacementKind { Time, Passage, Page, Chapter }

/// <summary>File-relative milliseconds or zero-based edition coordinates. No private text.</summary>
public sealed record EditionPosition(
    PlacementKind Kind, long Start, long? End = null, int? SpineIndex = null, uint? WordCheck = null)
{
    public bool IsValid() => Start >= 0 && (End == null || End >= Start) && Kind switch
    {
        PlacementKind.Time => (End == null || End > Start) && SpineIndex == null && WordCheck == null,
        PlacementKind.Passage => SpineIndex >= 0 && WordCheck != null && End is >= 0 and <= int.MaxValue,
        PlacementKind.Page or PlacementKind.Chapter => Start <= int.MaxValue && End == null &&
            SpineIndex == null && WordCheck == null,
        _ => false
    };
}

/// <summary>Portable projection only. The receiver resolves the edition and checks its own access.
/// Origin and revision survive redelivery, corrections and withdrawal. No note, local asset or recipient identifiers.</summary>
public sealed record BookmarkReference(
    BookmarkAudience Audience, Guid Origin, Guid Bookmark, long Revision, string WorkReference,
    string EditionReference, EditionPosition? Position, bool Withdrawn = false, Guid? Moment = null)
{
    public bool IsValid() => Enum.IsDefined(Audience) && Origin != Guid.Empty && Bookmark != Guid.Empty &&
        Revision > 0 && Moment != Guid.Empty && ValidReference(WorkReference) && ValidReference(EditionReference) &&
        (Withdrawn ? Position == null : Position?.IsValid() == true);

    private static bool ValidReference(string? value) => value is { Length: > 0 and <= 160 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is ':' or '-' or '_' or '.');
}

/// <summary>Apply only after authenticating the origin and authorizing the audience locally.
/// Persist withdrawals so out-of-order delivery cannot restore deleted placements.</summary>
public readonly record struct BookmarkKey(BookmarkAudience Audience, Guid Origin, Guid Bookmark);

public sealed record BookmarkChange(int SchemaVersion, BookmarkReference Reference)
{
    public const int CurrentVersion = 1;

    public bool TryApply(IDictionary<BookmarkKey, BookmarkReference> state)
    {
        if (SchemaVersion != CurrentVersion || Reference?.IsValid() != true)
        {
            return false;
        }
        var key = new BookmarkKey(Reference.Audience, Reference.Origin, Reference.Bookmark);
        if (state.TryGetValue(key, out var previous) &&
            (previous.Revision >= Reference.Revision || previous.Moment != Reference.Moment ||
             previous.WorkReference != Reference.WorkReference ||
             previous.EditionReference != Reference.EditionReference))
        {
            return false;
        }
        state[key] = Reference;
        return true;
    }
}

public enum AlignmentEvidence { Phrase, Similarity, Corroborated }
public enum AlignmentDecision { Pending, Keep, RelatedOnly, Reject, PassageOmitted, ScreenOnly }

/// <summary>Review guidance only. Even a likely event requires an explicit decision.</summary>
public enum SceneAssessment { CheckContext, LikelyEvent, PossibleReference, RepeatedPassage, WeakEvidence }

/// <summary>Possible action, name and focus word from a local comparison. Never a verified identity.</summary>
public sealed record EventEvidence(string? Action, string? Participant, bool Additional, string Focus);

/// <summary>Approximate cross-adaptation review candidate. Never a verified appearance or playback seek.</summary>
public sealed record AdaptationCandidate(
    int Index, EditionPosition Screen, EditionPosition Book, AlignmentEvidence Evidence,
    int SharedWords, int PhraseLength, double Score, AlignmentDecision Decision = AlignmentDecision.Pending, bool Corrected = false,
    SceneAssessment Assessment = SceneAssessment.CheckContext, int OtherScreens = 0, bool ContextAdjusted = false, EventEvidence? Event = null)
{
    /// <summary>Create independent private placements for one reviewed moment. No persistence or sharing.</summary>
    public BookmarkReference[] CreatePersonalDraft(Guid origin, string screenWork, string screenEdition,
        string bookWork, string bookEdition)
    {
        if (Decision != AlignmentDecision.Keep || Screen.Kind != PlacementKind.Time ||
            Book.Kind != PlacementKind.Passage)
        {
            return [];
        }
        var moment = Guid.NewGuid();
        BookmarkReference[] pair =
        [
            new(BookmarkAudience.Personal, origin, Guid.NewGuid(), 1, screenWork, screenEdition, Screen, Moment: moment),
            new(BookmarkAudience.Personal, origin, Guid.NewGuid(), 1, bookWork, bookEdition, Book, Moment: moment)
        ];
        return pair.All(x => x.IsValid()) ? pair : [];
    }
}

public sealed record AdaptationRequest(
    Guid ProfileId, Guid BookAssetId, Guid? SubtitleTrackId = null, bool UseSpeech = false, bool UseLocalAi = false);

public sealed record AdaptationReview(
    Guid ProfileId, Guid BookAssetId, string Revision, int Index, AlignmentDecision Decision, long ExpectedVersion,
    EditionPosition? Replacement = null, Guid? SubtitleTrackId = null, bool UseSpeech = false, bool UseLocalAi = false);

public sealed record AdaptationResult(
    Guid ScreenAssetId, Guid BookAssetId, Guid? SubtitleTrackId, string Revision, bool UsedSpeech,
    long Version, AdaptationCandidate[] Candidates);

public sealed record AdaptationBook(Guid AssetId, string Title, string? Author, string? Year);
public sealed record AdaptationSearch(Guid ProfileId, string Query);

public sealed record PassageRequest(AdaptationRequest Pair, string Revision, int Index,
    EditionPosition? Position = null, string? Search = null);

/// <summary>Transient evidence for the authorized editor. Never saved with the comparison.</summary>
public sealed record PassagePreview(string? Subtitle, string Text, EditionPosition Position,
    EditionPosition? Previous, EditionPosition? Next, string? Heading);
