using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public interface IAdaptationSpeech
{
    bool CanStart { get; }
    Task<(IReadOnlyList<SubtitleLine> Words, string? Language)> ReadAsync(string path, CancellationToken ct);
}
