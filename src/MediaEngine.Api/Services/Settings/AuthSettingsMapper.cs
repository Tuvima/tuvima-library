using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Security;
using MediaEngine.Domain.Configuration;
using AuthSettingsDto = MediaEngine.Contracts.Settings.AuthSettingsDto;

namespace MediaEngine.Api.Services.Settings;

/// <summary>Shapes the saved sign-in policy as the answer the Dashboard reads: no secrets, with what is ready and what needs a restart.</summary>
internal static class AuthSettingsMapper
{
    internal static AuthSettingsDto ToDto(AuthSettings auth, NetworkSettings network, bool restartRequired)
    {
        var canonicalOriginReady = AuthenticationReadiness.IsCanonicalOriginReady(network);
        var smtpConfigured = auth.PasswordReset.Mode.Equals("Smtp", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(auth.PasswordReset.SmtpHost)
            && auth.PasswordReset.SmtpPort is > 0 and <= 65535
            && !string.IsNullOrWhiteSpace(auth.PasswordReset.FromAddress);
        var recoveryReady = smtpConfigured && canonicalOriginReady;
        return new AuthSettingsDto
        {
            Mode = auth.Mode,
            PasswordSignInEnabled = auth.PasswordSignInEnabled,
            PasskeySignInEnabled = auth.PasskeySignInEnabled,
            ExternalSignInEnabled = auth.ExternalSignInEnabled,
            TrustedLocalNetworks = auth.TrustedLocalNetworks,
            InvitationLifetimeHours = auth.InvitationLifetimeHours,
            SessionLifetimeHours = auth.SessionLifetimeHours,
            MaximumActiveSessions = auth.MaximumActiveSessions,
            PublicAddress = network.Remote.PublicHostname ?? string.Empty,
            CanonicalOriginReady = canonicalOriginReady,
            PasskeyReady = auth.PasskeySignInEnabled && canonicalOriginReady,
            RecoveryDeliveryReady = recoveryReady,
            RestartRequired = restartRequired,
            PasswordReset = new MediaEngine.Contracts.Settings.PasswordResetDeliveryDto
            {
                Mode = auth.PasswordReset.Mode,
                SmtpHost = auth.PasswordReset.SmtpHost,
                SmtpPort = auth.PasswordReset.SmtpPort,
                FromAddress = auth.PasswordReset.FromAddress,
                Configured = smtpConfigured,
                Ready = recoveryReady,
            },
            ExternalProviders = auth.ExternalProviders.Select(provider =>
            {
                var configured = !string.IsNullOrWhiteSpace(provider.Id)
                    && !string.IsNullOrWhiteSpace(provider.ClientId)
                    && (provider.Kind.Equals(ExternalAuthProviderKinds.OpenIdConnect, StringComparison.OrdinalIgnoreCase)
                        ? Uri.TryCreate(provider.Authority, UriKind.Absolute, out var authority)
                          && authority.Scheme == Uri.UriSchemeHttps
                        : !string.IsNullOrWhiteSpace(provider.ClientSecret)
                          && Uri.TryCreate(provider.Issuer, UriKind.Absolute, out var issuer)
                          && issuer.Scheme == Uri.UriSchemeHttps
                          && Uri.TryCreate(provider.AuthorizationEndpoint, UriKind.Absolute, out var authorization)
                          && authorization.Scheme == Uri.UriSchemeHttps
                          && Uri.TryCreate(provider.TokenEndpoint, UriKind.Absolute, out var token)
                          && token.Scheme == Uri.UriSchemeHttps
                          && Uri.TryCreate(provider.UserInformationEndpoint, UriKind.Absolute, out var userInfo)
                          && userInfo.Scheme == Uri.UriSchemeHttps);
                return new MediaEngine.Contracts.Settings.ExternalAuthProviderDto
                {
                    Id = provider.Id,
                    Kind = provider.Kind,
                    Enabled = provider.Enabled,
                    DisplayName = provider.DisplayName,
                    Issuer = provider.Issuer,
                    Authority = provider.Authority,
                    ClientId = provider.ClientId,
                    Scopes = provider.Scopes,
                    UsePkce = provider.UsePkce,
                    AuthorizationEndpoint = provider.AuthorizationEndpoint,
                    TokenEndpoint = provider.TokenEndpoint,
                    UserInformationEndpoint = provider.UserInformationEndpoint,
                    IdClaim = provider.IdClaim,
                    NameClaim = provider.NameClaim,
                    EmailClaim = provider.EmailClaim,
                    CallbackPath = $"/signin-tuvima-{provider.Id}",
                    Configured = configured,
                    Ready = AuthenticationReadiness.IsExternalSignInEnabled(auth)
                        && provider.Enabled && configured && canonicalOriginReady,
                    RestartRequired = restartRequired,
                };
            }).ToList(),
        };
    }
}
