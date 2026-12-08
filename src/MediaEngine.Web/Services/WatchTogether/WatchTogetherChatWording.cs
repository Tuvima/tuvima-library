using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// Every sentence the Watch Together chat shows, in one place (watch-together spec v3 D15, v4 D31 to D33). The first-use card is fixed by the spec and
/// reviewed with the company's lawyer before beta, and so is any wording about children: change it here and nowhere else. "Library" is the app;
/// "Tuvima" is only the company that runs chat, and "Tuvima ID" is the separate sign-in service. Nothing here is built from a person's chat text.
/// </summary>
public static class WatchTogetherChatWording
{
    /// <summary>The one line offered with the chat switch: what turning chat on means.</summary>
    public const string OfferLine = "Chat in Watch Together rooms through Tuvima";

    /// <summary>The Chat button's name, and the heading until the room says the server's own name.</summary>
    public const string ChatLabel = "Chat";

    public const string UnreadLabel = "New messages";

    public const string CloseLabel = "Close chat";

    public const string FirstUseTitle = "Before you chat";

    /// <summary>The first-use card, one point per line (spec v3 D15): shown once for each profile.</summary>
    public static readonly IReadOnlyList<string> FirstUsePoints =
    [
        "Chat goes through Tuvima, not through this Library.",
        "It is not end-to-end encrypted.",
        "Tuvima can read it while it is kept.",
        "It is kept only while the session lasts, and deleted within 10 minutes after it ends.",
        "Reports go to Tuvima staff with a few earlier messages.",
        "The film and your Library's details are never sent.",
    ];

    public const string FirstUseAccept = "Chat";

    public const string FirstUseDecline = "Not now";

    public const string LapseTitle = "Chat is paused";

    public const string LapseBody = "The plan that covers chat has ended. Watching together carries on as before.";

    public const string Unavailable = "Chat is unavailable";

    public const string NeedsTuvimaId = "To chat, sign in to Library with Tuvima ID.";

    public const string Connecting = "Joining the chat";

    public const string TryAgain = "Try again";

    public const string DismissNote = "Close note";

    public const string ChatSwitchLabel = "Chat for this session";

    public const string ChatOffNote = "Chat is off for this session.";

    public const string Empty = "No messages yet. Messages are not kept for people who join later.";

    public const string ComposerLabel = "Write a message";

    public const string SendLabel = "Send";

    public const string MessageOptions = "Message options";

    public const string MuteLabel = "Mute";

    public const string UnmuteLabel = "Unmute";

    public const string BlockLabel = "Block";

    public const string UnblockLabel = "Unblock";

    public const string ReportLabel = "Report";

    public const string CancelLabel = "Cancel";

    public const string ReportTitle = "Report this message";

    public const string ReportNoteLabel = "Add a note (optional)";

    public const string ReportSend = "Send report";

    public const string ReportSent = "Report sent.";

    public const string Removed = "You were removed from chat.";

    public const string Closed = "The chat room has closed.";

    public const string RemoveFromChat = "Remove from chat";

    public const string UndoRemoveFromChat = "Undo";

    public const string PeopleLabel = "People in this session";

    public const string ReactionsLabel = "Reactions";

    /// <summary>The four reactions, in order: the Social code and the word on the button.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> Reactions =
    [
        ("laugh", "Laugh"),
        ("wow", "Wow"),
        ("heart", "Heart"),
        ("sad", "Sad"),
    ];

    /// <summary>The four report reasons, in order: the Social code and the plain sentence.</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> ReportReasons =
    [
        ("threat_of_violence", "A threat of violence"),
        ("danger_to_someone", "Someone may be in danger"),
        ("illegal_content", "Illegal content"),
        ("child_safety", "A child may not be safe"),
    ];

    /// <summary>Said after a person's name in the room's own list: "Maya is typing", "Maya joined", "Maya left", "Maya reacted: Laugh".</summary>
    public const string TypingSuffix = "is typing";

    public const string JoinedSuffix = "joined";

    public const string LeftSuffix = "left";

    public const string ReactedPrefix = "reacted:";

    /// <summary>What the room's list (drawn by the browser, so chat text never reaches the server) needs in words.</summary>
    public static object ForBrowser() => new
    {
        typing = TypingSuffix,
        joined = JoinedSuffix,
        left = LeftSuffix,
        reacted = ReactedPrefix,
        options = MessageOptions,
        composer = ComposerLabel,
        note = ReportNoteLabel,
        empty = Empty,
        reactions = Reactions.ToDictionary(reaction => reaction.Code, reaction => reaction.Label),
    };

    /// <summary>The quiet note for the three limits Social holds every server to (contract 14.6), shown only when one is reached.</summary>
    public static string RoomsNote(int rooms) => $"This server can have {rooms} chat rooms open at once, and they are all in use.";

    public static string SeatsNote(int seats) => $"A chat room has {seats} seats, and all of them are taken.";

    public static string CharsNote(int chars) => $"A message can be up to {chars} characters.";

    /// <summary>The quiet note for a refusal on the live connection (<c>unavailable</c> with a reason); the connection's own words, never an error code.</summary>
    public static string NoteForUnavailable(string? reason, WatchTogetherChatCapsDto caps) => reason switch
    {
        "server_off" => "Chat is not switched on for this server right now.",
        "full" => SeatsNote(caps.People),
        "not_allowed" => "Chat is not open to you in this room.",
        _ => Unavailable,
    };

    /// <summary>The quiet note for a refused action (switch, seat); null when the screen says it another way.</summary>
    public static string? NoteForRefusal(string? code, WatchTogetherChatCapsDto caps) => code switch
    {
        WatchTogetherChatErrors.RoomLimit => RoomsNote(caps.Rooms),
        WatchTogetherChatErrors.NeedsTuvimaId => NeedsTuvimaId,
        WatchTogetherChatErrors.ChatOff => ChatOffNote,
        WatchTogetherChatErrors.NotInPlan => null,
        _ => Unavailable,
    };

    /// <summary>The note for an error frame the room sent back; most are the person's own pace and say nothing.</summary>
    public static string? NoteForError(string? code, WatchTogetherChatCapsDto caps) => code switch
    {
        "too_long" => CharsNote(caps.Chars),
        "report_limit" => "Too many reports for now. Try again later.",
        _ => null,
    };
}
