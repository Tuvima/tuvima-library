using MediaEngine.Api.Services.Events;
using MediaEngine.Contracts.Ingestion;
using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Services;

/// <summary>
/// Implements <see cref="IEventPublisher"/>: writes the lasting event record first, records the activity run, then hands the live
/// update to <see cref="LiveUpdateSender"/> and returns. The caller (ingestion, a save) therefore never waits on a connected screen.
///
/// The event name becomes the SignalR method name; the payload is serialised
/// to JSON by the default System.Text.Json collection protocol. Blazor clients subscribe
/// using <c>hubConnection.On("IngestionStarted", handler)</c>.
/// </summary>
public sealed class SignalREventPublisher : IEventPublisher
{
    private readonly LiveUpdateSender _sender;
    private readonly ApplicationEventProjectionPublisher _external;
    private readonly ILogger<SignalREventPublisher> _logger;
    private readonly IActivityRunRecorder _runs;

    public SignalREventPublisher(
        LiveUpdateSender sender,
        ApplicationEventProjectionPublisher external,
        ILogger<SignalREventPublisher> logger,
        IActivityRunRecorder runs)
    {
        // Every helper is required: a missing one used to mean the lasting event record or the activity run was skipped without a word.
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(external);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(runs);
        _sender = sender;
        _runs = runs;
        _external = external;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task PublishAsync<TPayload>(
        string eventName,
        TPayload payload,
        CancellationToken ct = default)
        where TPayload : notnull
    {
        // Persist the external fact before attempting delivery to an ephemeral Dashboard circuit. This stays on the caller's path
        // so a lasting record is never lost; only the live fan-out below is handed to the background sender.
        await _external.ProjectAsync(eventName, payload, ct).ConfigureAwait(false);

        await RecordRunAsync(payload, ct).ConfigureAwait(false);

        _sender.Publish(eventName, payload);
    }

    // Activity runs (spec library-activity D21): a removal joins the library's open "removed" run, and when the ingestion queue returns to
    // idle the runs that were being filled close after a short quiet minute instead of waiting out the full five. Never throws.
    private async Task RecordRunAsync<TPayload>(TPayload payload, CancellationToken ct) where TPayload : notnull
    {
        try
        {
            switch (payload)
            {
                case MediaRemovedEvent removed:
                    await _runs.RecordRemovedAsync(removed.AssetId, removed.LibraryId, removed.FilePath, ct).ConfigureAwait(false);
                    break;
                case IngestionQueueProgressDto { State: "idle" }:
                    await _runs.CloseQuietRunsAsync(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "The activity run could not be recorded for {PayloadType}.", typeof(TPayload).Name);
        }
    }
}
