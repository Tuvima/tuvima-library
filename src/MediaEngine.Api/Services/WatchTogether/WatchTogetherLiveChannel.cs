using System.Collections.Concurrent;
using MediaEngine.Api.Realtime;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.SignalR;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// Watch Together over the existing <c>/intercom</c> live channel. A connection receives a room only after it subscribed, and a subscription is
/// accepted only from a member (checked by the hub), so a room's state never reaches anyone else. Invitations go to the connections whose
/// signed-in session is acting as the invited profile. It holds connection ids in memory only; there is nothing to persist.
/// Sends never throw into the caller: a failure is logged and that connection simply misses one update (apps also poll).
/// </summary>
public sealed class WatchTogetherLiveChannel(
    IHubContext<Intercom> hub,
    IntercomAudienceRegistry audiences,
    IIdentityRepository identities,
    TimeProvider clock,
    ILogger<WatchTogetherLiveChannel> logger) : IWatchTogetherPublisher, IWatchTogetherPresence
{
    private readonly ConcurrentDictionary<string, (Guid SessionId, Guid ProfileId)> _subscriptions = new(StringComparer.Ordinal);

    /// <summary>Remembers that this connection (already checked as a member of the room) receives the room's changes.</summary>
    public void Subscribe(string connectionId, Guid sessionId, Guid profileId) => _subscriptions[connectionId] = (sessionId, profileId);

    public void Unsubscribe(string connectionId) => _subscriptions.TryRemove(connectionId, out _);

    public void SessionChanged(WatchTogetherSessionDto session) =>
        Send(ConnectionsOf(session.SessionId), WatchTogetherClientMethods.SessionChanged, session);

    public void SessionEnded(WatchTogetherEndedDto ended)
    {
        var connections = ConnectionsOf(ended.SessionId);
        Send(connections, WatchTogetherClientMethods.SessionEnded, ended);
        foreach (var connection in connections)
        {
            Unsubscribe(connection);
        }
    }

    public void MemberRemoved(Guid sessionId, Guid profileId, WatchTogetherEndedDto? notify)
    {
        var connections = _subscriptions
            .Where(pair => pair.Value.SessionId == sessionId && pair.Value.ProfileId == profileId)
            .Select(pair => pair.Key)
            .ToArray();
        if (notify is not null)
        {
            Send(connections, WatchTogetherClientMethods.SessionEnded, notify);
        }

        foreach (var connection in connections)
        {
            Unsubscribe(connection);
        }
    }

    public void Invited(Guid inviteeProfileId, WatchTogetherInviteDto invite) =>
        _ = DeliverInviteAsync(inviteeProfileId, invite);

    public async ValueTask<IReadOnlySet<Guid>> OnlineProfileIdsAsync(CancellationToken ct = default)
    {
        var online = new HashSet<Guid>();
        foreach (var connection in audiences.Snapshot())
        {
            // A failed lookup just leaves that person out of the "online" tick; it never blocks the list.
            try
            {
                var session = await identities.GetSessionByIdAsync(connection.SessionId, ct).ConfigureAwait(false);
                if (session is not null && session.IsActive(clock.GetUtcNow()))
                {
                    online.Add(session.ActiveProfileId);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not read a live session while listing who is online for Watch Together.");
            }
        }

        return online;
    }

    private string[] ConnectionsOf(Guid sessionId) =>
        _subscriptions.Where(pair => pair.Value.SessionId == sessionId).Select(pair => pair.Key).ToArray();

    private async Task DeliverInviteAsync(Guid inviteeProfileId, WatchTogetherInviteDto invite)
    {
        try
        {
            var targets = new List<string>();
            foreach (var connection in audiences.Snapshot())
            {
                var session = await identities.GetSessionByIdAsync(connection.SessionId).ConfigureAwait(false);
                if (session is not null && session.IsActive(clock.GetUtcNow()) && session.ActiveProfileId == inviteeProfileId)
                {
                    targets.Add(connection.ConnectionId);
                }
            }

            if (targets.Count > 0)
            {
                await hub.Clients.Clients(targets).SendAsync(WatchTogetherClientMethods.Invited, invite).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not deliver a Watch Together invitation over the live channel; the person can still see it in their invitations.");
        }
    }

    private void Send<T>(IReadOnlyCollection<string> connections, string method, T payload)
    {
        if (connections.Count == 0)
        {
            return;
        }

        var task = hub.Clients.Clients(connections).SendAsync(method, payload);
        _ = task.ContinueWith(
            completed => logger.LogWarning(completed.Exception, "A Watch Together update could not be sent to a connection."),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
