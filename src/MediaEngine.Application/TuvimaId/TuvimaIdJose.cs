using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MediaEngine.Application.TuvimaId;

/// <summary>
/// The small amount of JOSE the server needs (contract 3.2 and 3.3), written by hand so no extra library is added: the server's ES256 (P-256)
/// public key as a JWK, its RFC 7638 thumbprint, and the signed client assertion. Nothing here logs.
/// </summary>
internal static class TuvimaIdJose
{
    /// <summary>The longest an assertion may live (the contract allows five minutes; a shorter life leaves room for clocks that differ).</summary>
    public static readonly TimeSpan AssertionLifetime = TimeSpan.FromSeconds(120);

    public const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
    public const string AssertionHeaderType = "client-authentication+jwt";

    /// <summary>The <c>typ</c> of a server note, the note a server signs to call Tuvima Social (contract 14.2).</summary>
    public const string ServerNoteHeaderType = "tuvima-server+jwt";

    /// <summary>The <c>typ</c> of a seat ticket, the note a server signs to give one profile a seat in a chat room (contract 14.3).</summary>
    public const string SeatTicketHeaderType = "tuvima-seat+jwt";

    public static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>True for a P-256 key, the only curve the contract accepts.</summary>
    public static bool IsP256(ECDsa key)
    {
        var oid = key.ExportParameters(false).Curve.Oid;
        return oid.Value == "1.2.840.10045.3.1.7" || oid.FriendlyName == "nistP256";
    }

    public static JsonObject PublicJwk(ECDsa key)
    {
        var parameters = key.ExportParameters(false);
        return new JsonObject
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["x"] = Base64Url.EncodeToString(parameters.Q.X!),
            ["y"] = Base64Url.EncodeToString(parameters.Q.Y!),
            ["use"] = "sig",
            ["alg"] = "ES256",
        };
    }

    /// <summary>The RFC 7638 thumbprint: SHA-256 of the key's required members in a fixed order.</summary>
    public static string Thumbprint(ECDsa key)
    {
        var parameters = key.ExportParameters(false);
        var canonical = $"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{Base64Url.EncodeToString(parameters.Q.X!)}\",\"y\":\"{Base64Url.EncodeToString(parameters.Q.Y!)}\"}}";
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary>
    /// A new <c>private_key_jwt</c> assertion for one call: <c>typ</c> client-authentication+jwt, <c>aud</c> the issuer with its trailing slash,
    /// <c>iss</c> and <c>sub</c> the server's client id, a short life, and a new <c>jti</c> every time (a repeat is refused).
    /// </summary>
    public static string CreateClientAssertion(ECDsa key, string clientId, string issuer, DateTimeOffset now)
    {
        var header = new JsonObject { ["alg"] = "ES256", ["typ"] = AssertionHeaderType };
        var payload = new JsonObject
        {
            ["iss"] = clientId,
            ["sub"] = clientId,
            ["aud"] = issuer,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = (now + AssertionLifetime).ToUnixTimeSeconds(),
            ["jti"] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
        };

        var signingInput = $"{Encode(header)}.{Encode(payload)}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256);
        return $"{signingInput}.{Base64Url.EncodeToString(signature)}";
    }

    /// <summary>
    /// A signed JWT for Tuvima Social (contract 14.2 and 14.3): header <c>alg</c> ES256, the given <c>typ</c> and <c>kid</c> (the key's RFC 7638
    /// thumbprint, the same one Tuvima ID holds for the server), the given claims, and an ES256 signature in the compact (r then s) form JWS needs.
    /// </summary>
    public static string CreateSignedJwt(ECDsa key, string type, JsonObject claims)
    {
        var header = new JsonObject { ["alg"] = "ES256", ["typ"] = type, ["kid"] = Thumbprint(key) };
        var signingInput = $"{Encode(header)}.{Encode(claims)}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256);
        return $"{signingInput}.{Base64Url.EncodeToString(signature)}";
    }

    /// <summary>A new random identifier (16 random bytes, base64url, 22 characters): a <c>jti</c> or a seat.</summary>
    public static string NewRandomId() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

    private static string Encode(JsonObject node) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(node.ToJsonString(JsonSerializerOptions.Default)));
}
