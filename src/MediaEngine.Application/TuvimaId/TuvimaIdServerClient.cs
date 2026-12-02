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

    /// <summary>Tuvima ID said the server's client no longer exists (<c>invalid_client</c> twice). The link is marked "Unlinked from Tuvima ID"; the key is kept until the owner unlinks here or links again.</summary>
    UnlinkedByTuvimaId,

    /// <summary>Tuvima ID refused the server's assertion and its clock differs from this computer's by more than a minute, so the refusal is put down to the clock. The link is left as it is.</summary>
    ClockOff,

    /// <summary>Tuvima ID could not be reached, or sent an answer that cannot be used.</summary>
    Unreachable,
}

/// <summary>The answer to one call. <see cref="Body"/> is Tuvima ID's text, or null when it sent none.</summary>
public sealed record TuvimaIdCallResult(TuvimaIdCallOutcome Outcome, int StatusCode = 0, string? Body = null, DateTimeOffset? ServerDate = null)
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

    /// <summary>The most this computer's clock may differ from Tuvima ID's (its <c>Date</c> header) before a refusal is put down to the clock.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(60);

    // One token request at a time, and none while the key is being rotated: a request signed with the old key a moment after Tuvima ID
    // accepted the new one would look like "unlinked". The key is read again inside this gate, never before it.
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
    /// Key rotation (contract 3.4), made safe against a crash or a lost answer. While no other call or token request runs:
    /// <list type="number">
    /// <item>a key left pending by an earlier rotation that did not finish is settled first (a token request finds which key Tuvima ID holds);</item>
    /// <item><paramref name="newKey"/> is saved as the pending key BEFORE Tuvima ID is asked to accept it;</item>
    /// <item>on 204 the pending key becomes the current key (the record first, the key file second, so a crash in between is finished by the next read);</item>
    /// <item>on a definite refusal (400 <c>bad_key</c> and the like) the pending key is discarded; when no answer came (or a 5xx), it is kept so the next call settles which key Tuvima ID holds.</item>
    /// </list>
    /// </summary>
    internal async Task<TuvimaIdCallResult> RotateKeyAsync(ECDsa newKey, CancellationToken ct)
    {
        var settings = configuration.Current;
        if (!settings.IsEnabled)
        {
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.ComingSoon);
        }

        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool unsettled;
            using (var local = await store.ReadAsync(ct).ConfigureAwait(false))
            {
                if (local.Record is not { IsLinked: true })
                {
                    return new TuvimaIdCallResult(TuvimaIdCallOutcome.NotLinked);
                }

                if (local.Key is null)
                {
                    return new TuvimaIdCallResult(TuvimaIdCallOutcome.NeedsLinkAgain);
                }

                unsettled = local.PendingKey is not null;
            }

            var found = await discovery.GetAsync(ct).ConfigureAwait(false);
            if (found.Endpoints is not { } endpoints)
            {
                return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
            }

            var target = Below(endpoints.ServersApi, "me/keys");
            var token = await GetTokenAsync(endpoints, settings.ClientId, gateHeld: true, forceNew: unsettled, ct).ConfigureAwait(false);
            if (token.Failure is { } failure)
            {
                return failure;
            }

            await store.SavePendingKeyAsync(newKey, ct).ConfigureAwait(false);
            var result = await SendOnceAsync(HttpMethod.Post, target, token.Value!, new JsonObject { ["publicKey"] = TuvimaIdJose.PublicJwk(newKey) }, ct).ConfigureAwait(false);
            if (result is { Outcome: TuvimaIdCallOutcome.Completed, StatusCode: 204 })
            {
                // Tuvima ID holds the new key. Finishing is a small local step, so it is not abandoned half way if the caller gives up now.
                await store.PromotePendingKeyAsync(newKey, CancellationToken.None).ConfigureAwait(false);
                InvalidateToken();
                return result;
            }

            InvalidateToken();
            if (result.Outcome != TuvimaIdCallOutcome.Completed || result.StatusCode >= 500)
            {
                // No clear answer: Tuvima ID may or may not have taken the key, so the pending key stays until a token request settles it.
                return result;
            }

            await store.DiscardPendingKeyAsync(CancellationToken.None).ConfigureAwait(false);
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

        // A first look, only so that nothing at all is sent while unlinked or without a key. The key that signs is read again inside the token gate.
        using (var local = await store.ReadAsync(ct).ConfigureAwait(false))
        {
            if (local.Record is not { IsLinked: true })
            {
                return new TuvimaIdCallResult(TuvimaIdCallOutcome.NotLinked);
            }

            if (local.Key is null)
            {
                return new TuvimaIdCallResult(TuvimaIdCallOutcome.NeedsLinkAgain);
            }
        }

        var found = await discovery.GetAsync(ct).ConfigureAwait(false);
        if (found.Endpoints is not { } endpoints)
        {
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable);
        }

        var target = Below(endpoints.ServersApi, path);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetTokenAsync(endpoints, settings.ClientId, gateHeld, forceNew: attempt > 0, ct).ConfigureAwait(false);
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
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, (int)response.StatusCode, string.IsNullOrEmpty(text) ? null : text, response.Headers.Date);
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

    private async Task<Token> GetTokenAsync(TuvimaIdEndpoints endpoints, string appClientId, bool gateHeld, bool forceNew, CancellationToken ct)
    {
        if (!gateHeld)
        {
            await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            // The link and key are read here, inside the gate, so a rotation that finished while this call waited is never signed over with the old key.
            using var local = await store.ReadAsync(ct).ConfigureAwait(false);
            if (local.Record is not { IsLinked: true } record)
            {
                return new Token(null, new TuvimaIdCallResult(TuvimaIdCallOutcome.NotLinked));
            }

            if (local.Key is null)
            {
                return new Token(null, new TuvimaIdCallResult(TuvimaIdCallOutcome.NeedsLinkAgain));
            }

            var serverClientId = record.ClientId!;
            if (!forceNew && _token is not null && _tokenFor == serverClientId && clock.GetUtcNow() < _tokenUntil)
            {
                return new Token(_token, null);
            }

            InvalidateToken();

            // The current key first. When a rotation was left unfinished, the pending key is the other one Tuvima ID may hold, so it is tried too
            // before this is believed to be an unlink.
            var candidates = new List<(ECDsa Key, bool IsPending)> { (local.Key, false) };
            if (local.PendingKey is not null)
            {
                candidates.Add((local.PendingKey, true));
            }

            TuvimaIdCallResult? refused = null;
            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var (candidate, isPending) in candidates)
                {
                    var assertion = TuvimaIdJose.CreateClientAssertion(candidate, serverClientId, endpoints.Issuer.AbsoluteUri, clock.GetUtcNow());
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
                        store.ClearClockNotice();
                        if (isPending)
                        {
                            // Tuvima ID holds the pending key: the rotation did go through, so it is finished here.
                            await store.PromotePendingKeyAsync(candidate, ct).ConfigureAwait(false);
                        }
                        else if (local.PendingKey is not null)
                        {
                            // Tuvima ID still holds the current key: the rotation never took, so the pending key is let go.
                            await store.DiscardPendingKeyAsync(ct).ConfigureAwait(false);
                        }

                        return new Token(accessToken, null);
                    }

                    if (answer.ErrorCode != "invalid_client")
                    {
                        logger.LogWarning("Tuvima ID refused a server token request ({Status}).", answer.StatusCode);
                        return new Token(null, new TuvimaIdCallResult(TuvimaIdCallOutcome.Unreachable, answer.StatusCode));
                    }

                    // invalid_client: a freshly signed assertion (and the other key, when there is one) is tried before this is believed.
                    refused = answer;
                }
            }

            // Every key was refused. A clock that is far off makes Tuvima ID refuse a good assertion too, so that is ruled out before this is
            // taken for an unlink: the answer's Date header says what time Tuvima ID thinks it is.
            if (refused?.ServerDate is { } serverNow && (serverNow - clock.GetUtcNow()).Duration() > ClockTolerance)
            {
                var difference = serverNow - clock.GetUtcNow();
                store.NoteClockOff(difference);
                logger.LogWarning("Tuvima ID refused the server's assertion and this computer's clock differs from its clock by {Seconds} seconds.", (int)difference.TotalSeconds);
                return new Token(null, new TuvimaIdCallResult(TuvimaIdCallOutcome.ClockOff, 401));
            }

            await store.MarkDroppedByTuvimaIdAsync(ct).ConfigureAwait(false);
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
            return new TuvimaIdCallResult(TuvimaIdCallOutcome.Completed, (int)response.StatusCode, string.IsNullOrEmpty(text) ? null : text, response.Headers.Date);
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
