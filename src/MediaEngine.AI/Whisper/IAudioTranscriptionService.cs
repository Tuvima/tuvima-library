namespace MediaEngine.AI.Whisper;

public interface IAudioTranscriptionService
{
    Task<IReadOnlyList<TranscriptionSegment>> TranscribeAsync(
        string wavFilePath,
        CancellationToken ct = default);

    Task<IReadOnlyList<TranscriptionSegment>> TranscribeNarrationAsync(
        string wavFilePath, bool english, CancellationToken ct = default) => TranscribeAsync(wavFilePath, ct);

    Task<IReadOnlyList<TranscriptionSegment>> TranscribeWordsAsync(string wavFilePath, CancellationToken ct) =>
        TranscribeAsync(wavFilePath, ct);

    Task<IReadOnlyList<TranscriptionSegment>> AlignAudiobookAsync(
        string wavFilePath, bool english, CancellationToken ct = default) =>
        TranscribeWordsAsync(wavFilePath, ct);

    Task<(string LanguageCode, double Confidence)> DetectLanguageAsync(
        string wavFilePath,
        CancellationToken ct = default);
}
