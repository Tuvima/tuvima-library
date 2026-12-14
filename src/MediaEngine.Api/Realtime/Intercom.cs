using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace MediaEngine.Api.Realtime;

/// <summary>
/// The central SignalR collection for broadcasting real-time events to connected clients
/// (Blazor WASM, desktop shells, or any SignalR-compatible consumer).
///
/// Almost all traffic flows server → client. The one client-invokable pair is Watch Together's
/// <see cref="WatchTogetherClientMethods.Subscribe"/> / <see cref="WatchTogetherClientMethods.Unsubscribe"/>: a member of a room asks to
/// receive that room's changes. Every Watch Together command (play, pause, seek, report) is an ordinary HTTP action instead.
///
/// Mapped to: <c>/intercom</c>
/// </summary>
public sealed class Intercom(
    WatchTogetherLiveChannel watchTogether,
    IWatchTogetherSessionService sessions,
    IIdentityRepository identities,
    TimeProvider clock) : Hub
{
    /// <summary>
    /// Starts sending a room's changes to this connection. Only a member of the room, signed in on this connection's own session, may
    /// subscribe; anyone else gets a hub error and nothing about the room. The current state is sent straight away.
    /// </summary>
    public async Task WatchTogetherSubscribe(Guid sessionId)
    {
        var profileId = await ActiveProfileAsync().ConfigureAwait(false);
        if (profileId is null || !sessions.IsMember(sessionId, profileId.Value))
        {
            throw new HubException("You are not in that session.");
        }

        watchTogether.Subscribe(Context.ConnectionId, sessionId, profileId.Value);
        var current = sessions.Get(sessionId, profileId.Value);
        if (current.IsOk)
        {
            await Clients.Caller.SendAsync(WatchTogetherClientMethods.SessionChanged, current.Value).ConfigureAwait(false);
        }
    }

    public Task WatchTogetherUnsubscribe(Guid sessionId)
    {
        watchTogether.Unsubscribe(Context.ConnectionId);
        return Task.CompletedTask;
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        watchTogether.Unsubscribe(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>The profile this connection's own signed-in session is acting as right now, or null when the session is gone or expired.</summary>
    private async Task<Guid?> ActiveProfileAsync()
    {
        if (!Context.Items.TryGetValue("IntercomSessionId", out var value) || value is not Guid sessionId)
        {
            return null;
        }

        var session = await identities.GetSessionByIdAsync(sessionId, Context.ConnectionAborted).ConfigureAwait(false);
        return session is not null && session.IsActive(clock.GetUtcNow()) && !session.ProfilePending ? session.ActiveProfileId : null;
    }
}
