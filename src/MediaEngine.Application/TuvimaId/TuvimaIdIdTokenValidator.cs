using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.TuvimaId;

/// <summary>What a checked Tuvima ID token said. <see cref="Subject"/> is the person's private id for this server: never log it or show it.</summary>
internal sealed record TuvimaIdTokenClaims(string Subject, string? Name, bool? EmailMatch, bool Mfa);

/// <summary>The result of checking an ID token. <see cref="Reason"/> is a short code for logs and tests (never a claim value).</summary>
internal sealed record TuvimaIdTokenCheck(TuvimaIdTokenClaims? Claims, string? Reason)
{
    public bool Succeeded => Claims is not null;

    public static TuvimaIdTokenCheck Fail(string reason) => new(null, reason);
}

/// <summary>
/// Checks the signed ID token Tuvima ID returns, completely, and offline once the published keys are held (contract 4.2): signature against the
/// keys in discovery's <c>jwks_uri</c> (read again once when the token names a key that is not held), <c>alg</c> ES256 or RS256 and only as the
/// published key allows, <c>iss</c>, <c>aud</c>, <c>exp</c>, <c>nonce</c> and <c>sub</c>. Nothing here logs a token or a claim.
/// </summary>
internal sealed class TuvimaIdIdTokenValidator(IHttpClientFactory httpClients, TimeProvider clock, ILogger logger)
{
    private const int MaxTokenLength = 16 * 1024;
    private const int MaxKeySetBytes = 256 * 1024;
    private static readonly TimeSpan KeepKeysFor = TimeSpan.FromHours(1);

    /// <summary>An unknown key id re-reads the key list, but never more often than this, so a flood of bad tokens cannot flood Tuvima ID.</summary>
    private static readonly TimeSpan MinimumRefetch = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<PublishedKey> _keys = [];
    private Uri? _keysFrom;
    private DateTimeOffset _fetchedAt = DateTimeOffset.MinValue;

    private sealed record PublishedKey(string? Kid, string Kty, string? Alg, string? Use, string? Crv, string? X, string? Y, string? N, string? E);

    public async Task<TuvimaIdTokenCheck> ValidateAsync(string idToken, TuvimaIdEndpoints endpoints, string clientId, string expectedNonce, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(idToken) || idToken.Length > MaxTokenLength)
        {
            return TuvimaIdTokenCheck.Fail("malformed");
        }

        var parts = idToken.Split('.');
        if (parts.Length != 3 || parts.Any(part => part.Length == 0))
        {
            return TuvimaIdTokenCheck.Fail("malformed");
        }

