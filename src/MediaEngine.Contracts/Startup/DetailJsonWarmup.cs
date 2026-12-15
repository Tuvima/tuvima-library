using System.Text.Json;
using MediaEngine.Contracts.Details;

namespace MediaEngine.Contracts.Startup;

/// <summary>Build the detail contract once after the host starts listening. No library or profile data is read.</summary>
public static class DetailJsonWarmup
{
    public static void Schedule(JsonSerializerOptions options, CancellationToken stopping, Action<Exception> reportFailure)
    {
        _ = Task.Run(() =>
        {
            try
            {
                // GetTypeInfo caches the contract only on the read-only options used by the HTTP pipeline.
                options.MakeReadOnly();
                _ = options.GetTypeInfo(typeof(DetailPageViewModel));
            }
            catch (Exception ex)
            {
                // Warmup is optional. A real request still goes through the normal formatter and error handling.
                reportFailure(ex);
            }
        }, stopping);
    }
}
