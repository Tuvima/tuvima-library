using System.Text.Json;
using MediaEngine.Application.TuvimaId;

namespace MediaEngine.Application.Networking;

/// <summary>What Tuvima ID says about the server's address (contract section 8, <c>GET api/servers/me/address</c>).</summary>
public sealed record TuvimaAddress(
    string? Hostname,
    string? PublicUrl,
    string Mode,
    DateTimeOffset? CheckedAt,
    string? CertificateStatus,
    DateTimeOffset? CertificateNotAfter)
{
    public const string ModeDirect = "direct";
    public const string ModeIntroductions = "introductions";
    public const string ModeOff = "off";

    public bool IsDirect => string.Equals(Mode, ModeDirect, StringComparison.OrdinalIgnoreCase);
}

public enum TuvimaAddressOutcome
{
    Ok,
    NotConfigured,
    NotLinked,
    PlanRequired,

    /// <summary>Tuvima ID could not be reached or sent an answer that cannot be used. Home use is unaffected.</summary>
    Offline,
}

public sealed record TuvimaAddressResult(TuvimaAddressOutcome Outcome, TuvimaAddress? Address = null, string? Reason = null)
{
    public bool Succeeded => Outcome == TuvimaAddressOutcome.Ok;
}

public sealed class TuvimaAddressService(ITuvimaIdServerClient client) : ITuvimaAddressService
{
    private volatile TuvimaAddress? _known;

    public TuvimaAddress? Known => _known;

    public async Task<TuvimaAddressResult> GetAsync(CancellationToken ct)
    {
        var call = await client.GetAsync("me/address", ct).ConfigureAwait(false);
        return Read(call);
    }

    public async Task<TuvimaAddressResult> SetRemoteAccessAsync(bool enabled, int? directPort, CancellationToken ct)
    {
        object body = enabled && directPort is { } port ? new { enabled, directPort = port } : new { enabled };
        var call = await client.PutAsync("me/remote-access", body, ct).ConfigureAwait(false);
        if (!enabled)
        {
            _known = null;
        }

        return call.Succeeded ? new TuvimaAddressResult(TuvimaAddressOutcome.Ok, _known) : Map(call);
    }

    public async Task<(string? Token, TuvimaAddressResult Result)> RequestProbeTokenAsync(CancellationToken ct)
    {
        var call = await client.PostAsync("me/probe", new { }, ct).ConfigureAwait(false);
        if (!call.Succeeded)
        {
            return (null, Map(call));
        }

        var token = TuvimaIdJson.String(call.Body, "token");
        return string.IsNullOrWhiteSpace(token)
            ? (null, new TuvimaAddressResult(TuvimaAddressOutcome.Offline, Reason: "Tuvima's address service sent an answer that cannot be used."))
            : (token, new TuvimaAddressResult(TuvimaAddressOutcome.Ok));
    }

    private TuvimaAddressResult Read(TuvimaIdCallResult call)
    {
        if (!call.Succeeded)
        {
            return Map(call);
        }

        try
        {
            using var document = JsonDocument.Parse(call.Body ?? string.Empty);
            var root = document.RootElement;
            string? Text(JsonElement element, string name) =>
                element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            DateTimeOffset? Time(JsonElement element, string name) =>
                Text(element, name) is { } text && DateTimeOffset.TryParse(text, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;

            var certificate = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("certificate", out var cert) ? cert : default;
            var address = new TuvimaAddress(
                Text(root, "hostname"),
                Text(root, "publicUrl"),
                Text(root, "mode") ?? TuvimaAddress.ModeOff,
                Time(root, "checkedAt"),
                Text(certificate, "status"),
                Time(certificate, "notAfter"));
            _known = address;
            return new TuvimaAddressResult(TuvimaAddressOutcome.Ok, address);
        }
        catch (JsonException)
        {
            return new TuvimaAddressResult(TuvimaAddressOutcome.Offline, Reason: "Tuvima's address service sent an answer that cannot be used.");
        }
    }

    private static TuvimaAddressResult Map(TuvimaIdCallResult call) => call.Outcome switch
    {
        TuvimaIdCallOutcome.ComingSoon => new TuvimaAddressResult(TuvimaAddressOutcome.NotConfigured),
        TuvimaIdCallOutcome.NotLinked or TuvimaIdCallOutcome.NeedsLinkAgain or TuvimaIdCallOutcome.UnlinkedByTuvimaId => new TuvimaAddressResult(TuvimaAddressOutcome.NotLinked),
        TuvimaIdCallOutcome.Completed when call.StatusCode == 402 || call.ErrorCode is "plan_required" or "connect_not_in_plan" =>
            new TuvimaAddressResult(TuvimaAddressOutcome.PlanRequired),
        _ => new TuvimaAddressResult(TuvimaAddressOutcome.Offline),
    };
}
