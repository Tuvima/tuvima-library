using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Configuration;

namespace MediaEngine.Api.Services.Security;

/// <summary>
/// Whether the sign-in settings are ready for what they offer: linked sign-in is on, and the one public address that passkeys and linked
/// providers need is set. Shared by the sign-in actions and the settings that show them, so neither needs the other's connection point.
/// </summary>
internal static class AuthenticationReadiness
{
    internal static bool IsExternalSignInEnabled(AuthSettings policy) =>
        policy.ExternalSignInEnabled && policy.Mode is "Optional" or "Required";

    /// <summary>The one public address (<c>network.remote.public_hostname</c>) is set and valid.</summary>
    internal static bool IsCanonicalOriginReady(NetworkSettings network) => network.HasValidPublicAddress();

    internal static bool IsConfiguredProvider(AuthSettings policy, NetworkSettings network, string providerId, string issuer)
    {
        // Tuvima ID is its own adapter (spec ID-WP2); no configured provider may carry its id, or one could pose as it.
        if (string.Equals(providerId?.Trim(), TuvimaIdSignInRoutes.Provider, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var provider = policy.ExternalProviders.FirstOrDefault(candidate =>
            candidate.Enabled && candidate.Id.Equals(providerId?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (provider is null || string.IsNullOrWhiteSpace(issuer))
        {
            return false;
        }

        var configured = !string.IsNullOrWhiteSpace(provider.ClientId)
            && (provider.Kind.Equals(ExternalAuthProviderKinds.OpenIdConnect, StringComparison.OrdinalIgnoreCase)
                ? IsHttps(provider.Authority) && provider.Scopes.Contains("openid", StringComparer.Ordinal)
                : !string.IsNullOrWhiteSpace(provider.ClientSecret)
                  && IsHttps(provider.Issuer)
                  && IsHttps(provider.AuthorizationEndpoint)
                  && IsHttps(provider.TokenEndpoint)
                  && IsHttps(provider.UserInformationEndpoint));
        if (!configured || !IsCanonicalOriginReady(network))
        {
            return false;
        }

        return ExternalIssuerMatcher.Matches(provider.Issuer, provider.Authority, issuer);
    }

    private static bool IsHttps(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
