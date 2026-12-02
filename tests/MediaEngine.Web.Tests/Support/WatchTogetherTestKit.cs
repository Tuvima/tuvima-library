using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.WatchTogether;

namespace MediaEngine.Web.Tests.Support;

// Hand-written stand-ins for the Engine's live channel, the signed-in profile and the clock, shared by the Watch together tests.
internal sealed class FakeLive : IWatchTogetherLiveSource
{
    public event Action<WatchTogetherSessionDto>? SessionChanged;

    public event Action<WatchTogetherEndedDto>? SessionEnded;

    public event Action<WatchTogetherInviteDto>? Invited;

    public event Action? Connected;

    public List<Guid> Subscribed { get; } = [];

    public List<Guid> Unsubscribed { get; } = [];

    public Task<bool> SubscribeAsync(Guid sessionId, CancellationToken ct = default)
    {
        Subscribed.Add(sessionId);
        return Task.FromResult(true);
    }

    public Task UnsubscribeAsync(Guid sessionId, CancellationToken ct = default)
    {
        Unsubscribed.Add(sessionId);
        return Task.CompletedTask;
    }

    public void PushChanged(WatchTogetherSessionDto session) => SessionChanged?.Invoke(session);

    public void PushEnded(WatchTogetherEndedDto ended) => SessionEnded?.Invoke(ended);

    public void PushInvited(WatchTogetherInviteDto invite) => Invited?.Invoke(invite);

    public void PushConnected() => Connected?.Invoke();
}

internal sealed class FixedProfile(Guid? id) : IActiveProfileAccessor
{
    public Guid? ProfileId { get; set; } = id;
}

internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Current { get; set; } = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Current;
}