        JsonDocument headerDocument;
        JsonDocument payloadDocument;
        byte[] signature;
        try
        {
            headerDocument = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0]));
            payloadDocument = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            signature = Base64Url.DecodeFromChars(parts[2]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return TuvimaIdTokenCheck.Fail("malformed");
        }

        using (headerDocument)
        using (payloadDocument)
        {
            var header = headerDocument.RootElement;
            var payload = payloadDocument.RootElement;
            if (header.ValueKind != JsonValueKind.Object || payload.ValueKind != JsonValueKind.Object)
            {
                return TuvimaIdTokenCheck.Fail("malformed");
            }

            var alg = Text(header, "alg");
            if (alg is not ("ES256" or "RS256"))
            {
                return TuvimaIdTokenCheck.Fail("alg");
            }

            var kid = Text(header, "kid");
            var key = await FindKeyAsync(endpoints, kid, alg, ct).ConfigureAwait(false);
            if (key.Failure is { } failure)
            {
                return TuvimaIdTokenCheck.Fail(failure);
            }

            if (!SignatureValid(key.Key!, alg, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature))
            {
                return TuvimaIdTokenCheck.Fail("bad_signature");
            }

            return CheckClaims(payload, endpoints, clientId, expectedNonce);
        }
    }

    private TuvimaIdTokenCheck CheckClaims(JsonElement payload, TuvimaIdEndpoints endpoints, string clientId, string expectedNonce)
    {
        if (Text(payload, "iss") != endpoints.Issuer.AbsoluteUri)
        {
            return TuvimaIdTokenCheck.Fail("iss");
        }

        if (!AudienceMatches(payload, clientId))
        {
            return TuvimaIdTokenCheck.Fail("aud");
        }

        var now = clock.GetUtcNow();
        if (Number(payload, "exp") is not { } exp || DateTimeOffset.FromUnixTimeSeconds(exp) + Skew <= now)
        {
            return TuvimaIdTokenCheck.Fail("exp");
        }

        if ((Number(payload, "iat") is { } iat && DateTimeOffset.FromUnixTimeSeconds(iat) > now + Skew)
            || (Number(payload, "nbf") is { } nbf && DateTimeOffset.FromUnixTimeSeconds(nbf) > now + Skew))
        {
            return TuvimaIdTokenCheck.Fail("iat");
        }

        var nonce = Text(payload, "nonce");
        if (nonce is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(nonce), Encoding.UTF8.GetBytes(expectedNonce)))
        {
            return TuvimaIdTokenCheck.Fail("nonce");
        }

        if (Text(payload, "sub") is not { Length: > 0 and <= 300 } subject)
        {
            return TuvimaIdTokenCheck.Fail("sub");
        }

        var name = Text(payload, "name")?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100 || name.Any(char.IsControl))
        {
            name = null;
        }

        // Missing, or anything but a real true or false, means "ask locally".
        bool? emailMatch = payload.TryGetProperty("tuvima_email_match", out var match) && match.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? match.ValueKind == JsonValueKind.True
            : null;
        var mfa = payload.TryGetProperty("tuvima_mfa", out var factor) && factor.ValueKind == JsonValueKind.True;
        return new TuvimaIdTokenCheck(new TuvimaIdTokenClaims(subject, name, emailMatch, mfa), null);
    }

    private static bool AudienceMatches(JsonElement payload, string clientId)
    {
        if (!payload.TryGetProperty("aud", out var aud))
        {
            return false;
        }

        if (aud.ValueKind == JsonValueKind.String)
        {
            return aud.GetString() == clientId;
        }

        if (aud.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var values = aud.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()).ToList();
        return values.Contains(clientId) && (values.Count == 1 || Text(payload, "azp") == clientId);
    }

    private readonly record struct KeyLookup(PublishedKey? Key, string? Failure);

    private async Task<KeyLookup> FindKeyAsync(TuvimaIdEndpoints endpoints, string? kid, string alg, CancellationToken ct)
    {
        if (endpoints.Jwks is not { } keysAddress)
        {
            return new KeyLookup(null, "no_jwks");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = clock.GetUtcNow();
            if (_keysFrom != keysAddress || now - _fetchedAt >= KeepKeysFor)
            {
                if (!await RefreshAsync(keysAddress, ct).ConfigureAwait(false))
                {
                    return new KeyLookup(null, "jwks_unreachable");
                }
            }

            var found = Match(kid, alg);
            if (found is null && now - _fetchedAt >= MinimumRefetch)
            {
                // A new signing key may have been published since the list was read.
                if (!await RefreshAsync(keysAddress, ct).ConfigureAwait(false))
                {
                    return new KeyLookup(null, "jwks_unreachable");
                }

                found = Match(kid, alg);
            }

            return found is null ? new KeyLookup(null, "kid_unknown") : new KeyLookup(found, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The published key for this token: the one named by <c>kid</c> (or the only candidate when the token names none), usable for <paramref name="alg"/> and no other.</summary>
    private PublishedKey? Match(string? kid, string alg)
    {
        var expectedType = alg == "ES256" ? "EC" : "RSA";
        var candidates = _keys.Where(key =>
            key.Kty == expectedType
            && (key.Alg is null || key.Alg == alg)
            && (key.Use is null || key.Use == "sig")).ToList();
        if (kid is not null)
        {
            return candidates.FirstOrDefault(key => key.Kid == kid);
        }

        return candidates.Count == 1 ? candidates[0] : null;
    }

    private async Task<bool> RefreshAsync(Uri keysAddress, CancellationToken ct)
    {
        try
        {
            var client = httpClients.CreateClient(TuvimaIdHttp.ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, keysAddress);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            _fetchedAt = clock.GetUtcNow();
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Tuvima ID's signing keys could not be read ({Status}).", (int)response.StatusCode);
                return false;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length > MaxKeySetBytes)
            {
                return false;
            }

            using var document = JsonDocument.Parse(bytes);
            var keys = new List<PublishedKey>();
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("keys", out var list)
                && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray().Take(50))
                {
                    if (item.ValueKind == JsonValueKind.Object && Text(item, "kty") is { } kty)
                    {
                        keys.Add(new PublishedKey(Text(item, "kid"), kty, Text(item, "alg"), Text(item, "use"), Text(item, "crv"), Text(item, "x"), Text(item, "y"), Text(item, "n"), Text(item, "e")));
                    }
                }
            }

            _keys = keys;
            _keysFrom = keysAddress;
            return true;
        }
        catch (HttpRequestException ex)
        {
            _fetchedAt = clock.GetUtcNow();
            logger.LogWarning("Tuvima ID's signing keys could not be reached ({Reason}).", ex.HttpRequestError);
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _fetchedAt = clock.GetUtcNow();
            logger.LogWarning("Reading Tuvima ID's signing keys timed out.");
            return false;
        }
        catch (JsonException)
        {
            _fetchedAt = clock.GetUtcNow();
            logger.LogWarning("Tuvima ID's signing keys were not valid JSON.");
            return false;
        }
    }

    private static bool SignatureValid(PublishedKey key, string alg, byte[] signedData, byte[] signature)
    {
        try
        {
            if (alg == "ES256")
            {
                if (key.Crv != "P-256" || key.X is null || key.Y is null)
                {
                    return false;
                }

                using var ec = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = Base64Url.DecodeFromChars(key.X), Y = Base64Url.DecodeFromChars(key.Y) },
                });
                return ec.VerifyData(signedData, signature, HashAlgorithmName.SHA256);
            }

            if (key.N is null || key.E is null)
            {
                return false;
            }

            using var rsa = RSA.Create(new RSAParameters { Modulus = Base64Url.DecodeFromChars(key.N), Exponent = Base64Url.DecodeFromChars(key.E) });
            return rsa.VerifyData(signedData, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            // A published key that cannot be built, or a signature of the wrong shape, is simply a signature that does not check out.
            return false;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
}
