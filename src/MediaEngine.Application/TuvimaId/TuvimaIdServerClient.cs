using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>Why a call to Tuvima ID did, or did not, go out.</summary>
public enum TuvimaIdCallOutcome
{
    /// <summary>The call was made and Tuvima ID answered; read <see cref="TuvimaIdCallResult.StatusCode"/>.</summary>
    Completed = 0,

    /// <summary>No Tuvima ID address is configured. Nothing was sent.</summary>
    ComingSoon,

    /// <summary>This server is not linked. Nothing was sent.</summary>
    NotLinked,

    /// <summary>The link record is here but the server's key is not (a restore without keys). Nothing was sent.</summary>
    NeedsLinkAgain,

    /// <summary>Tuvima ID said the server's client no longer exists (<c>invalid_client</c> twice). The local link and key were removed: "Unlinked from Tuvima ID".</summary>
    UnlinkedByTuvimaId,

    /// <summary>Tuvima ID could not be reached, or sent an answer that cannot be used.</summary>
    Unreachable,
}

/// <summary>The answer to one call. <see cref="Body"/> is Tuvima ID's text, or null when it sent none.</summary>
public sealed record TuvimaIdCallResult(TuvimaIdCallOutcome Outcome, int StatusCode = 0, string? Body = null)
{
    /// <summary>The call was answered with a 2xx status.</summary>
    public bool Succeeded => Outcome == TuvimaIdCallOutcome.Completed && StatusCode is >= 200 and < 300;

    /// <summary>The <c>error</c> code of a JSON problem answer (for example <c>plan_required</c>), or null.</summary>
    public string? ErrorCode => TuvimaIdJson.String(Body, "error");
}

/// <summary>
/// The one way later packets (plan proof, changes feed, names, return addresses, invitations) talk to Tuvima ID as a linked server. It adds the
/// server access token (contract 3.3), keeps it for its life, and sends nothing at all unless the feature is configured and this server is linked.
/// A <c>path</c> is below Tuvima ID's servers API (for example <c>me</c> or <c>me/changes?after=x</c>); a path that would leave it is refused.
/// </summary>
public interface ITuvimaIdServerClient
{
    Task<TuvimaIdCallResult> GetAsync(string path, CancellationToken ct = default);

    Task<TuvimaIdCallResult> PostAsync(string path, object? body, CancellationToken ct = default);

    Task<TuvimaIdCallResult> PatchAsync(string path, object body, CancellationToken ct = default);

    Task<TuvimaIdCallResult> PutAsync(string path, object body, CancellationToken ct = default);

    Task<TuvimaIdCallResult> DeleteAsync(string path, CancellationToken ct = default);
}

