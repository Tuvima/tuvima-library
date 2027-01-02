using MediaEngine.Domain.Enums;


namespace MediaEngine.AI.Whisper;

internal interface IWhisperExecutionBackend : IAsyncDisposable
{
    Task<IReadOnlyList<TranscriptionSegment>> TranscribeAsync(
        string modelPath,
        string language,
        bool translate,
        bool wordTiming,
        string wavFilePath,
        CancellationToken cancellationToken);

    Task<(string LanguageCode, double Confidence)> DetectLanguageAsync(
        string modelPath,
        string wavFilePath,
        CancellationToken cancellationToken);

    ValueTask DisposeModelAsync(AiModelRole role, CancellationToken cancellationToken);
}
