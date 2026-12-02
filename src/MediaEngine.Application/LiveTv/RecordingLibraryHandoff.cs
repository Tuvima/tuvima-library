using MediaEngine.Ingestion.Organise;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Hands a finished recording to the normal ingestion as TV (spec live-tv-and-dvr D5, WP5), through the same entry point a folder scan uses. The
/// library then matches it to TheTVDB like any episode and puts it in Needs Review when it is unsure; Live TV never matches, names or files it.
/// </summary>
public sealed class RecordingLibraryHandoff(
    IFileIntake intake, LiveTvRecordingSettingsService settings, LiveTvRecordingRepository recordings, TimeProvider clock, ILogger<RecordingLibraryHandoff> logger)
{
    /// <summary>The source id ingestion records for files that arrive from Live TV.</summary>
    public const string SourceName = "live-tv-recordings";

    /// <summary>
    /// Queues the recording's file. True once it was queued (and the row says so); false when it could not be, so the next tick tries again. A
    /// file that is gone marks the row so it is not tried forever.
    /// </summary>
    public async Task<bool> HandOffAsync(LiveTvRecording recording, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(recording.FilePath) || !File.Exists(recording.FilePath))
        {
            recording.StatusNote = Append(recording.StatusNote, "The recorded file is no longer where it was saved.");
            recording.HandedToLibraryAt = clock.GetUtcNow();
            recording.UpdatedAt = clock.GetUtcNow();
            await recordings.UpdateAsync(recording, ct).ConfigureAwait(false);
            return false;
        }

        var destination = await settings.GetAsync(ct).ConfigureAwait(false);
        if (destination is null)
        {
            return false;
        }

        try
        {
            await intake.EnqueueAsync(recording.FilePath, destination.LibraryId, destination.SourceId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            logger.LogWarning("A finished recording could not be handed to the library yet ({Problem}); it will be tried again.", ex.GetType().Name);
            return false;
        }

        recording.HandedToLibraryAt = clock.GetUtcNow();
        recording.UpdatedAt = recording.HandedToLibraryAt.Value;
        await recordings.UpdateAsync(recording, ct).ConfigureAwait(false);
        return true;
    }

    private static string Append(string? note, string sentence) => string.IsNullOrWhiteSpace(note) ? sentence : note + " " + sentence;
}