public sealed class TuvimaIdServerClient(
    IHttpClientFactory httpClients,
    TuvimaIdConfigurationProvider configuration,
    ITuvimaIdDiscovery discovery,
    TuvimaIdLocalLink store,
    TimeProvider clock,
    ILogger<TuvimaIdServerClient> logger) : ITuvimaIdServerClient
{
    private const int DefaultTokenSeconds = 900;
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    // One token request at a time, and none while the key is being rotated: a request signed with the old key a moment after Tuvima ID
    // accepted the new one would look like "unlinked".
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string? _token;
    private string? _tokenFor;
    private DateTimeOffset _tokenUntil;

    public Task<TuvimaIdCallResult> GetAsync(string path, CancellationToken ct = default) => SendAsync(HttpMethod.Get, path, null, ct, gateHeld: false);

    public Task<TuvimaIdCallResult> PostAsync(string path, object? body, CancellationToken ct = default) => SendAsync(HttpMethod.Post, path, body, ct, gateHeld: false);

    public Task<TuvimaIdCallResult> PatchAsync(string path, object body, CancellationToken ct = default) => SendAsync(HttpMethod.Patch, path, body, ct, gateHeld: false);

    public Task<TuvimaIdCallResult> PutAsync(string path, object body, CancellationToken ct = default) => SendAsync(HttpMethod.Put, path, body, ct, gateHeld: false);

    public Task<TuvimaIdCallResult> DeleteAsync(string path, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, path, null, ct, gateHeld: false);

    /// <summary>
    /// Key rotation (contract 3.4): asks Tuvima ID to accept <paramref name="newKey"/>'s public half, authenticated with the current key, and runs
    /// <paramref name="swap"/> only when Tuvima ID answered 204. No other call or token request runs in between.
    /// </summary>
    internal async Task<TuvimaIdCallResult> RotateKeyAsync(ECDsa newKey, Func<CancellationToken, Task> swap, CancellationToken ct)
    {
        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await SendAsync(HttpMethod.Post, "me/keys", new JsonObject { ["publicKey"] = TuvimaIdJose.PublicJwk(newKey) }, ct, gateHeld: true).ConfigureAwait(false);
            if (result is { Outcome: TuvimaIdCallOutcome.Completed, StatusCode: 204 })
            {
                await swap(ct).ConfigureAwait(false);
                InvalidateToken();
            }

            return result;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private async Task<TuvimaIdCallResult> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct, bool gateHeld)
    {
        var settings = configuration.Current;
        if (!settings.IsEnabled)
        {
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.ComingSoon);
        }

        using var local = await store.ReadAsync(ct).ConfigureAwait(false);
        if (local.Record is not { IsLinked: true } record)
        {
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.NotLinked);
        }

        if (local.Key is null)
        {
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.NeedsLinkAgain);
        }

        var found = await discovery.GetAsync(ct).ConfigureAwait(false);
        if (found.Endpoints is not { } endpoints)
        {
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }

        var target = Below(endpoints.ServersApi, path);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetTokenAsync(local.Key, record.ClientId!, endpoints, settings.ClientId, gateHeld, forceNew: attempt > 0, ct).ConfigureAwait(false);
            if (token.Failure is { } failure)
            {
                return failure;
            }

            var answer = await SendOnceAsync(method, target, token.Value!, body, ct).ConfigureAwait(false);
            if (answer.Outcome == TuvimaIdCallOutcome.Completed && answer.StatusCode == 401 && attempt == 0)
            {
                // The token may have been ended early on Tuvima's side; one fresh token is tried before giving up.
                InvalidateToken();
                continue;
            }

            return answer;
        }

        return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
    }

    private async Task<TuvimaIdCallResult> SendOnceAsync(HttpMethod method, Uri target, string token, object? body, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(method, target);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null)
            {
                request.Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), Encoding.UTF8, "application/json");
            }

            var client = httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, (int)response.StatusCode, string.IsNullOrEmpty(text) ? null : text);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("A call to Tuvima ID failed ({Reason}).", ex.HttpRequestError);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("A call to Tuvima ID timed out.");
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
    }

    private readonly record struct Token(string? Value, TuvimaIdCallResult? Failure);

    private async Task<Token> GetTokenAsync(
        ECDsa key, string serverClientId, TuvimaIdEndpoints endpoints, string appClientId, bool gateHeld, bool forceNew, CancellationToken ct)
    {
        if (!gateHeld)
        {
            await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            if (!forceNew && _token is not null && _tokenFor == serverClientId && clock.GetUtcNow() < _tokenUntil)
            {
                return new Token(_token, null);
            }

            InvalidateToken();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var assertion = TuvimaIdJose.CreateClientAssertion(key, serverClientId, endpoints.Issuer.AbsoluteUri, clock.GetUtcNow());
                var form = new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = serverClientId,
                    ["scope"] = "server",
                    ["client_assertion_type"] = TuvimaIdJose.AssertionType,
                    ["client_assertion"] = assertion,
                };

                var answer = await PostFormAsync(endpoints.Token, form, ct).ConfigureAwait(false);
                if (answer.Outcome != TuvimaIdCallOutcome.Completed)
                {
                    return new Token(null, answer);
                }

                if (answer.StatusCode == 200 && TuvimaIdJson.String(answer.Body, "access_token") is { Length: > 0 } accessToken)
                {
                    var seconds = TuvimaIdJson.Int(answer.Body, "expires_in") is { } given and > 0 ? Math.Min(given, DefaultTokenSeconds) : DefaultTokenSeconds;
                    _token = accessToken;
                    _tokenFor = serverClientId;
                    _tokenUntil = clock.GetUtcNow() + TimeSpan.FromSeconds(seconds) - Skew;
                    return new Token(accessToken, null);
                }

                if (answer.ErrorCode != "invalid_client")
                {
                    logger.LogWarning("Tuvima ID refused a server token request ({Status}).", answer.StatusCode);
                    return new Token(null, new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable, answer.StatusCode));
                }

                // invalid_client: a second, freshly signed assertion is tried once before this is believed.
            }

            await store.ClearAsync(unlinkedByTuvimaId: true, ct).ConfigureAwait(false);
            return new Token(null, new TuvimaIdCallResult(TuvimaIdCallOutcome.UnlinkedByTuvimaId, 401));
        }
        finally
        {
            if (!gateHeld)
            {
                _tokenGate.Release();
            }
        }
    }

    private void InvalidateToken()
    {
        _token = null;
        _tokenFor = null;
        _tokenUntil = DateTimeOffset.MinValue;
    }

    private async Task<TuvimaIdCallResult> PostFormAsync(Uri target, IReadOnlyDictionary<string, string> form, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = new FormUrlEncodedContent(form) };
            var client = httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, (int)response.StatusCode, string.IsNullOrEmpty(text) ? null : text);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Tuvima ID could not be reached for a token ({Reason}).", ex.HttpRequestError);
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("A token request to Tuvima ID timed out.");
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }
    }

    /// <summary>A path below the servers API. Anything that names another site, another folder or climbs up is refused, so the token cannot be sent elsewhere.</summary>
    private static Uri Below(Uri serversApi, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.StartsWith('/') || path.StartsWith('\\') || path.Contains("://", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("The path must be a plain path below the Tuvima ID servers API.", nameof(path));
        }

        var target = new Uri(serversApi, path);
        if (!target.AbsoluteUri.StartsWith(serversApi.AbsoluteUri, StringComparison.Ordinal))
        {
            throw new ArgumentException("The path must stay below the Tuvima ID servers API.", nameof(path));
        }

        return target;
    }
}

/// <summary>Reads single values out of Tuvima ID's small JSON answers. A body that is not JSON reads as "no value".</summary>
internal static class TuvimaIdJson
{
    public static string? String(string? body, string name) =>
        Property(body, name, out var element) && element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    public static int? Int(string? body, string name) =>
        Property(body, name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) ? value : null;

    public static bool Property(string? body, string name, out JsonElement value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var found))
            {
                value = found.Clone();
                return true;
            }
        }
        catch (JsonException)
        {
            // An answer that is not JSON (an error page from a proxy, say) simply has no value to read.
        }

        return false;
    }
}
