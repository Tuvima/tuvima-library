using MediaEngine.Domain.Jobs;

namespace MediaEngine.Providers.Services;

/// <summary>Honor a provider pause for both new calls and calls already in its rate-limit queue.</summary>
internal sealed class ProviderRetryWindow
{
    private long _retryAfterTicks;

    public static bool IsThrottle(System.Net.HttpStatusCode status) =>
        status == System.Net.HttpStatusCode.TooManyRequests || (int)status == 420;

    public void Check()
    {
        var remaining = Interlocked.Read(ref _retryAfterTicks) - DateTimeOffset.UtcNow.UtcTicks;
        if (remaining > 0)
        {
            throw new RateLimitedDependencyException("The provider requested a pause.", TimeSpan.FromTicks(remaining));
        }
    }

    public async Task<HttpResponseMessage> SendAsync(
        Func<Task<HttpResponseMessage>> send, Func<Task>? reportThrottle = null)
    {
        Check();
        var response = await send().ConfigureAwait(false);
        var retry = response.Headers.RetryAfter;
        if (!IsThrottle(response.StatusCode)
            && !(response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && retry is not null))
        {
            return response;
        }

        response.Dispose();
        var now = DateTimeOffset.UtcNow;
        var until = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.FromMinutes(1));
        if (until <= now)
        {
            until = now.AddSeconds(1);
        }

        long current;
        while ((current = Interlocked.Read(ref _retryAfterTicks)) < until.UtcTicks
            && Interlocked.CompareExchange(ref _retryAfterTicks, until.UtcTicks, current) != current) { }

        // Count the provider's response once. Queued callers only observe the deadline.
        if (reportThrottle is not null)
        {
            await reportThrottle().ConfigureAwait(false);
        }

        Check();
        throw new RateLimitedDependencyException("The provider requested a pause.", TimeSpan.FromSeconds(1));
    }
}
