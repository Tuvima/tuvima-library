using MediaEngine.Providers.Services;

namespace MediaEngine.Providers.Adapters;

public sealed partial class ConfigDrivenAdapter
{
    private readonly ProviderRetryWindow _retryWindow = new();

    private Task<HttpResponseMessage> SendLookupAsync(HttpClient client, HttpRequestMessage request, CancellationToken ct) =>
        _retryWindow.SendAsync(() => client.SendAsync(request, ct),
            () => _healthMonitor.ReportFailureAsync(Name, "The provider requested a pause.", ct));

    private static bool IsSlowDownStatus(System.Net.HttpStatusCode status) =>
        ProviderRetryWindow.IsThrottle(status);
}
