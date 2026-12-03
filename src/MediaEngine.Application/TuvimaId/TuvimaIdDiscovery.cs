using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>The name of the Engine's one outbound client for Tuvima ID. Every call to Tuvima goes through it.</summary>
public static class TuvimaIdHttp
{
    public const string ClientName = "tuvima_id";
}

/// <summary>The addresses Tuvima ID's discovery document names (contract 2). Never hard-coded.</summary>
public sealed record TuvimaIdEndpoints(
    Uri Issuer,
    Uri DeviceAuthorization,
    Uri Token,
    Uri ServersApi,
    Uri? PushedAuthorizationRequest,
    Uri? Authorization,
    Uri? PlanProofKeys,
    Uri? Jwks,
    Uri? EndSession);

public enum TuvimaIdDiscoveryFailure
{
    None = 0,

    /// <summary>No usable issuer address is configured. Nothing was sent.</summary>
    NotConfigured,

    /// <summary>Tuvima ID did not answer.</summary>
    Unreachable,

    /// <summary>Tuvima ID answered with a document this Library will not trust (wrong issuer, or addresses on another site).</summary>
    Invalid,
}

public sealed record TuvimaIdDiscoveryResult(TuvimaIdEndpoints? Endpoints, TuvimaIdDiscoveryFailure Failure);

public interface ITuvimaIdDiscovery
{
    /// <summary>The endpoints, read from the issuer's discovery document the first time they are needed and kept for an hour. Never called at startup.</summary>
    Task<TuvimaIdDiscoveryResult> GetAsync(CancellationToken ct = default);
}

public sealed class TuvimaIdDiscovery(
    IHttpClientFactory httpClients,
    TuvimaIdConfigurationProvider configuration,
    TimeProvider clock,
    ILogger<TuvimaIdDiscovery> logger) : ITuvimaIdDiscovery
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(1);
    private const int MaxDocumentBytes = 256 * 1024;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private TuvimaIdEndpoints? _cached;
    private DateTimeOffset _cachedUntil;

    public async Task<TuvimaIdDiscoveryResult> GetAsync(CancellationToken ct = default)
    {
        var issuer = configuration.Current.IssuerOrNull();
        if (issuer is null)
        {
            return new TuvimaIdDiscoveryResult(null, TuvimaIdDiscoveryFailure.NotConfigured);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached is { } cached && cached.Issuer == issuer && clock.GetUtcNow() < _cachedUntil)
            {
                return new TuvimaIdDiscoveryResult(cached, TuvimaIdDiscoveryFailure.None);
            }

            _cached = null;
            var fetched = await FetchAsync(issuer, ct).ConfigureAwait(false);
            if (fetched.Endpoints is not null)
            {
                _cached = fetched.Endpoints;
                _cachedUntil = clock.GetUtcNow() + KeepFor;
            }

            return fetched;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TuvimaIdDiscoveryResult> FetchAsync(Uri issuer, CancellationToken ct)
    {
        try
        {
            var client = httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(issuer, ".well-known/openid-configuration"));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Tuvima ID discovery answered {Status}.", (int)response.StatusCode);
                return new TuvimaIdDiscoveryResult(null, TuvimaIdDiscoveryFailure.Unreachable);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length > MaxDocumentBytes)
            {
                return new TuvimaIdDiscoveryResult(null, TuvimaIdDiscoveryFailure.Invalid);
            }

            using var document = JsonDocument.Parse(bytes);
            return Validate(issuer, document.RootElement);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Tuvima ID could not be reached for discovery ({Reason}).", ex.HttpRequestError);
            return new TuvimaIdDiscoveryResult(null, TuvimaIdDiscoveryFailure.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Tuvima ID discovery timed out.");
            return new TuvimaIdDiscoveryResult(null, TuvimaIdDiscoveryFailure.Unreachable);
        }
        catch (JsonException)
        {
            logger.LogWarning("Tuvima ID discovery was not valid JSON.");
            return new TuvimaIdDiscoveryResult(null, TuvimaIdDiscoveryFailure.Invalid);
        }
    }

    private static TuvimaIdDiscoveryResult Validate(Uri issuer, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || Text(root, "issuer") is not { } announced
            || !Uri.TryCreate(announced, UriKind.Absolute, out var announcedIssuer)
            || announcedIssuer != issuer)
        {
            return Invalid();
        }

        // Addresses that receive the server's signed assertions or tokens must be on the issuer's own site.
        var device = Secure(root, "device_authorization_endpoint", issuer, required: true, out var ok1);
        var token = Secure(root, "token_endpoint", issuer, required: true, out var ok2);
        var servers = Secure(root, "tuvima_servers_api", issuer, required: true, out var ok3);
        var par = Secure(root, "pushed_authorization_request_endpoint", issuer, required: false, out var ok4);
        var authorization = Secure(root, "authorization_endpoint", issuer, required: false, out var ok5);
        if (!(ok1 && ok2 && ok3 && ok4 && ok5) || device is null || token is null || servers is null)
        {
            return Invalid();
        }

        // The servers API address is a folder: calls are made below it.
        if (!servers.AbsoluteUri.EndsWith('/'))
        {
            servers = new Uri(servers.AbsoluteUri + "/", UriKind.Absolute);
        }

        return new TuvimaIdDiscoveryResult(
            new TuvimaIdEndpoints(issuer, device, token, servers, par, authorization, Https(root, "tuvima_plan_proof_keys_uri"), Https(root, "jwks_uri"), Https(root, "end_session_endpoint")),
            TuvimaIdDiscoveryFailure.None);

        static TuvimaIdDiscoveryResult Invalid() => new(null, TuvimaIdDiscoveryFailure.Invalid);
    }

    private static Uri? Secure(JsonElement root, string name, Uri issuer, bool required, out bool valid)
    {
        var text = Text(root, name);
        if (text is null)
        {
            valid = !required;
            return null;
        }

        valid = Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.Scheme == issuer.Scheme
            && uri.Host.Equals(issuer.Host, StringComparison.OrdinalIgnoreCase)
            && uri.Port == issuer.Port;
        return valid ? uri : null;
    }

    private static Uri? Https(JsonElement root, string name) =>
        Text(root, name) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ? uri : null;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
