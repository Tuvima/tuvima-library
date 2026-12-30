using MediaEngine.Application.Security;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.Playback;

/// <summary>Authenticate offline replay and normalize history timestamps. Revisions decide position changes.</summary>
public static class OfflineProgressSyncPolicy
{
    /// <summary>
    /// The time to record for an offline replay, or null when the request is not an offline replay with a timestamp.
    /// A timestamp later than <paramref name="now"/> is treated as <paramref name="now"/>.
    /// </summary>
    public static DateTimeOffset? ResolveClientTimestamp(bool offline, DateTimeOffset? clientTimestamp, DateTimeOffset now)
    {
        if (!offline || clientTimestamp is not { } recorded)
        {
            return null;
        }

        // Always UTC: the stored text is compared and sorted as text elsewhere, so a +05:00 offset must not survive.
        return (recorded > now ? now : recorded).ToUniversalTime();
    }

    /// <summary>
    /// Only a paired app's own token may replay offline progress. For anyone else (a Dashboard session, a service
    /// credential) <c>offline</c> and <c>client_timestamp</c> are ignored and the request is an ordinary one.
    /// </summary>
    public static bool MayReplayOffline(RequestAuthority authority) => PhoneBackupProfileService.IsPairedApp(authority);

    /// <summary>The heartbeat as the Engine will treat it: the offline fields removed unless the caller is a paired app.</summary>
    public static PlayerHeartbeatDto ForCaller(PlayerHeartbeatDto heartbeat, RequestAuthority authority) =>
        !heartbeat.Offline
            ? heartbeat
            : MayReplayOffline(authority) && authority.DeviceId is { } deviceId
                ? (heartbeat.ClientTimestamp is null ? heartbeat : heartbeat with { DeviceId = deviceId.ToString("N") })
                : heartbeat with { Offline = false, ClientTimestamp = null };

    /// <summary>
    /// The history key for an offline replay: device plus the device's own timestamp (UTC, to the second). Together
    /// with the profile and asset columns it is unique per play, so a retry or a second replay of the same request finds
    /// the entry it already wrote. The device's timestamp is used as sent (not as clamped to the server clock), so a
    /// retry of a request with a future timestamp is still the same entry.
    /// </summary>
    public static string HistorySessionKey(string deviceId, DateTimeOffset clientTimestamp) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"offline:{deviceId.Trim().ToLowerInvariant()}:{clientTimestamp.UtcDateTime:yyyyMMdd'T'HHmmss}Z");
}
