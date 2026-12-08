using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using MediaEngine.Application.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.WatchTogether;

/// <summary>
/// What the Watch Together rooms tell the chat when they change (spec watch-together-v4 D30): the session is over, or a profile left it. Both are
/// fire and forget from the rooms' side and never throw.
/// </summary>
public interface IWatchTogetherChatLifecycle
{
    /// <summary>The session ended: its chat room, when one was opened, is closed and forgotten.</summary>
    Task SessionEndedAsync(Guid sessionId);

    /// <summary>The profile left the session (or was taken out): its seat, when it had one, is removed from the chat room.</summary>
    Task MemberLeftAsync(Guid sessionId, Guid profileId);
}

/// <summary>
/// The chat side of each running Watch Together session, held in memory only like the rooms themselves: whether chat is on, the Tuvima Social room
/// opened for it, and the seat each profile was given. A room is opened on demand when someone turns chat on, never at session start. Nothing about
/// the film (title, file, path) goes to Tuvima Social: the room key is the session id and nothing else. The Library never holds chat text.
/// </summary>
public sealed class WatchTogetherChatRooms(ITuvimaSocialClient social, TimeProvider clock, ILogger<WatchTogetherChatRooms> logger) : IWatchTogetherChatLifecycle
{
    /// <summary>How long a heading read from Tuvima Social is reused, so a status read never costs a call each time.</summary>
    private static readonly TimeSpan HeadingLife = TimeSpan.FromMinutes(5);

    /// <summary>A room closes by itself after this long, so a forgotten one never holds one of the server's three open rooms (contract 14.2).</summary>
    public const int CloseAfterMinutes = 360;

