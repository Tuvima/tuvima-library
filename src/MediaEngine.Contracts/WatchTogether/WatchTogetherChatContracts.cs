using System.Text.Json.Serialization;

namespace MediaEngine.Contracts.WatchTogether;

/// <summary>
/// The wire contract for Watch Together chat (watch-together spec v4, WT-WP10a; self-hosted apps contract section 14). Chat text never passes through
/// the Library: apps open one live connection to Tuvima Social with the seat ticket this server signs. These actions only say whether chat is on,
/// turn it on or off for a session, and hand a member their own seat ticket. A person's private Tuvima ID is never in any answer.
/// </summary>
public static class WatchTogetherChatRoutes
{
    /// <summary>GET: <see cref="WatchTogetherChatStatusDto"/>. POST with <see cref="WatchTogetherChatSwitchDto"/>: turns chat on or off. Under <c>{Base}/sessions/{sessionId}</c>.</summary>
    public const string Chat = "/chat";

    /// <summary>POST: a fresh <see cref="WatchTogetherChatSeatDto"/> for the caller. Under <c>{Base}/sessions/{sessionId}</c>.</summary>
    public const string Seat = "/chat/seat";

    /// <summary>POST <see cref="WatchTogetherChatRemovalDto"/>, administrators only: removes the profile's Tuvima ID from the server's chat. Under <c>{Base}</c>.</summary>
    public const string Removals = "/chat/removals";

    /// <summary>POST <see cref="WatchTogetherChatRemovalDto"/>, administrators only: lets them back. Under <c>{Base}</c>.</summary>
    public const string RemovalsUndo = "/chat/removals/undo";
}

/// <summary>Why chat is not usable by the caller right now (<see cref="WatchTogetherChatStatusDto.Reason"/>). Null when it is on and usable.</summary>
public static class WatchTogetherChatReasons
{
    /// <summary>The server's plan has no chat (or the server is not linked to Tuvima ID).</summary>
    public const string NotInPlan = "not_in_plan";

    /// <summary>Chat is not reachable: no Tuvima Social address, or Tuvima Social cannot be asked. Playback is unaffected.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The caller's profile is not under a Tuvima ID, so it has no seat. Offer "Sign in with Tuvima ID to chat".</summary>
    public const string NeedsTuvimaId = "needs_tuvima_id";

    /// <summary>Chat is available but nobody has turned it on for this session.</summary>
    public const string Off = "off";
}

/// <summary>The <c>code</c> of a refused chat action.</summary>
public static class WatchTogetherChatErrors
{
    public const string NotInPlan = "chat_not_in_plan";

    /// <summary>Tuvima Social could not be asked or is busy (HTTP 503, with <c>Retry-After</c> when it said when). Show "Chat is unavailable".</summary>
    public const string Unavailable = "chat_unavailable";

    /// <summary>The server already has the most chat rooms open (HTTP 409).</summary>
    public const string RoomLimit = "chat_room_limit";

    public const string NeedsTuvimaId = "needs_tuvima_id";

    /// <summary>Chat is off for this session, so there is no room to take a seat in.</summary>
    public const string ChatOff = "chat_off";
}

/// <summary>The fixed caps Tuvima Social holds every server to (contract 14.6), shown as quiet notes.</summary>
public sealed record WatchTogetherChatCapsDto
{
    [JsonPropertyName("people")] public int People { get; init; } = 25;
    [JsonPropertyName("chars")] public int Chars { get; init; } = 500;
    [JsonPropertyName("rooms")] public int Rooms { get; init; } = 3;
}

public sealed record WatchTogetherChatStatusDto
{
    [JsonPropertyName("sessionId")] public Guid SessionId { get; init; }

    /// <summary>The server can offer chat: its plan has chat, it is linked, and a Tuvima Social address is set.</summary>
    [JsonPropertyName("available")] public bool Available { get; init; }

    /// <summary>Chat is on for this session.</summary>
    [JsonPropertyName("on")] public bool On { get; init; }

    /// <summary>A <see cref="WatchTogetherChatReasons"/> value when the caller cannot chat right now; null when they can.</summary>
    [JsonPropertyName("reason")] public string? Reason { get; init; }

    /// <summary>The room heading: the server's name as the owner set it on Tuvima ID. Null until chat is available and the name is known.</summary>
    [JsonPropertyName("heading")] public string? Heading { get; init; }

    [JsonPropertyName("caps")] public WatchTogetherChatCapsDto Caps { get; init; } = new();
}

public sealed record WatchTogetherChatSwitchDto
{
    [JsonPropertyName("on")] public bool On { get; init; }
}

/// <summary>
/// What an app needs to take a seat: the ticket (valid 2 minutes, works once; ask again for every reconnect), the room connection address, and the
/// heading. <see cref="Seat"/> is the caller's own seat name in the room, so the app can tell itself from the others.
/// </summary>
public sealed record WatchTogetherChatSeatDto
{
    [JsonPropertyName("ticket")] public string Ticket { get; init; } = string.Empty;

    /// <summary>The WebSocket address of the room connection (<c>wss://.../v1/rooms</c>, or <c>ws://</c> to a local run).</summary>
    [JsonPropertyName("address")] public string Address { get; init; } = string.Empty;

    [JsonPropertyName("heading")] public string Heading { get; init; } = string.Empty;

    [JsonPropertyName("seat")] public string Seat { get; init; } = string.Empty;

    [JsonPropertyName("expiresAtUtc")] public DateTimeOffset ExpiresAtUtc { get; init; }

    [JsonPropertyName("caps")] public WatchTogetherChatCapsDto Caps { get; init; } = new();
}

/// <summary>An administrator's request to remove (or let back) the Tuvima ID a profile sits under. The Library finds the Tuvima ID; the app never sees it.</summary>
public sealed record WatchTogetherChatRemovalDto
{
    [JsonPropertyName("profileId")] public Guid ProfileId { get; init; }
}
