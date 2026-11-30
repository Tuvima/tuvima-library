using MediaEngine.Domain.Playback;

namespace MediaEngine.Domain.Contracts;

public interface IPlaybackTelemetryRepository
{
    Task<IReadOnlyList<PlaybackTelemetryTransition>> ObserveAsync(
        PlaybackTelemetryObservation observation,
        CancellationToken ct = default);

    Task<PlaybackTelemetryTransition?> CloseAsync(
        Guid playerSessionId,
        DateTimeOffset endedAt,
        string reason,
        CancellationToken ct = default);

    Task<IReadOnlyList<PlaybackTelemetryTransition>> CloseStaleAsync(
        DateTimeOffset staleBefore,
        CancellationToken ct = default);
}
