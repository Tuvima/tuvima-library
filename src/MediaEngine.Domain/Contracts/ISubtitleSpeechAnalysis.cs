namespace MediaEngine.Domain.Contracts;

/// <summary>Sampled speech/cue overlap, with a correction only when separated samples agree.</summary>
public sealed record SubtitleFit(int ScorePercent, int? OffsetMs, string? AlignedWebVtt = null);

/// <summary>Locally checks candidate subtitle timing for an already authorized video.</summary>
public interface ISubtitleSpeechAnalysis
{
    Task<SubtitleFit?> AnalyzeAsync(string path, double? durationSeconds, string normalizedWebVtt, CancellationToken ct);
}