    private sealed class RoomState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public string? RoomId { get; set; }
        public bool Ended { get; set; }
        public Dictionary<Guid, string> Seats { get; } = [];
    }

    private readonly ConcurrentDictionary<Guid, RoomState> _rooms = new();
    private readonly object _headingGate = new();
    private string? _heading;
    private DateTimeOffset _headingUntil;

    /// <summary>True while chat is on for the session (a Tuvima Social room is open for it).</summary>
    public bool IsOn(Guid sessionId) => _rooms.TryGetValue(sessionId, out var state) && state is { Ended: false, RoomId: not null };

    /// <summary>The Tuvima Social room of the session, or null when chat is off.</summary>
    public string? RoomIdOf(Guid sessionId) => _rooms.TryGetValue(sessionId, out var state) && !state.Ended ? state.RoomId : null;

    /// <summary>The heading people see (the server's name as set on Tuvima ID), reused for a few minutes.</summary>
    public async Task<TuvimaSocialResult<string>> GetHeadingAsync(CancellationToken ct)
    {
        lock (_headingGate)
        {
            if (_heading is not null && clock.GetUtcNow() < _headingUntil)
            {
                return new TuvimaSocialResult<string>(TuvimaSocialOutcome.Ok, _heading);
            }
        }

        var space = await social.GetSpaceAsync(ct).ConfigureAwait(false);
        if (!space.IsOk || space.Value is null)
        {
            return new TuvimaSocialResult<string>(space.Outcome, null, space.Limit, space.RetryAfter);
        }

        lock (_headingGate)
        {
            _heading = space.Value.Name;
            _headingUntil = clock.GetUtcNow() + HeadingLife;
        }

        return new TuvimaSocialResult<string>(TuvimaSocialOutcome.Ok, space.Value.Name);
    }

    /// <summary>Opens the session's chat room when it is not open yet. The same session never opens a second room.</summary>
    public async Task<TuvimaSocialResult> TurnOnAsync(Guid sessionId, CancellationToken ct)
    {
        var state = _rooms.GetOrAdd(sessionId, _ => new RoomState());
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (state.Ended)
            {
                return new TuvimaSocialResult(TuvimaSocialOutcome.Unavailable);
            }

            if (state.RoomId is not null)
            {
                return new TuvimaSocialResult(TuvimaSocialOutcome.Ok);
            }

            // The key is the session id and nothing about what is being watched (contract 14.2: opaque, server-made).
            var opened = await social.OpenRoomAsync(sessionId.ToString("N"), CloseAfterMinutes, ct).ConfigureAwait(false);
            if (opened.IsOk && opened.Value is not null)
            {
                state.RoomId = opened.Value.RoomId;
                return new TuvimaSocialResult(TuvimaSocialOutcome.Ok);
            }

            return new TuvimaSocialResult(opened.Outcome, opened.Limit, opened.RetryAfter);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>Closes the session's chat room (playback is untouched). Everyone in it is told it closed.</summary>
    public async Task TurnOffAsync(Guid sessionId, CancellationToken ct)
    {
        if (!_rooms.TryGetValue(sessionId, out var state))
        {
            return;
        }

        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await CloseAsync(sessionId, state, markEnded: false, ct).ConfigureAwait(false);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>
    /// The seat of the profile in the session's chat room: made once (16 random bytes, base64url) and kept for the room, so a reconnect with a
    /// fresh ticket is the same seat. Null when chat is off.
    /// </summary>
    public async Task<string?> SeatAsync(Guid sessionId, Guid profileId, CancellationToken ct)
    {
        if (!_rooms.TryGetValue(sessionId, out var state))
        {
            return null;
        }

        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (state.Ended || state.RoomId is null)
            {
                return null;
            }

            if (!state.Seats.TryGetValue(profileId, out var seat))
            {
                seat = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
                state.Seats[profileId] = seat;
            }

            return seat;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    public async Task SessionEndedAsync(Guid sessionId)
    {
        if (!_rooms.TryGetValue(sessionId, out var state))
        {
            return;
        }

        try
        {
            await state.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await CloseAsync(sessionId, state, markEnded: true, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                state.Gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best effort: the room closes by itself at its closing time, and nothing here waits on this.
            logger.LogWarning("Closing a Watch Together chat room failed ({Error}).", ex.GetType().Name);
        }
    }

    public async Task MemberLeftAsync(Guid sessionId, Guid profileId)
    {
        if (!_rooms.TryGetValue(sessionId, out var state))
        {
            return;
        }

        try
        {
            await state.Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (state.Ended || state.RoomId is not { } roomId || !state.Seats.Remove(profileId, out var seat))
                {
                    return;
                }

                var removed = await social.RemoveSeatAsync(roomId, seat).ConfigureAwait(false);
                if (!removed.IsOk)
                {
                    logger.LogInformation("A Watch Together chat seat could not be removed from Tuvima Social ({Outcome}).", removed.Outcome);
                }
            }
            finally
            {
                state.Gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Removing a Watch Together chat seat failed ({Error}).", ex.GetType().Name);
        }
    }

    /// <summary>Closes the room and forgets its seats. Called with the state's gate held.</summary>
    private async Task CloseAsync(Guid sessionId, RoomState state, bool markEnded, CancellationToken ct)
    {
        if (state.RoomId is { } roomId)
        {
            var closed = await social.CloseRoomAsync(roomId, ct).ConfigureAwait(false);
            if (!closed.IsOk)
            {
                // Tuvima Social closes the room by itself at its closing time, and then deletes its messages.
                logger.LogInformation("A Watch Together chat room could not be closed on Tuvima Social ({Outcome}).", closed.Outcome);
            }
        }

        state.RoomId = null;
        state.Seats.Clear();
        if (markEnded)
        {
            // The state stays reachable for anyone already waiting on its gate until the session is over; they then find it ended.
            state.Ended = true;
            _rooms.TryRemove(new KeyValuePair<Guid, RoomState>(sessionId, state));
        }
    }
}

/// <summary>
/// The publisher the session service calls: it hands every change to the live channel as before, and also tells the chat when a session ends or a
/// profile leaves, so the chat room is closed and the seat removed (spec watch-together-v4 D30). The chat part runs in the background and never
/// holds up, or fails, a room's lock.
/// </summary>
public sealed class WatchTogetherChatPublisher(IWatchTogetherPublisher inner, IWatchTogetherChatLifecycle chat, ILogger<WatchTogetherChatPublisher> logger) : IWatchTogetherPublisher
{
    public void SessionChanged(MediaEngine.Contracts.WatchTogether.WatchTogetherSessionDto session) => inner.SessionChanged(session);

    public void SessionEnded(MediaEngine.Contracts.WatchTogether.WatchTogetherEndedDto ended)
    {
        inner.SessionEnded(ended);
        Background(chat.SessionEndedAsync(ended.SessionId));
    }

    public void MemberRemoved(Guid sessionId, Guid profileId, MediaEngine.Contracts.WatchTogether.WatchTogetherEndedDto? notify)
    {
        inner.MemberRemoved(sessionId, profileId, notify);
        Background(chat.MemberLeftAsync(sessionId, profileId));
    }

    public void Invited(Guid inviteeProfileId, MediaEngine.Contracts.WatchTogether.WatchTogetherInviteDto invite) => inner.Invited(inviteeProfileId, invite);

    private void Background(Task work) =>
        _ = work.ContinueWith(
            task => logger.LogWarning("Watch Together chat housekeeping failed ({Error}).", task.Exception?.GetBaseException().GetType().Name),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
}
