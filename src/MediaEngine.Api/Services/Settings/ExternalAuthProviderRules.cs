using MediaEngine.Api.Services.Security;
using MediaEngine.Domain.Configuration;
using UpdateExternalAuthProviderRequest = MediaEngine.Contracts.Settings.UpdateExternalAuthProviderRequest;

namespace MediaEngine.Api.Services.Settings;

/// <summary>What a linked sign-in provider has to look like before it is saved, and how a saved request becomes the stored provider.</summary>
internal static class ExternalAuthProviderRules
{
    internal static string? Validate(string providerId, UpdateExternalAuthProviderRequest request)
    {
        if (string.IsNullOrWhiteSpace(providerId) || providerId.Length > 64 ||
            providerId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            return "Provider id must contain only letters, numbers, hyphens, and underscores.";
        }

        if (request.Kind is not (ExternalAuthProviderKinds.OpenIdConnect or ExternalAuthProviderKinds.OAuth))
        {
            return "Provider kind must be oidc or oauth.";
        }

        if (string.IsNullOrWhiteSpace(request.DisplayName) || string.IsNullOrWhiteSpace(request.ClientId))
        {
            return "Provider display name and client id are required.";
        }

        if (request.ClientSecret is { Length: > 4096 } || request.ClientSecret is not null && string.IsNullOrWhiteSpace(request.ClientSecret))
        {
            return "Client secret is invalid.";
        }

        if (request.ClientSecret is not null && request.ClearClientSecret)
        {
            return "Choose either a replacement client secret or clear the existing secret.";
        }

        if (request.Scopes is null || request.Scopes.Count is 0 or > 20 || request.Scopes.Any(scope => string.IsNullOrWhiteSpace(scope) || scope.Length > 100))
        {
            return "Provider scopes must contain between one and twenty valid values.";
        }

        if (request.Kind == ExternalAuthProviderKinds.OpenIdConnect)
        {
            if (!IsHttps(request.Authority))
            {
                return "OIDC authority must be an absolute HTTPS URL.";
            }

            var tenantError = ExternalIssuerMatcher.GetMicrosoftTenantError(request.Authority);
            if (tenantError is not null)
            {
                return tenantError;
            }

            if (!request.Scopes.Contains("openid", StringComparer.Ordinal))
            {
                return "OIDC providers must request the openid scope.";
            }
        }
        else if (!IsHttps(request.Issuer) || !IsHttps(request.AuthorizationEndpoint) ||
                 !IsHttps(request.TokenEndpoint) || !IsHttps(request.UserInformationEndpoint))
        {
            return "OAuth issuer, authorization, token, and user information endpoints must use HTTPS.";
        }
        return null;
    }

    internal static ExternalAuthProviderSettings ToSettings(
        string providerId,
        UpdateExternalAuthProviderRequest request) => new()
        {
            Id = providerId.Trim(),
            Kind = request.Kind,
            Enabled = request.Enabled,
            DisplayName = request.DisplayName.Trim(),
            Issuer = (request.Issuer ?? string.Empty).Trim(),
            Authority = (request.Authority ?? string.Empty).Trim(),
            ClientId = request.ClientId.Trim(),
            Scopes = request.Scopes.Select(scope => scope.Trim()).Distinct(StringComparer.Ordinal).ToList(),
            UsePkce = request.UsePkce,
            AuthorizationEndpoint = (request.AuthorizationEndpoint ?? string.Empty).Trim(),
            TokenEndpoint = (request.TokenEndpoint ?? string.Empty).Trim(),
            UserInformationEndpoint = (request.UserInformationEndpoint ?? string.Empty).Trim(),
            IdClaim = (request.IdClaim ?? "id").Trim(),
            NameClaim = (request.NameClaim ?? "name").Trim(),
            EmailClaim = (request.EmailClaim ?? "email").Trim(),
        };

    private static bool IsHttps(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;
}
