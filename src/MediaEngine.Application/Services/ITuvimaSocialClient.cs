namespace MediaEngine.Application.Services;

/// <summary>How long a seat ticket lives (contract 14.3: at most 120 seconds). Shared by the server that signs the ticket and the chat that reports when it runs out.</summary>
public static class TuvimaSocialTickets
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(120);
}

/// <summary>What a call to Tuvima Social came to (contract 14.2). Nothing here ever throws to the caller: every failure is one of these.</summary>
public enum TuvimaSocialOutcome
{
    Ok = 0,

    /// <summary>Chat is not set up here: no Tuvima Social address, Tuvima ID not configured, the server not linked, or its key unreadable. Nothing was sent.</summary>
    NotConfigured,

    /// <summary><c>unauthorized</c> (401): the server note was refused or this server is not linked on Tuvima's side.</summary>
    Unauthorized,

    /// <summary><c>chat_not_in_plan</c> (403): the plan has no chat, is paused, or the server is suspended.</summary>
    NotInPlan,

    /// <summary><c>room_limit</c> (429): the server already has the most rooms open. <see cref="TuvimaSocialResult.Limit"/> says how many.</summary>
    RoomLimit,

    /// <summary><c>slow_down</c> (429): too many calls. <see cref="TuvimaSocialResult.RetryAfter"/> says when to try again.</summary>
    SlowDown,

    /// <summary>404: for example no one with that private id has signed in to this server.</summary>
    NotFound,

    /// <summary><c>unavailable</c> (503), Tuvima Social could not be reached, or an answer that cannot be used. Show "Chat is unavailable" and carry on.</summary>
    Unavailable,
}

public record TuvimaSocialResult(TuvimaSocialOutcome Outcome, int? Limit = null, TimeSpan? RetryAfter = null)
{
    public bool IsOk => Outcome == TuvimaSocialOutcome.Ok;
}

public sealed record TuvimaSocialResult<T>(TuvimaSocialOutcome Outcome, T? Value = default, int? Limit = null, TimeSpan? RetryAfter = null)
    : TuvimaSocialResult(Outcome, Limit, RetryAfter);

/// <summary>The space a server has on Tuvima Social: <see cref="Name"/> is the heading people see (the server name the owner chose on Tuvima ID).</summary>
public sealed record TuvimaSocialSpace(string Name, string Status, int OpenRooms);

/// <summary>A room on Tuvima Social. <see cref="RoomId"/> goes into seat tickets; it says nothing about what is being watched.</summary>
public sealed record TuvimaSocialRoom(string RoomId, DateTimeOffset? ClosesAt);

/// <summary>
/// Library's server talking to Tuvima Social (contract section 14): it opens and closes rooms, removes a seat and removes a Tuvima ID from the
/// server's chat, and signs the seat tickets people carry to the room. It carries no chat text and stores nothing.
/// </summary>
public interface ITuvimaSocialClient
{
    /// <summary>Whether a Tuvima Social address is set (and usable) in <c>config/tuvima-id.json</c>. Reads the file only; nothing is sent.</summary>
    bool IsConfigured { get; }

    /// <summary>The address people's apps open the room connection on: Tuvima Social's address with <c>ws</c> or <c>wss</c> and <c>v1/rooms</c>. Null when no address is set.</summary>
    Uri? RoomsAddress { get; }

    Task<TuvimaSocialResult<TuvimaSocialSpace>> GetSpaceAsync(CancellationToken ct = default);

    /// <summary>Opens a room for <paramref name="roomKey"/> (opaque, 1 to 64 characters). The same key while that room is open returns the same room.</summary>
    Task<TuvimaSocialResult<TuvimaSocialRoom>> OpenRoomAsync(string roomKey, int closeAfterMinutes = 360, CancellationToken ct = default);

    Task<TuvimaSocialResult> CloseRoomAsync(string roomId, CancellationToken ct = default);

    /// <summary>That seat leaves the room now and cannot rejoin it.</summary>
    Task<TuvimaSocialResult> RemoveSeatAsync(string roomId, string seat, CancellationToken ct = default);

    /// <summary>Removes a Tuvima ID (by its private id) from the whole space: every profile under it, in every room.</summary>
    Task<TuvimaSocialResult> RemovePersonAsync(string sub, CancellationToken ct = default);

    Task<TuvimaSocialResult> UndoRemovePersonAsync(string sub, CancellationToken ct = default);

    /// <summary>A seat ticket (contract 14.3), signed with the server key, for one profile in one room. Valid for two minutes and used once.</summary>
    Task<TuvimaSocialResult<string>> MakeSeatTicketAsync(string roomId, string sub, string name, string seat, CancellationToken ct = default);
}
