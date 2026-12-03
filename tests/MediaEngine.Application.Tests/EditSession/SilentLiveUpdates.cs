using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.Tests;

/// <summary>Live updates go nowhere: a save under test announces itself to nobody.</summary>
internal sealed class SilentLiveUpdates : IEventPublisher
{
    public Task PublishAsync<TPayload>(string eventName, TPayload payload, CancellationToken ct = default) where TPayload : notnull =>
        Task.CompletedTask;
}
