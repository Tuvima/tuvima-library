using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Tests;

/// <summary>A clock a Watch Together test moves by hand, so the Engine's own clock is the only one in play.</summary>
internal sealed class WatchTogetherClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Records what the rooms told the live channel.</summary>
internal sealed class SpyWatchTogetherPublisher : IWatchTogetherPublisher
{
    public List<WatchTogetherSessionDto> Changes { get; } = [];
    public List<WatchTogetherEndedDto> Ended { get; } = [];
    public List<(Guid SessionId, Guid ProfileId, WatchTogetherEndedDto? Note)> Removed { get; } = [];
    public List<(Guid ProfileId, WatchTogetherInviteDto Invite)> Invites { get; } = [];

    public void SessionChanged(WatchTogetherSessionDto session) => Changes.Add(session);
    public void SessionEnded(WatchTogetherEndedDto ended) => Ended.Add(ended);
    public void MemberRemoved(Guid sessionId, Guid profileId, WatchTogetherEndedDto? notify) => Removed.Add((sessionId, profileId, notify));
    public void Invited(Guid inviteeProfileId, WatchTogetherInviteDto invite) => Invites.Add((inviteeProfileId, invite));
}

internal static class WatchTogetherPeople
{
    public static WatchTogetherPerson Person(string name) =>
        new(Guid.NewGuid(), Guid.NewGuid(), name, "#7C4DFF");
}
