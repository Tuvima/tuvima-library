using System.Text.Json;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Domain.Events;

public sealed record ApplicationEventSubject(
    string Type,
    string Id,
    Guid? LibraryId = null,
    Guid? ProfileId = null,
    AccountFeatureId? FeatureId = null);

public sealed record ApplicationEventDraft(
    string EventType,
    int Version,
    DateTimeOffset OccurredAt,
    ApplicationEventSubject Subject,
    JsonElement Payload);

public sealed record StoredApplicationEvent(
    long Sequence,
    Guid EventId,
    string EventType,
    int Version,
    DateTimeOffset OccurredAt,
    string ServerId,
    ApplicationEventSubject Subject,
    string PayloadJson);

public sealed record ApplicationEventBounds(long? OldestSequence, Guid? OldestEventId, long? LatestSequence, Guid? LatestEventId);

public interface IApplicationEventRepository
{
    Task<StoredApplicationEvent> AppendAsync(StoredApplicationEvent value, CancellationToken ct = default);
    Task<IReadOnlyList<StoredApplicationEvent>> ReadAfterAsync(long sequence, int limit, CancellationToken ct = default);
    Task<long?> FindSequenceAsync(Guid eventId, CancellationToken ct = default);
    Task<ApplicationEventBounds> GetBoundsAsync(CancellationToken ct = default);
    Task<int> PruneAsync(DateTimeOffset olderThan, int retainNewest, CancellationToken ct = default);

    /// <summary>
    /// The sequence of the newest event the live-event forwarder has already handed on, kept in the data store so a restart carries on
    /// from there instead of from the newest event. <see langword="null"/> before the forwarder has ever run.
    /// </summary>
    Task<long?> GetForwardedSequenceAsync(CancellationToken ct = default);

    /// <summary>Records how far the live-event forwarder has got (see <see cref="GetForwardedSequenceAsync"/>).</summary>
    Task SaveForwardedSequenceAsync(long sequence, CancellationToken ct = default);
}

public interface IApplicationEventProducer
{
    Task PublishAsync(ApplicationEventDraft value, CancellationToken ct = default);
}

public interface IApplicationEventResourceResolver
{
    Task<ApplicationEventResourceProvenance?> ResolveAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>
    /// True when the id is a file, or a title that has files: something that should have a library. When this is true and
    /// <see cref="ResolveAsync"/> still finds none, the item's placement failed, which is worth a warning. Any other id (a person, a Series,
    /// a Universe, a show with no files of its own) simply has no library to report under. The default says yes, the stricter answer.
    /// </summary>
    Task<bool> HoldsFilesAsync(Guid id, CancellationToken ct = default) => Task.FromResult(true);
}

public sealed record ApplicationEventResourceProvenance(Guid LibraryId, AccountFeatureId FeatureId);

public interface IApplicationEventDeliveryAuthorizer
{
    ValueTask<bool> CanSubscribeAsync(Guid applicationId, IReadOnlyList<string> eventTypes, CancellationToken ct = default);
    ValueTask<bool> CanDeliverAsync(Guid applicationId, StoredApplicationEvent value, CancellationToken ct = default);
}

public sealed record ApplicationEventDefinition(
    string EventType,
    ApplicationPermissionId ReadPermission,
    bool IsLibraryScoped,
    bool IsProfileScoped = false);
