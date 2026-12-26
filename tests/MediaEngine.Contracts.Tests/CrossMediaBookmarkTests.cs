using System.Text.Json;
using MediaEngine.Contracts.Playback;
using Xunit;

namespace MediaEngine.Contracts.Tests;

public class CrossMediaBookmarkTests
{
    [Fact]
    public void OnlyKeptCandidatesProducePairedPrivatePlacements()
    {
        var candidate = new AdaptationCandidate(0, new(PlacementKind.Time, 100, 200),
            new(PlacementKind.Passage, 1, 3, 0, 1), AlignmentEvidence.Phrase, 8, 8, .7);
        var origin = Guid.NewGuid();
        BookmarkReference[] Draft(AlignmentDecision decision) =>
            (candidate with { Decision = decision }).CreatePersonalDraft(origin, "episode", "cut", "novel", "edition");
        Assert.Empty(Draft(AlignmentDecision.Pending));
        Assert.Empty(Draft(AlignmentDecision.RelatedOnly));
        Assert.Empty(Draft(AlignmentDecision.Reject));
        var draft = Draft(AlignmentDecision.Keep);
        Assert.Equal(2, draft.Length);
        Assert.All(draft, mark => Assert.Equal(BookmarkAudience.Personal, mark.Audience));
        Assert.NotNull(draft[0].Moment);
        Assert.Equal(draft[0].Moment, draft[1].Moment);
        Assert.NotEqual(draft[0].Bookmark, draft[1].Bookmark);
        Assert.Equal(candidate.Screen, draft[0].Position);
        Assert.Equal(candidate.Book, draft[1].Position);
    }

    [Fact]
    public void DeliveryPreservesAudienceIdentityAndWithdrawalAcrossRetries()
    {
        var state = new Dictionary<BookmarkKey, BookmarkReference>();
        var mark = new BookmarkReference(BookmarkAudience.Personal, Guid.NewGuid(), Guid.NewGuid(),
            1, "work:1", "edition:1", new(PlacementKind.Time, 8000));
        foreach (var audience in Enum.GetValues<BookmarkAudience>())
        {
            var delta = new BookmarkChange(1, mark with { Audience = audience });
            Assert.True(JsonSerializer.Deserialize<BookmarkChange>(JsonSerializer.Serialize(delta))!.TryApply(state));
            Assert.False(delta.TryApply(state));
        }
        Assert.Equal(4, state.Count);
        var next = mark with { Revision = 2, Position = new(PlacementKind.Time, 9000) };
        Assert.False(new BookmarkChange(2, next).TryApply(state));
        Assert.False(new BookmarkChange(1, next with { EditionReference = "other" }).TryApply(state));
        Assert.True(new BookmarkChange(1, next).TryApply(state));
        Assert.True(new BookmarkChange(1, next with { Withdrawn = true, Revision = 3, Position = null }).TryApply(state));
        Assert.False(new BookmarkChange(1, next).TryApply(state));
        Assert.Equal(3, state.Values.Count(x => x.Position == mark.Position));
        Assert.True(state[new(mark.Audience, mark.Origin, mark.Bookmark)].Withdrawn);
    }

    [Fact]
    public void RejectsInvalidCoordinatesAndLocalPaths()
    {
        Assert.False(new EditionPosition(PlacementKind.Time, 0, 0).IsValid());
        Assert.False(new EditionPosition(PlacementKind.Page, -1).IsValid());
        Assert.False(new EditionPosition(PlacementKind.Passage, 1, 4, 2).IsValid());
        Assert.True(new EditionPosition(PlacementKind.Passage, 1, 4, 2, 145).IsValid());
        Assert.False(new BookmarkReference(BookmarkAudience.World, Guid.NewGuid(), Guid.NewGuid(),
            1, "work:1", "/private/file", new(PlacementKind.Chapter, 1)).IsValid());
    }
}
