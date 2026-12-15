using MediaEngine.Domain.Jobs;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using Tuvima.Wikidata;

namespace MediaEngine.Providers.Tests;

public sealed class SeriesDeadlineTests
{
    [Fact]
    public void AbsentOptionalResourceRetainsTheRetailMatchButNeverSuppressesARetryOrAnInvalidRequest()
    {
        var missing = new WikidataResolveResult { Status = BridgeResolutionStatus.Failed, FailureKind = WikidataFailureKind.NotFound };
        Assert.Null(missing.LookupFailure());
        Assert.IsType<InvalidDataException>(new WikidataResolveResult
        {
            Status = BridgeResolutionStatus.InvalidRequest,
            FailureKind = WikidataFailureKind.NotFound
        }.LookupFailure());
        Assert.IsType<RateLimitedDependencyException>(new WikidataResolveResult
        {
            Status = BridgeResolutionStatus.Failed,
            FailureKind = WikidataFailureKind.NotFound,
            RetryAtUtc = DateTimeOffset.UtcNow.AddMinutes(1)
        }.LookupFailure());
        Assert.IsType<ProviderUnavailableException>(new WikidataResolveResult
        {
            Status = BridgeResolutionStatus.Failed,
            FailureKind = WikidataFailureKind.TransientNetworkFailure
        }.LookupFailure());
    }

    [Fact]
    public void ThrottleBeforePlacementRetainsTheProviderDeadline()
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(7);
        var pause = new WikidataProviderException(WikidataFailureKind.RateLimited, "wait") { RetryAtUtc = until };
        var result = Assert.IsType<RateLimitedDependencyException>(WikidataSeriesManifestHydrationService.SeriesRetry(pause));
        Assert.InRange(result.RetryAfter!.Value.TotalSeconds, 410, 420);
        Assert.IsType<ProviderUnavailableException>(WikidataSeriesManifestHydrationService.SeriesRetry(
            new WikidataProviderException(WikidataFailureKind.TransientNetworkFailure, "offline")));
        Assert.Null(WikidataSeriesManifestHydrationService.SeriesRetry(
            new WikidataProviderException(WikidataFailureKind.NotFound, "absent")));
    }
}
