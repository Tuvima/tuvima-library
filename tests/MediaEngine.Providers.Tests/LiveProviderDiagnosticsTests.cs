using System.Net;
using MediaEngine.Domain.Jobs;

namespace MediaEngine.Providers.Tests;

public sealed class LiveProviderDiagnosticsTests
{
    [Fact]
    public async Task FailedLookup_StaysFailed_WithoutLeakingRequestDetails()
    {
        var attempts = 0;
        var failure = await Assert.ThrowsAsync<Xunit.Sdk.XunitException>(() =>
            LiveProviderDiagnostics.RunAsync<int>(() =>
            {
                attempts++;
                throw new RateLimitedDependencyException("private request details");
            }));

        Assert.Equal(1, attempts);
        Assert.Equal("Live lookup: HTTP 429", failure.Message);
    }

    [Fact]
    public async Task ParserFailure_RemainsUnexpected_WithoutEchoingTheResponse()
    {
        var failure = await Assert.ThrowsAsync<Xunit.Sdk.XunitException>(() =>
            LiveProviderDiagnostics.RunAsync<int>(() => throw new System.Text.Json.JsonException("private HTTP 503")));

        Assert.Equal("Live lookup: Unexpected lookup failure", failure.Message);
    }

    [Fact]
    public void Fallbacks_KeepConflictingEvidenceVisible()
    {
        var unavailable = new ProviderUnavailableException("private", statusCode: HttpStatusCode.ServiceUnavailable);
        var rejected = new ProviderRequestRejectedException("private", HttpStatusCode.Forbidden);
        Assert.Equal("HTTP 503", LiveProviderDiagnostics.Describe(new AggregateException(unavailable, unavailable)));
        Assert.Equal("HTTP 403", LiveProviderDiagnostics.Describe(rejected));
        Assert.Equal("Mixed or unknown failures", LiveProviderDiagnostics.Describe(
            new AggregateException(unavailable, new AggregateException(rejected))));
        Assert.Equal("Mixed or unknown failures", LiveProviderDiagnostics.Describe(
            new AggregateException(unavailable, new System.Text.Json.JsonException())));
    }

    [Fact]
    public async Task OnlyExplicitTransportEvidence_IsClassifiedAsNetworkFailure()
    {
        var timeout = new ProviderUnavailableException("private", new TaskCanceledException());
        Assert.Equal("Transport", LiveProviderDiagnostics.Describe(timeout));
        Assert.Equal("Unexpected lookup failure", LiveProviderDiagnostics.Describe(new HttpRequestException("HTTP 503")));
        Assert.Equal(0, await LiveProviderDiagnostics.RunAsync(() => Task.FromResult(0)));
    }
}
