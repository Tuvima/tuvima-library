using MediaEngine.AI.Whisper;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record RecordingWindow(Guid Edition, Guid Recording, string Track, long StartMs,
    long DurationMs, long OffsetMs, long Generation, bool Allowed, bool Installed);

internal sealed record CandidatePosition(RecordingWindow Recording, long PositionMs);

internal interface ITemporaryWindow : IAsyncDisposable
{
    string Path { get; }
}

/// <summary>No production decoder. A caller may confirm a candidate for one recording only.
/// Neither this candidate nor a confirmed placement is Companion disclosure authority.</summary>
internal static class EvidenceWindow
{
    public static async Task<CandidatePosition?> FindAsync(RecordingWindow requested, Func<RecordingWindow> current,
        string alias, Func<RecordingWindow, CancellationToken, Task<ITemporaryWindow>> decode,
        IAudioTranscriptionService speech, CancellationToken ct)
    {
        bool Valid() => !ct.IsCancellationRequested && current() == requested;
        if (!requested.Allowed || !requested.Installed || requested.Recording == Guid.Empty ||
            requested.Edition == Guid.Empty || string.IsNullOrWhiteSpace(requested.Track) ||
            requested.StartMs < 0 || requested.DurationMs is <= 0 or > 90000 || string.IsNullOrWhiteSpace(alias) || !Valid())
        {
            return null;
        }
        await using var window = await decode(requested, ct);
        if (!Valid())
        {
            return null;
        }
        var matches = (await speech.TranscribeAsync(window.Path, ct)).Where(x =>
            x.StartMs >= 0 && x.EndMs > x.StartMs && x.EndMs <= requested.DurationMs &&
            x.Confidence >= 0.9 && x.Text.Split([' ', ',', '.', '?', '!'], StringSplitOptions.RemoveEmptyEntries)
                .Contains(alias.Trim(), StringComparer.OrdinalIgnoreCase)).Take(2).ToArray();
        if (!Valid() || matches.Length != 1)
        {
            return null;
        }
        var position = (decimal)requested.StartMs + requested.OffsetMs + matches[0].StartMs;
        return position is >= 0 and <= long.MaxValue ? new(requested, (long)position) : null;
    }

    public static long? Confirm(CandidatePosition candidate, RecordingWindow current, bool approved) =>
        approved && current.Allowed && candidate.Recording == current ? candidate.PositionMs : null;
}
