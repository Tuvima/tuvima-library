using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class LibraryOverviewReadService(IDatabaseConnection db) : ILibraryOverviewReadService
{
    public Task<LibraryOverviewReadModel> GetOverviewAggregatesAsync(CancellationToken ct)
    {
        using var conn = db.CreateConnection();

        var now = DateTimeOffset.UtcNow;
        var since24h = now.AddHours(-24).ToString("O");
        var since7d = now.AddDays(-7).ToString("O");
        var since30d = now.AddDays(-30).ToString("O");

        var added24h = LibraryOverviewReadRepository.CountWorksAddedSince(conn, since24h, ct);
        var added7d = LibraryOverviewReadRepository.CountWorksAddedSince(conn, since7d, ct);
        var added30d = LibraryOverviewReadRepository.CountWorksAddedSince(conn, since30d, ct);

        var pipelineRows = LibraryOverviewReadRepository.CountIdentityJobsByState(conn, ct);

        var pipelineStates = pipelineRows.ToDictionary(row => row.State, row => row.Count);
        pipelineStates.TryGetValue("Ready", out var readyCount);
        pipelineStates.TryGetValue("ReadyWithoutUniverse", out var readyWithoutUniverseCount);
        pipelineStates.TryGetValue("Failed", out var failedCount);
        var successfulCount = readyCount + readyWithoutUniverseCount;
        var pipelineTotal = successfulCount + failedCount;
        var successRate = pipelineTotal > 0 ? (double)successfulCount / pipelineTotal : 1.0;

        return Task.FromResult(new LibraryOverviewReadModel(
            added24h,
            added7d,
            added30d,
            pipelineStates,
            Math.Round(successRate, 4)));
    }
}
