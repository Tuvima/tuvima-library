using System.Text.Json.Serialization;

namespace MediaEngine.Domain.Configuration;

/// <summary>
/// Where this Library finds Tuvima ID (spec tuvima-id-sign-in), loaded from <c>config/tuvima-id.json</c>. The issuer address is empty
/// until Tuvima ID is ready, which keeps the feature switched off ("Coming soon") and makes the Engine send nothing to Tuvima.
/// </summary>
public sealed class TuvimaIdConfiguration
{
    /// <summary>The Tuvima ID issuer address, exactly as Tuvima ID publishes it (it ends with a slash). Empty means the feature is off.</summary>
    [JsonPropertyName("issuer_url")]
    public string IssuerUrl { get; set; } = string.Empty;

    /// <summary>The client id Library is registered under on Tuvima ID (the "app" client id, not a server's own id).</summary>
    [JsonPropertyName("client_id")]
    public string ClientId { get; set; } = "tuvima-library";

    /// <summary>Whether sign-in screens on Tuvima ID may say "Owner: name" for this server's owner (contract 3.2, <c>showOwnerName</c>).</summary>
    [JsonPropertyName("show_owner_name")]
    public bool ShowOwnerName { get; set; } = true;

    /// <summary>
    /// Tuvima Social's public address, with a trailing slash (contract 14.1; the local run is <c>http://localhost:5230/</c>). Empty means chat is off:
    /// the Engine sends nothing to Tuvima Social and Watch Together shows no chat.
    /// </summary>
    [JsonPropertyName("social_url")]
    public string SocialUrl { get; set; } = string.Empty;

    /// <summary>
    /// The issuer as an absolute address with one trailing slash, or null when none is set or the one set is not usable
    /// (it must be https, or http to this computer only).
    /// </summary>
    public Uri? IssuerOrNull() => UsableAddress(IssuerUrl);

    /// <summary>The Tuvima Social address as an absolute address with one trailing slash, or null when none is set or the one set is not usable (https, or http to this computer only).</summary>
    public Uri? SocialOrNull() => UsableAddress(SocialUrl);

    private static Uri? UsableAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)
            || !Uri.TryCreate(address.Trim(), UriKind.Absolute, out var issuer)
            || !string.IsNullOrEmpty(issuer.UserInfo)
            || !string.IsNullOrEmpty(issuer.Query)
            || !string.IsNullOrEmpty(issuer.Fragment))
        {
            return null;
        }

        var allowed = issuer.Scheme == Uri.UriSchemeHttps || (issuer.Scheme == Uri.UriSchemeHttp && issuer.IsLoopback);
        if (!allowed)
        {
            return null;
        }

        var text = issuer.AbsoluteUri;
        return new Uri(text.EndsWith('/') ? text : text + "/", UriKind.Absolute);
    }

    /// <summary>True when an issuer is set and usable and a client id is set: only then may anything be sent to Tuvima.</summary>
    public bool IsEnabled => IssuerOrNull() is not null && !string.IsNullOrWhiteSpace(ClientId);
}
