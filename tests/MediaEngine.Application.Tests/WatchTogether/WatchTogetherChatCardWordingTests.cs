using MediaEngine.Application.WatchTogether;

namespace MediaEngine.Application.Tests.WatchTogether;

/// <summary>
/// The first-use chat card is one text on the Engine (watch-together spec v5 D34), reviewed with the company's lawyer before beta. It says the six
/// things the spec fixes, and nothing else, for every app and the Dashboard.
/// </summary>
public sealed class WatchTogetherChatCardWordingTests
{
    private static string Card => string.Join(' ', WatchTogetherChatCardWording.Points);

    [Fact]
    public void TheCard_SaysChatGoesThroughTuvima_IsNotEndToEndEncrypted_AndTuvimaCanReadItWhileItIsKept()
    {
        Assert.Contains("goes through Tuvima", Card);
        Assert.Contains("not end-to-end encrypted", Card);
        Assert.Contains("Tuvima can read it while it is kept", Card);
    }

    [Fact]
    public void TheCard_SaysChatIsKeptOnlyWhileTheSessionLastsAndDeletedWithinTenMinutes()
    {
        Assert.Contains("only while the session lasts", Card);
        Assert.Contains("within 10 minutes", Card);
    }

    [Fact]
    public void TheCard_SaysReportsGoToStaffWithAFewEarlierMessages_AndFilmAndLibraryDetailsAreNeverSent()
    {
        Assert.Contains("Reports go to Tuvima staff with a few earlier messages", Card);
        Assert.Contains("The film and your Library's details are never sent", Card);
    }

    [Fact]
    public void TheCard_HasSixPoints_AndNeverCallsTheAppTuvima()
    {
        Assert.Equal(6, WatchTogetherChatCardWording.Points.Count);
        foreach (var sentence in WatchTogetherChatCardWording.Points)
        {
            Assert.DoesNotContain("Tuvima Library", sentence);
            Assert.DoesNotContain("the Tuvima app", sentence);
        }
    }

    [Fact]
    public void TheButtons_AreChatAndNotNow()
    {
        Assert.Equal("Before you chat", WatchTogetherChatCardWording.Title);
        Assert.Equal("Chat", WatchTogetherChatCardWording.Accept);
        Assert.Equal("Not now", WatchTogetherChatCardWording.Decline);
    }
}
