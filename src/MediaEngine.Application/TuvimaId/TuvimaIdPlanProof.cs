using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MediaEngine.Application.TuvimaId;

/// <summary>The plan names Tuvima ID can put in a plan proof (contract 6). <see cref="WatchChat"/> and <see cref="WatchPlus"/> are only recorded: nothing here acts on them yet (spec A5).</summary>
public static class TuvimaIdPlanFeatures
{
    public const string SignIn = "sign_in";
    public const string Connect = "connect";
    public const string WatchChat = "watch_chat";
    public const string WatchPlus = "watch_plus";
}

/// <summary>What the plan proof says the owner's plan is right now (contract 6).</summary>
public enum TuvimaIdPlanStatus
{
    Active = 0,

    /// <summary>Past <c>paidThrough</c>, before <c>graceUntil</c>: still working, ending soon.</summary>
    Grace,

    /// <summary>After <c>graceUntil</c>: the owner's plan has lapsed. Tuvima ID refuses sign-ins.</summary>
    Paused,
}

/// <summary>The facts of one plan proof that passed its signature and claim checks. Times are Tuvima ID's.</summary>
public sealed record TuvimaIdPlanProof(
    TuvimaIdPlanStatus Status,
    IReadOnlyList<string> Features,
    IReadOnlyDictionary<string, long> Limits,
    DateTimeOffset? PaidThrough,
    DateTimeOffset? GraceUntil,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Why a plan proof was not accepted. None of these names carry anything from the proof itself.</summary>
public enum TuvimaIdPlanProofFailure
{
    None = 0,
    Malformed,
    WrongAlgorithm,
    WrongType,

    /// <summary>The key id is not in the key list this server holds (the list may be out of date).</summary>
    UnknownKey,

    BadSignature,
    WrongIssuer,
    WrongAudience,
    WrongServer,
    WrongVersion,
    BadClaims,

    /// <summary>Signed correctly but past its <c>exp</c>.</summary>
    Expired,

    /// <summary>Signed correctly but issued further in the future than any clock difference explains.</summary>
    IssuedInTheFuture,
}

public sealed record TuvimaIdPlanProofCheck(TuvimaIdPlanProof? Proof, TuvimaIdPlanProofFailure Failure)
{
    public bool IsValid => Proof is not null;
}

/// <summary>The public keys Tuvima ID signs plan proofs with (a JWKS, from <c>tuvima_plan_proof_keys_uri</c>). Only P-256 signing keys with a key id are kept.</summary>
public sealed class TuvimaIdPlanProofKeys
{
    public const int MaxJsonLength = 64 * 1024;

    private readonly Dictionary<string, ECParameters> _keys;

    private TuvimaIdPlanProofKeys(Dictionary<string, ECParameters> keys) => _keys = keys;

    public int Count => _keys.Count;

    public bool Contains(string keyId) => _keys.ContainsKey(keyId);

    /// <summary>The key list in a JWKS document, or null when it is not one or holds no usable key.</summary>
    public static TuvimaIdPlanProofKeys? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonLength)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("keys", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var keys = new Dictionary<string, ECParameters>(StringComparer.Ordinal);
            foreach (var item in list.EnumerateArray().Take(32))
            {
                if (item.ValueKind == JsonValueKind.Object
                    && Text(item, "kid") is { Length: > 0 and <= 128 } kid
                    && Text(item, "kty") == "EC"
                    && Text(item, "crv") == "P-256"
                    && Text(item, "use") is null or "sig"
                    && Text(item, "x") is { } x
                    && Text(item, "y") is { } y
                    && TryPoint(x, y, out var parameters))
                {
                    keys[kid] = parameters;
                }
            }

            return keys.Count == 0 ? null : new TuvimaIdPlanProofKeys(keys);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal bool Verify(string keyId, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        if (!_keys.TryGetValue(keyId, out var parameters) || signature.Length != 64)
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create(parameters);
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryPoint(string x, string y, out ECParameters parameters)
    {
        parameters = default;
        try
        {
            var px = Base64Url.DecodeFromChars(x);
            var py = Base64Url.DecodeFromChars(y);
            if (px.Length != 32 || py.Length != 32)
            {
                return false;
            }

            parameters = new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = px, Y = py } };

            // A point that is not on the curve is refused here rather than at the first proof.
            using var probe = ECDsa.Create(parameters);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }
}

/// <summary>
/// Checks a plan proof (contract 6): ES256, header <c>typ</c> <c>tuvima-plan+jwt</c>, a <c>kid</c> in the published key list, <c>iss</c> the issuer,
/// <c>aud</c> this server's client id, <c>sub</c> this server's id, <c>v</c> 1, and well-formed status, features, limits and dates. The checks that
/// need a clock (<c>exp</c>, <c>iat</c>) are separate, so a stored proof can be read again later without being thrown away for being old.
/// Nothing here logs.
/// </summary>
public static class TuvimaIdPlanProofVerifier
{
    public const int MaxProofLength = 8192;

    /// <summary>How far ahead of this computer's clock a proof may say it was issued before it is not believed.</summary>
    public static readonly TimeSpan IssuedAtTolerance = TimeSpan.FromMinutes(5);

    public const string HeaderType = "tuvima-plan+jwt";

    public static TuvimaIdPlanProofCheck Check(string? proof, TuvimaIdPlanProofKeys keys, Uri issuer, string clientId, string serverId)
    {
        if (string.IsNullOrEmpty(proof) || proof.Length > MaxProofLength)
        {
            return Failed(TuvimaIdPlanProofFailure.Malformed);
        }

        var parts = proof.Split('.');
        if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty))
        {
            return Failed(TuvimaIdPlanProofFailure.Malformed);
        }

        byte[] headerBytes;
        byte[] payloadBytes;
        byte[] signature;
        try
        {
            headerBytes = Base64Url.DecodeFromChars(parts[0]);
            payloadBytes = Base64Url.DecodeFromChars(parts[1]);
            signature = Base64Url.DecodeFromChars(parts[2]);
        }
        catch (FormatException)
        {
            return Failed(TuvimaIdPlanProofFailure.Malformed);
        }

        try
        {
            using var header = JsonDocument.Parse(headerBytes);
            var head = header.RootElement;
            if (head.ValueKind != JsonValueKind.Object)
            {
                return Failed(TuvimaIdPlanProofFailure.Malformed);
            }

            if (Text(head, "alg") != "ES256" || head.TryGetProperty("crit", out _) || head.TryGetProperty("jku", out _) || head.TryGetProperty("jwk", out _))
            {
                return Failed(TuvimaIdPlanProofFailure.WrongAlgorithm);
            }

            if (!string.Equals(Text(head, "typ"), HeaderType, StringComparison.OrdinalIgnoreCase))
            {
                return Failed(TuvimaIdPlanProofFailure.WrongType);
            }

            if (Text(head, "kid") is not { Length: > 0 } keyId || !keys.Contains(keyId))
            {
                return Failed(TuvimaIdPlanProofFailure.UnknownKey);
            }

            if (!keys.Verify(keyId, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature))
            {
                return Failed(TuvimaIdPlanProofFailure.BadSignature);
            }
        }
        catch (JsonException)
        {
            return Failed(TuvimaIdPlanProofFailure.Malformed);
        }

        try
        {
            using var payload = JsonDocument.Parse(payloadBytes);
            return ReadClaims(payload.RootElement, issuer, clientId, serverId);
        }
        catch (JsonException)
        {
            return Failed(TuvimaIdPlanProofFailure.Malformed);
        }
    }

    /// <summary>The clock-based acceptance of a proof that has just been fetched: not past its <c>exp</c>, and not issued absurdly far ahead.</summary>
    public static TuvimaIdPlanProofFailure CheckFresh(TuvimaIdPlanProof proof, DateTimeOffset now)
    {
        // A paused proof grants nothing, so it is believed even when its life is already over (the grace it was bounded by has ended).
        if (now >= proof.ExpiresAt && proof.Status != TuvimaIdPlanStatus.Paused)
        {
            return TuvimaIdPlanProofFailure.Expired;
        }

        return proof.IssuedAt > now + IssuedAtTolerance ? TuvimaIdPlanProofFailure.IssuedInTheFuture : TuvimaIdPlanProofFailure.None;
    }

    private static TuvimaIdPlanProofCheck ReadClaims(JsonElement claims, Uri issuer, string clientId, string serverId)
    {
        if (claims.ValueKind != JsonValueKind.Object)
        {
            return Failed(TuvimaIdPlanProofFailure.Malformed);
        }

        if (Text(claims, "iss") != issuer.AbsoluteUri)
        {
            return Failed(TuvimaIdPlanProofFailure.WrongIssuer);
        }

        // aud must be exactly the server's client id: a string, not a list that merely contains it.
        if (Text(claims, "aud") != clientId)
        {
            return Failed(TuvimaIdPlanProofFailure.WrongAudience);
        }

        if (Text(claims, "sub") != serverId)
        {
            return Failed(TuvimaIdPlanProofFailure.WrongServer);
        }

        if (!claims.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1)
        {
            return Failed(TuvimaIdPlanProofFailure.WrongVersion);
        }

        if (!TryUnix(claims, "iat", out var issuedAt) || !TryUnix(claims, "exp", out var expires))
        {
            return Failed(TuvimaIdPlanProofFailure.BadClaims);
        }

        var status = Text(claims, "status") switch
        {
            "active" => (TuvimaIdPlanStatus?)TuvimaIdPlanStatus.Active,
            "grace" => TuvimaIdPlanStatus.Grace,
            "paused" => TuvimaIdPlanStatus.Paused,
            _ => null,
        };
        if (status is null || (status != TuvimaIdPlanStatus.Paused && expires <= issuedAt))
        {
            // A paused proof grants nothing, so its life may already be over; any other proof must have a life.
            return Failed(TuvimaIdPlanProofFailure.BadClaims);
        }

        var features = new List<string>();
        if (claims.TryGetProperty("features", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 32)
            {
                return Failed(TuvimaIdPlanProofFailure.BadClaims);
            }

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: > 0 and <= 64 } name)
                {
                    return Failed(TuvimaIdPlanProofFailure.BadClaims);
                }

                if (!features.Contains(name, StringComparer.Ordinal))
                {
                    features.Add(name);
                }
            }
        }

        var limits = new Dictionary<string, long>(StringComparer.Ordinal);
        if (claims.TryGetProperty("limits", out var limitObject))
        {
            if (limitObject.ValueKind != JsonValueKind.Object)
            {
                return Failed(TuvimaIdPlanProofFailure.BadClaims);
            }

            foreach (var limit in limitObject.EnumerateObject().Take(32))
            {
                if (limit.Value.ValueKind == JsonValueKind.Number && limit.Value.TryGetInt64(out var amount))
                {
                    limits[limit.Name] = amount;
                }
            }
        }

        if (!TryDate(claims, "paidThrough", out var paidThrough) || !TryDate(claims, "graceUntil", out var graceUntil))
        {
            return Failed(TuvimaIdPlanProofFailure.BadClaims);
        }

        return new TuvimaIdPlanProofCheck(
            new TuvimaIdPlanProof(status.Value, features, limits, paidThrough, graceUntil, issuedAt, expires),
            TuvimaIdPlanProofFailure.None);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryUnix(JsonElement claims, string name, out DateTimeOffset value)
    {
        value = default;
        if (!claims.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var seconds))
        {
            return false;
        }

        // The range DateTimeOffset can hold, so a hostile number cannot throw.
        if (seconds is < -62135596800L or > 253402300799L)
        {
            return false;
        }

        value = DateTimeOffset.FromUnixTimeSeconds(seconds);
        return true;
    }

    /// <summary>An optional date: absent or null is fine, anything else must be a time.</summary>
    private static bool TryDate(JsonElement claims, string name, out DateTimeOffset? value)
    {
        value = null;
        if (!claims.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(element.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static TuvimaIdPlanProofCheck Failed(TuvimaIdPlanProofFailure failure) => new(null, failure);
}
