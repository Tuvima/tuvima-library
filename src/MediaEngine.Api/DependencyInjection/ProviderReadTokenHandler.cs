using System.Net.Http.Headers;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>Normalize legacy v3 templates before the transport or resilience handlers see a read token.</summary>
internal sealed class ProviderReadTokenHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Prepare(request);
        return base.SendAsync(request, ct);
    }

    internal static void Prepare(HttpRequestMessage request)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } uri
            || !uri.Query.Contains("api_key=", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var pairs = uri.Query[1..].Split('&');
        var keys = pairs.Where(p => p.StartsWith("api_key=", StringComparison.OrdinalIgnoreCase))
            .Select(p => Uri.UnescapeDataString(p[8..])).ToArray();
        if (!keys.Any(k => k.StartsWith("eyJ", StringComparison.Ordinal) && k.Count(c => c == '.') == 2))
        {
            return;
        }

        if (keys.Length != 1 || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || uri.IdnHost != "api.themoviedb.org" || !string.IsNullOrEmpty(uri.UserInfo)
            || request.Headers.Authorization is not null)
        {
            throw new InvalidOperationException("Unexpected destination or duplicate credentials for a read token.");
        }

        request.RequestUri = new UriBuilder(uri)
        {
            Query = string.Join('&', pairs.Where(p => !p.StartsWith("api_key=", StringComparison.OrdinalIgnoreCase)))
        }.Uri;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", keys[0]);
    }
}
