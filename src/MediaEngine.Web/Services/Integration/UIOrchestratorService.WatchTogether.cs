using MediaEngine.Contracts.WatchTogether;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Services.Integration;

// The Watch Together part of the live connection: the Engine pushes a room's changes to the people in it, and an invitation to the invited
// person's own sessions. Commands and polling are ordinary Engine calls (EngineApiClient.WatchTogether.cs), so a missed push only delays
// the picture until the next report, which also carries the room's version.
public sealed partial class UIOrchestratorService
{
    public event Action<WatchTogetherSessionDto>? WatchTogetherSessionChanged;

    public event Action<WatchTogetherEndedDto>? WatchTogetherSessionEnded;

    public event Action<WatchTogetherInviteDto>? WatchTogetherInvited;

    public event Action? WatchTogetherConnected;

    event Action<WatchTogetherSessionDto>? MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource.SessionChanged
    {
        add => WatchTogetherSessionChanged += value;
        remove => WatchTogetherSessionChanged -= value;
    }

    event Action<WatchTogetherEndedDto>? MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource.SessionEnded
    {
        add => WatchTogetherSessionEnded += value;
        remove => WatchTogetherSessionEnded -= value;
    }

    event Action<WatchTogetherInviteDto>? MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource.Invited
    {
        add => WatchTogetherInvited += value;
        remove => WatchTogetherInvited -= value;
    }

    event Action? MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource.Connected
    {
        add => WatchTogetherConnected += value;
        remove => WatchTogetherConnected -= value;
    }

    internal void RaiseWatchTogetherConnected() => WatchTogetherConnected?.Invoke();

    private void RegisterWatchTogetherHandlers(HubConnection connection)
    {
        connection.On<WatchTogetherSessionDto>(WatchTogetherClientMethods.SessionChanged, session => WatchTogetherSessionChanged?.Invoke(session));
        connection.On<WatchTogetherEndedDto>(WatchTogetherClientMethods.SessionEnded, ended => WatchTogetherSessionEnded?.Invoke(ended));
        connection.On<WatchTogetherInviteDto>(WatchTogetherClientMethods.Invited, invite => WatchTogetherInvited?.Invoke(invite));
    }

    async Task<bool> MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource.SubscribeAsync(Guid sessionId, CancellationToken ct)
    {
        if (_hubConnection?.State != HubConnectionState.Connected)
        {
            return false;
        }

        try
        {
            await _hubConnection.InvokeAsync(WatchTogetherClientMethods.Subscribe, sessionId, ct);
            return true;
        }
        catch (Exception ex) when (ex is HubException or InvalidOperationException or OperationCanceledException)
        {
            // Not in the room (it ended first) or the connection dropped: the reports keep the picture current without the push.
            _logger.LogDebug(ex, "Watch Together subscribe for {SessionId} did not go through.", sessionId);
            return false;
        }
    }

    async Task MediaEngine.Web.Services.WatchTogether.IWatchTogetherLiveSource.UnsubscribeAsync(Guid sessionId, CancellationToken ct)
    {
        if (_hubConnection?.State != HubConnectionState.Connected)
        {
            return;
        }

        try
        {
            await _hubConnection.InvokeAsync(WatchTogetherClientMethods.Unsubscribe, sessionId, ct);
        }
        catch (Exception ex) when (ex is HubException or InvalidOperationException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "Watch Together unsubscribe for {SessionId} did not go through.", sessionId);
        }
    }
}
