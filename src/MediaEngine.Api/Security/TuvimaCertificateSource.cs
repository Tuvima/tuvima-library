using System.Text.Json;
using MediaEngine.Application.Networking;
using MediaEngine.Application.TuvimaId;

namespace MediaEngine.Api.Security;

/// <summary>
/// Tuvima ID orders the server's certificate (contract section 8, away connection spec C1): Library sends only a signing request, the private
/// key never leaves home, and Library carries no certificate-ordering code of its own. The order is placed only after the server is linked and
/// the owner has opened the door, because the address becomes public in certificate logs when the certificate is issued.
/// </summary>
public sealed class TuvimaCertificateSource(
    ITuvimaIdServerClient client,
    ITuvimaAddressService address,
    TuvimaIdConfigurationProvider configuration) : ICertificateSource
{
    public const string PlanLapsedReason = "Your Tuvima plan has ended, so a new certificate cannot be ordered. Renewing the plan brings back the same address.";

    public bool IsAvailable => configuration.Current.IsEnabled;

    public async Task<string?> GetAssignedHostnameAsync(CancellationToken ct)
    {
        if (address.Known?.Hostname is { Length: > 0 } known)
        {
            return known;
        }

        var read = await address.GetAsync(ct).ConfigureAwait(false);
        return read.Address?.Hostname;
    }

    public async Task<CertificateOrderResult> OrderAsync(string hostname, string signingRequestPem, CancellationToken ct) =>
        Read(await client.PostAsync("me/certificate", new { csr = signingRequestPem }, ct).ConfigureAwait(false));

    public async Task<CertificateOrderResult> GetOrderAsync(string hostname, CancellationToken ct) =>
        Read(await client.GetAsync("me/certificate", ct).ConfigureAwait(false));

    public static CertificateOrderResult Read(TuvimaIdCallResult call)
    {
        if (call.Outcome != TuvimaIdCallOutcome.Completed)
        {
            return call.Outcome switch
            {
                TuvimaIdCallOutcome.ComingSoon => Failed(UnavailableCertificateSource.Reason, null),
                TuvimaIdCallOutcome.NotLinked or TuvimaIdCallOutcome.NeedsLinkAgain or TuvimaIdCallOutcome.UnlinkedByTuvimaId =>
                    Failed("Link this server to your Tuvima ID first.", null),
                _ => Failed("Tuvima's certificate service is not answering. Home use is unaffected.", TimeSpan.FromHours(1)),
            };
        }

        if (call.StatusCode is 402 || call.ErrorCode is "plan_required")
        {
            return Failed(PlanLapsedReason, null);
        }

        if (!call.Succeeded)
        {
            return Failed(
                TuvimaJson.String(call.Body, "reason") ?? "Tuvima's certificate service refused the order.",
                call.StatusCode >= 500 ? TimeSpan.FromHours(1) : null);
        }

        try
        {
            using var document = JsonDocument.Parse(call.Body ?? string.Empty);
            var root = document.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var retry = root.TryGetProperty("retryAfter", out var after) && after.ValueKind == JsonValueKind.Number && after.TryGetInt32(out var seconds) && seconds > 0
                ? TimeSpan.FromSeconds(seconds)
                : (TimeSpan?)null;
            DateTimeOffset? notAfter = Text("notAfter") is { } text && DateTimeOffset.TryParse(text, null, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
            return Text("status")?.ToLowerInvariant() switch
            {
                "ready" when Text("chain") is { Length: > 0 } chain => new CertificateOrderResult(CertificateOrderState.Ready, chain, notAfter, retry),
                "pending" => new CertificateOrderResult(CertificateOrderState.Pending, RetryAfter: retry ?? TimeSpan.FromMinutes(1)),
                "failed" => Failed(Text("reason") ?? "The certificate could not be ordered.", retry),
                _ => Failed("Tuvima's certificate service sent an answer that cannot be used.", TimeSpan.FromHours(1)),
            };
        }
        catch (JsonException)
        {
            return Failed("Tuvima's certificate service sent an answer that cannot be used.", TimeSpan.FromHours(1));
        }
    }

    private static CertificateOrderResult Failed(string reason, TimeSpan? retry) =>
        new(CertificateOrderState.Failed, RetryAfter: retry, Reason: reason);
}
