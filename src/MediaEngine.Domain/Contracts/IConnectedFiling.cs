using MediaEngine.Domain.Models;

namespace MediaEngine.Domain.Contracts;

public interface IConnectedFiling
{
    Task<CleanedSearchQuery?> TitleAsync(string library, string stem, CancellationToken ct);
    Task<MediaTypeCandidate?> TypeAsync(string library, string? container, double? duration, int? bitrate, bool chapters, CancellationToken ct);
}
