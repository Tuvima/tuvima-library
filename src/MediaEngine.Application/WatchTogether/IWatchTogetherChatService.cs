using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// Chat for a Watch Together session (spec watch-together-v4, WT-WP10a; contract section 14). Chat is available only while the plan proof names
/// <c>watch_chat</c>, the server is linked to Tuvima ID, a Tuvima Social address is set, and someone turned chat on for the session. Every call starts
/// from the caller's own authority. The Library opens and closes the room and signs seat tickets; it never carries or keeps chat text, and never
/// sends a title or a path to Tuvima Social.
/// </summary>
public interface IWatchTogetherChatService
{
    /// <summary>Whether chat can be used in the session by the caller, with the heading and caps. Members only.</summary>
    Task<WatchTogetherCall<WatchTogetherChatStatusDto>> GetStatusAsync(RequestAuthority caller, Guid sessionId, CancellationToken ct);

    /// <summary>Any member turns chat on (a room is opened when none is) or off (the room is closed; playback goes on).</summary>
    Task<WatchTogetherCall<WatchTogetherChatStatusDto>> SetChatAsync(RequestAuthority caller, Guid sessionId, bool on, CancellationToken ct);

    /// <summary>
    /// A seat ticket for the caller's own profile, only when the caller is in the session, may watch its title, chat is on, and the profile sits under a
    /// Tuvima ID. A reconnect asks again: every ticket is new, the seat stays the same for the room.
    /// </summary>
    Task<WatchTogetherCall<WatchTogetherChatSeatDto>> GetSeatAsync(RequestAuthority caller, bool requestIsOutside, Guid sessionId, CancellationToken ct);

    /// <summary>An administrator removes the Tuvima ID a profile sits under from this server's chat: every profile under it, in every room.</summary>
    Task<WatchTogetherCall<bool>> RemoveTuvimaIdAsync(RequestAuthority caller, Guid profileId, CancellationToken ct);

    /// <summary>An administrator lets that Tuvima ID back into the chat.</summary>
    Task<WatchTogetherCall<bool>> UndoRemoveTuvimaIdAsync(RequestAuthority caller, Guid profileId, CancellationToken ct);
}
