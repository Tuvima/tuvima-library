using MediaEngine.Domain.Jobs;
using Xunit.Sdk;

namespace MediaEngine.Providers.Tests;

internal static class LiveProviderDiagnostics
{
    // Only wrap the lookup. Content assertions must never inherit a provider diagnosis.
    internal static async Task<T> RunAsync<T>(Func<Task<T>> lookup)
    {
        try
        {
            return await lookup();
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or AggregateException)
        {
            // Provider exception messages may contain a request URL or a key.
            throw new XunitException($"Live lookup: {Describe(error)}");
        }
    }

    internal static string Describe(Exception error)
    {
        if (error is AggregateException aggregate)
        {
            var reasons = aggregate.Flatten().InnerExceptions.Select(Describe).Distinct().ToArray();
            // A failed fallback must not hide a parser failure or a rejected request.
            return reasons.Length == 1 ? reasons[0] : "Mixed or unknown failures";
        }

        return error switch
        {
            HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
            OperationCanceledException or HttpRequestException
            {
                HttpRequestError:
                HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
            }
                => "Transport",
            ProviderUnavailableException { InnerException: { } cause } => Describe(cause),
            _ => "Unexpected lookup failure",
        };
    }
}
