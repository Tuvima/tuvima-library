using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Services.WatchTogether;

/// <summary>
/// How the session service tells connected apps something changed. Fire and forget: it returns at once and never throws, so a slow screen
/// cannot hold a room's lock. The real one sends over the existing <c>/intercom</c> live channel to the room's subscribers only.
/// </summary>
public interface IWatchTogetherPublisher
{
    /// <summary>The room changed. Goes to the connections subscribed to this room.</summary>
    void SessionChanged(WatchTogetherSessionDto session);

    /// <summary>The room is over. Goes to its subscribers, then they are dropped.</summary>
    void SessionEnded(WatchTogetherEndedDto ended);

    /// <summary>One person left or was taken out: their connections stop receiving this room. When <paramref name="notify"/> is set they are told the room is over for them first.</summary>
    void MemberRemoved(Guid sessionId, Guid profileId, WatchTogetherEndedDto? notify);

    /// <summary>The person was invited. Goes to that person's own connections only.</summary>
    void Invited(Guid inviteeProfileId, WatchTogetherInviteDto invite);
}

/// <summary>A publisher that does nothing, for tests and hosts with no live channel. Apps then learn of changes by polling.</summary>
public sealed class NullWatchTogetherPublisher : IWatchTogetherPublisher
{
    public static readonly NullWatchTogetherPublisher Instance = new();

    public void SessionChanged(WatchTogetherSessionDto session) { }
    public void SessionEnded(WatchTogetherEndedDto ended) { }
    public void MemberRemoved(Guid sessionId, Guid profileId, WatchTogetherEndedDto? notify) { }
    public void Invited(Guid inviteeProfileId, WatchTogetherInviteDto invite) { }
}
