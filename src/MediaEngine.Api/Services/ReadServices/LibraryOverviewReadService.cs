using MediaEngine.Application.ReadModels;
using MediaEngine.Application.Services;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.ReadServices;

namespace MediaEngine.Api.Services.ReadServices;

public sealed class LibraryOverviewReadService(IDatabaseConnection db) : ILibraryOverviewReadService
{
    private readonly LibraryOverviewReadRepository _reads = new(db);

    public async Task<LibraryOverviewReadModel> GetOverviewAggregatesAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var since24h = now.AddHours(-24).ToString("O");
        var since7d = now.AddDays(-7).ToString("O");
        var since30d = now.AddDays(-30).ToString("O");

        var added24h = await _reads.CountWorksAddedSinceAsync(since24h, ct);
        var added7d = await _reads.CountWorksAddedSinceAsync(since7d, ct);
        var added30d = await _reads.CountWorksAddedSinceAsync(since30d, ct);

        var pipelineRows = await _reads.CountIdentityJobsByStateAsync(ct);

        var pipelineStates = pipelineRows.ToDictionary(row => row.State, row => row.Count);
        pipelineStates.TryGetValue("Ready", out var readyCount);
        pipelineStates.TryGetValue("ReadyWithoutUniverse", out var readyWithoutUniverseCount);
        pipelineStates.TryGetValue("Failed", out var failedCount);
        var successfulCount = readyCount + readyWithoutUniverseCount;
        var pipelineTotal = successfulCount + failedCount;
        var successRate = pipelineTotal > 0 ? (double)successfulCount / pipelineTotal : 1.0;

        return new LibraryOverviewReadModel(
            added24h,
            added7d,
            added30d,
            pipelineStates,
            Math.Round(successRate, 4));
    }
}
