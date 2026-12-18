using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;

namespace MediaEngine.Ingestion.Services;

/// <summary>The standalone ingestion host has no authority to use model servers.</summary>
public sealed class OfflineFiling : IConnectedFiling
{
    public Task<CleanedSearchQuery?> TitleAsync(string library, string stem, CancellationToken ct) => Task.FromResult<CleanedSearchQuery?>(null);
    public Task<MediaTypeCandidate?> TypeAsync(string library, string? container, double? duration, int? bitrate, bool chapters, CancellationToken ct) => Task.FromResult<MediaTypeCandidate?>(null);
}
