using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Tests;

/// <summary>
/// The chat wording lives in one class (watch-together spec v3 D15, v4 D32 and D33). The first-use card says the six things the spec fixes, the quiet
/// notes carry the caps Social reports, and the codes the screens send are exactly the ones the chat service accepts.
/// </summary>
public sealed class WatchTogetherChatWordingTests
{
    private static string Card => string.Join(' ', WatchTogetherChatWording.FirstUsePoints);

    [Fact]
    public void TheFirstUseCard_SaysChatGoesThroughTuvima_IsNotEndToEndEncrypted_AndTuvimaCanReadItWhileItIsKept()
    {
        Assert.Contains("goes through Tuvima", Card);
        Assert.Contains("not end-to-end encrypted", Card);
        Assert.Contains("Tuvima can read it while it is kept", Card);
    }

    [Fact]
    public void TheFirstUseCard_SaysChatIsKeptOnlyWhileTheSessionLastsAndDeletedWithinTenMinutes()
    {
        Assert.Contains("only while the session lasts", Card);
        Assert.Contains("within 10 minutes", Card);
    }

    [Fact]
    public void TheFirstUseCard_SaysReportsGoToStaffWithAFewEarlierMessages_AndFilmAndLibraryDetailsAreNeverSent()
    {
        Assert.Contains("Reports go to Tuvima staff with a few earlier messages", Card);
        Assert.Contains("The film and your Library's details are never sent", Card);
    }

    [Fact]
    public void TheOfferLine_IsTheOneTuvimaIdShowsOnItsConsentPage()
    {
        Assert.Equal("Chat in Watch Together rooms through Tuvima", WatchTogetherChatWording.OfferLine);
    }

    [Fact]
    public void TheQuietCapNotes_NameTheNumbersSocialReports_AndNothingElse()
    {
        var caps = new WatchTogetherChatCapsDto();

        Assert.Contains("3 chat rooms", WatchTogetherChatWording.RoomsNote(caps.Rooms));
        Assert.Contains("25 seats", WatchTogetherChatWording.SeatsNote(caps.People));
        Assert.Contains("500 characters", WatchTogetherChatWording.CharsNote(caps.Chars));
        Assert.Contains("25 seats", WatchTogetherChatWording.NoteForUnavailable("full", caps));
        Assert.Contains("500 characters", WatchTogetherChatWording.NoteForError("too_long", caps)!);
        Assert.Contains("3 chat rooms", WatchTogetherChatWording.NoteForRefusal(WatchTogetherChatErrors.RoomLimit, caps)!);
    }

    [Theory]
    [InlineData("slow_down")]
    [InlineData("empty")]
    [InlineData("bad_frame")]
    public void AnErrorFrameAboutThePeoplesOwnPace_SaysNothing(string code)
    {
        Assert.Null(WatchTogetherChatWording.NoteForError(code, new WatchTogetherChatCapsDto()));
    }

    [Theory]
    [InlineData("server_off")]
    [InlineData("not_allowed")]
    [InlineData("try_later")]
    [InlineData("something_new")]
    public void EveryUnavailableReason_GivesAPlainSentenceNeverACode(string reason)
    {
        var note = WatchTogetherChatWording.NoteForUnavailable(reason, new WatchTogetherChatCapsDto());

        Assert.False(string.IsNullOrWhiteSpace(note));
        Assert.DoesNotContain("_", note);
    }

    [Fact]
    public void TheUnavailableSentence_IsTheContractsOwnWords()
    {
        Assert.Equal("Chat is unavailable", WatchTogetherChatWording.Unavailable);
        Assert.Equal(WatchTogetherChatWording.Unavailable, WatchTogetherChatWording.NoteForUnavailable("try_later", new WatchTogetherChatCapsDto()));
    }

    [Fact]
    public void TheFourReactionsAndFourReportReasons_AreTheCodesTheChatServiceAccepts()
    {
        Assert.Equal(["laugh", "wow", "heart", "sad"], WatchTogetherChatWording.Reactions.Select(reaction => reaction.Code));
        Assert.Equal(
            ["threat_of_violence", "danger_to_someone", "illegal_content", "child_safety"],
            WatchTogetherChatWording.ReportReasons.Select(reason => reason.Code));
    }

    [Fact]
    public void NoSentenceCallsTheAppTuvima()
    {
        var sentences = WatchTogetherChatWording.FirstUsePoints
            .Append(WatchTogetherChatWording.LapseBody)
            .Append(WatchTogetherChatWording.NeedsTuvimaId)
            .Append(WatchTogetherChatWording.Empty);

        foreach (var sentence in sentences)
        {
            Assert.DoesNotContain("Tuvima Library", sentence);
            Assert.DoesNotContain("the Tuvima app", sentence);
        }
    }
}
