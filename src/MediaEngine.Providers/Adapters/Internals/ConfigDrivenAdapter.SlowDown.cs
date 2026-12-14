using MediaEngine.Domain.Jobs;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Providers.Adapters;

public sealed partial class ConfigDrivenAdapter
{
    private readonly ProviderRetryWindow _retryWindow = new();

    private Task<HttpResponseMessage> SendLookupAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct) =>
        _retryWindow.SendAsync(() => client.SendAsync(request, ct),
            () => _healthMonitor.ReportFailureAsync(Name, "The provider requested a pause.", ct));

    private static bool IsSlowDownStatus(System.Net.HttpStatusCode status) =>
        ProviderRetryWindow.IsThrottle(status);

    /// <summary>
    /// Logs a failed provider request and records how it should be classified. Only provider-side
    /// failures (timeouts, connection errors, 5xx, 429, 420) count towards the provider being Down;
    /// a rejected request (a 4xx other than 429/420) means our request was wrong, not that the provider is.
    /// </summary>
    private async Task RecordTransportFailureAsync(
        Exception ex,
        string strategyName,
        string context,
        FetchOutcome outcome,
        CancellationToken ct)
    {
        if (ex is RateLimitedDependencyException throttled)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(throttled);
        }

        if (ex is HttpRequestException { StatusCode: { } status }
            && (int)status is >= 400 and < 500
            && !IsSlowDownStatus(status))
        {
            _logger.LogWarning(ex,
                "{Provider}/{Strategy}: {Context} — request rejected (HTTP {StatusCode})",
                Name, strategyName, context, (int)status);
            outcome.Failures.Add(new ProviderRequestRejectedException(
                $"{Name} rejected the request (HTTP {(int)status})", status, ex));
            return;
        }

        _logger.LogWarning(ex, "{Provider}/{Strategy}: {Context}", Name, strategyName, context);
        await _healthMonitor.ReportFailureAsync(Name, ex.Message, ct).ConfigureAwait(false);
        outcome.Failures.Add(new ProviderUnavailableException(
            $"{Name} is unavailable: {ex.Message}", ex, (ex as HttpRequestException)?.StatusCode));
    }
}
