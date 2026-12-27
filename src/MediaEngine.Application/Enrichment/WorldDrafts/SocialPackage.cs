using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediaEngine.Contracts.Details;
using Microsoft.Extensions.Configuration;

namespace MediaEngine.Application.Enrichment.WorldDrafts;

internal sealed record SocialEvidence(string Reference, string Section, string Revision, string Rights, DateTimeOffset Expires);
internal sealed record SocialRemoval(Guid Id, long Revision);
internal sealed record SocialEntry(Guid Id, long Revision, string Target, string Work, string Continuity,
    string Period, string Subject, string Person, string Edition, string Anchor, string Language,
    string[] EquivalentEditions, string Kind, string Value, string Spoiler, string? Credit, bool Assisted,
    DateTimeOffset At, SocialEvidence[] Evidence)
{
    internal string Citation => WorldReview.Publisher + " · " + string.Join(" · ", Evidence.Select(e =>
        $"{e.Reference}, {e.Section} ({e.Revision}, {e.Rights}, {e.Expires:yyyy-MM-dd})"));
    internal string Description => $"{Work} · {Continuity} · {Period} · {Edition} · {Language} · {Anchor} · {Subject} · {Person} · {Kind} · {Value} · {Spoiler} · {Credit} · {Citation} · {Target} · r{Revision} · {Id}";
    public bool Current(DateTimeOffset now) => Evidence.All(x => x.Expires > now);
}

internal sealed record SocialPackage(int Schema, string Publisher, string KeyId, string World, long Revision,
    SocialEntry[] Entries, SocialRemoval[] Removals)
{
    private sealed record Envelope(string Algorithm, string KeyId, string Payload, int Size, string Digest, byte[] Signature);
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 10
    };

    // Only the Engine operator can pin a public key. A file never supplies its own trust root.
    internal static string? Pin(IConfiguration? config, string id) =>
        config?.GetSection("WorldImports:PublicKeys").GetChildren().FirstOrDefault(k => k.Key == id)?.Value;

    internal static SocialPackage? Verify(byte[] file, IConfiguration? config, DateTimeOffset now,
        out string digest, out string error)
    {
        digest = "";
        error = "Invalid";
        if (file.Length is 0 or > 8_100_000)
        {
            return null;
        }
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(file, Strict);
            if (envelope is not { Algorithm: "ES256", Size: > 0 and <= 4_000_000, Signature.Length: 64 } ||
                !Text(envelope.KeyId))
            {
                return null;
            }
            var data = Encoding.UTF8.GetBytes(envelope.Payload);
            digest = Convert.ToHexString(SHA256.HashData(data));
            if (data.Length != envelope.Size || digest != envelope.Digest)
            {
                return null;
            }
            if (Pin(config, envelope.KeyId) is not { } pin)
            {
                error = "Unknown";
                return null;
            }
            using var key = ECDsa.Create();
            var spki = Convert.FromBase64String(pin);
            key.ImportSubjectPublicKeyInfo(spki, out var read);
            if (read != spki.Length || key.ExportParameters(false).Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value ||
                !key.VerifyData(data, envelope.Signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return null;
            }

            var package = JsonSerializer.Deserialize<SocialPackage>(data, Strict);
            return package is { Publisher: WorldReview.Publisher, Schema: 1, Revision: > 0 } &&
                package.KeyId == envelope.KeyId && package.Valid(now) ? package : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static bool Text(string? s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 512 &&
        !s.Any(char.IsControl) && !s.Contains("data:", StringComparison.OrdinalIgnoreCase);

    private bool Valid(DateTimeOffset now)
    {
        if (!Text(World) || Entries.Length + Removals.Length is 0 or > 10000)
        {
            return false;
        }
        HashSet<Guid> ids = [];
        bool Unique(Guid id, long revision) => id != Guid.Empty && revision > 0 && revision <= Revision && ids.Add(id);
        return Removals.All(r => r != null && Unique(r.Id, r.Revision)) &&
            Entries.All(e => e != null && Unique(e.Id, e.Revision) &&
                new[] { e.Target, e.Work, e.Continuity, e.Period, e.Subject, e.Language, e.Value }.All(Text) &&
                (e.Edition == "" || Text(e.Edition)) && (e.Anchor == "" || Text(e.Anchor)) &&
                (e.Person == "" || Text(e.Person)) && e.At != default &&
                e.EquivalentEditions.Length <= 100 && e.EquivalentEditions.All(Text) &&
                (e.Credit == null || e.Kind == "bookmark" && Text(e.Credit)) &&
                e.Spoiler is "opening" or "chapter" or "ending" &&
                e.Evidence.Length is > 0 and <= 100 && e.Evidence.All(x => x != null && Text(x.Reference) &&
                    Text(x.Revision) && Text(x.Rights) && Text(x.Section)) && e.Current(now) &&
                (e.Kind switch
                {
                    "bookmark" => Text(e.Edition) && Text(e.Anchor) && e.Value.Length <= 180,
                    "crew" => Text(e.Person) && e.Value == "member",
                    "role" => Text(e.Person),
                    _ => false
                }));
    }
}
