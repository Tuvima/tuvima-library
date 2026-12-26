using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

public interface IAdaptationSpeech
{
    bool CanStart { get; }
    Task<IReadOnlyList<SubtitleLine>> ReadAsync(string path, CancellationToken ct);
}
