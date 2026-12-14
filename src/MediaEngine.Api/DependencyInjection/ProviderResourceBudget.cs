using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Jobs;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>Count physical sends by API resource across rotations of the named HTTP client.</summary>
internal sealed class ProviderResourceBudget
{
    private readonly Uri _api;
    private readonly int _limit;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, Queue<long>> _windows = new(StringComparer.OrdinalIgnoreCase);

    private ProviderResourceBudget(Uri api, int limit, TimeProvider clock)
        => (_api, _limit, _clock) = (api, limit, clock);

    internal static ProviderResourceBudget? Create(ProviderConfiguration config, TimeProvider clock) =>
        config.RateLimit?.RequestsPerResourcePerHour is int limit && limit > 0
        && config.Endpoints.TryGetValue("api", out var endpoint)
        && Uri.TryCreate(endpoint.TrimEnd('/') + "/", UriKind.Absolute, out var api)
            ? new(api, limit, clock) : null;

    internal void Reserve(Uri request)
    {
        if (!_api.IsBaseOf(request))
        {
            return;
        }
        // Only the first route segment, never an identifier, query or credential.
        var resource = request.AbsolutePath[_api.AbsolutePath.Length..].TrimStart('/').Split('/', 2)[0];
        lock (_windows)
        {
            if (!_windows.TryGetValue(resource, out var window))
            {
                _windows[resource] = window = new();
            }

            var now = _clock.GetTimestamp();
            var hour = TimeSpan.FromHours(1);
            while (window.Count > 0 && _clock.GetElapsedTime(window.Peek(), now) >= hour)
            {
                window.Dequeue();
            }

            if (window.Count >= _limit)
            {
                throw new RateLimitedDependencyException("Hourly provider resource limit reached.",
                    hour - _clock.GetElapsedTime(window.Peek(), now));
            }

            window.Enqueue(now);
        }
    }
}

internal sealed class ProviderResourceLimitHandler(ProviderResourceBudget budget) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        budget.Reserve(request.RequestUri!);
        return base.SendAsync(request, cancellationToken);
    }
}
