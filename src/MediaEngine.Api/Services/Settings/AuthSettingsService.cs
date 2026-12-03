using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Security;
using MediaEngine.Application.Settings;
using MediaEngine.Domain.Contracts;
using AuthSettingsDto = MediaEngine.Contracts.Settings.AuthSettingsDto;
using UpdateAuthSettingsRequest = MediaEngine.Contracts.Settings.UpdateAuthSettingsRequest;
using UpdateExternalAuthProviderRequest = MediaEngine.Contracts.Settings.UpdateExternalAuthProviderRequest;

namespace MediaEngine.Api.Services.Settings;

/// <summary>
/// The sign-in policy (Settings > Security): who may sign in and how, and the linked sign-in providers. Every change is checked against
/// "an administrator can still sign in", and the policy and its secrets are written together under one gate.
/// </summary>
internal sealed class AuthSettingsService(
    IConfigurationLoader configLoader,
    IUsableAdministratorService usableAdministrators,
    AuthenticationProviderConfigurationService providerConfiguration,
    AuthenticationPolicyMutationGate mutationGate,
    SecureAccountGate secureAccount)
{
    /// <summary>The saved policy, without secrets.</summary>
    public AuthSettingsDto Get() =>
        AuthSettingsMapper.ToDto(providerConfiguration.LoadWithSecrets(), configLoader.LoadNetwork(), restartRequired: false);

    public async Task<SettingsOutcome<AuthSettingsDto>> UpdatePolicyAsync(UpdateAuthSettingsRequest request, CancellationToken ct)
    {
        using var mutation = await mutationGate.EnterAsync(ct).ConfigureAwait(false);
        if (request.Mode is not ("Local" or "Optional" or "Required"))
        {
            return SettingsOutcome.BadRequest("Authentication mode is invalid.");
        }

        if (request.InvitationLifetimeHours is < 1 or > 720)
        {
            return SettingsOutcome.BadRequest("Invitation lifetime must be between 1 and 720 hours.");
        }

        if (request.SessionLifetimeHours is < 1 or > 8760)
        {
            return SettingsOutcome.BadRequest("Session lifetime must be between 1 and 8760 hours.");
        }

        if (request.MaximumActiveSessions is < 1 or > 100)
        {
            return SettingsOutcome.BadRequest("Maximum active sessions must be between 1 and 100.");
        }

        if (request.TrustedLocalNetworks.Count > 32 || request.TrustedLocalNetworks.Any(value =>
                !System.Net.IPNetwork.TryParse(value, out _)))
        {
            return SettingsOutcome.BadRequest("Trusted local networks must contain at most 32 valid CIDR ranges.");
        }

        if (!request.PasswordSignInEnabled && !request.PasskeySignInEnabled &&
            !request.ExternalSignInEnabled)
        {
            return SettingsOutcome.BadRequest("At least one account sign-in method must remain enabled.");
        }

        var core = configLoader.LoadCore();
        var auth = core.Auth;
        // Turning on linked sign-in lets others in, so it waits until the account has a password or passkey.
        if (request.ExternalSignInEnabled && !auth.ExternalSignInEnabled
            && await secureAccount.IsLockedAsync(ct).ConfigureAwait(false))
        {
            return SettingsOutcome.SecureAccountFirst();
        }

        auth.Mode = request.Mode;
        auth.PasswordSignInEnabled = request.PasswordSignInEnabled;
        auth.PasskeySignInEnabled = request.PasskeySignInEnabled;
        auth.ExternalSignInEnabled = request.ExternalSignInEnabled;
        auth.TrustedLocalNetworks = request.TrustedLocalNetworks
            .Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        auth.InvitationLifetimeHours = request.InvitationLifetimeHours;
        auth.SessionLifetimeHours = request.SessionLifetimeHours;
        auth.MaximumActiveSessions = request.MaximumActiveSessions;
        var prospective = providerConfiguration.LoadWithSecrets();
        prospective.Mode = auth.Mode;
        prospective.PasswordSignInEnabled = auth.PasswordSignInEnabled;
        prospective.PasskeySignInEnabled = auth.PasskeySignInEnabled;
        prospective.ExternalSignInEnabled = auth.ExternalSignInEnabled;
        prospective.TrustedLocalNetworks = auth.TrustedLocalNetworks;
        prospective.InvitationLifetimeHours = auth.InvitationLifetimeHours;
        prospective.SessionLifetimeHours = auth.SessionLifetimeHours;
        prospective.MaximumActiveSessions = auth.MaximumActiveSessions;
        if (!await usableAdministrators.HasUsableAdministratorSignInAsync(prospective, ct).ConfigureAwait(false))
        {
            return SettingsOutcome.Conflict("The policy must leave at least one enabled administrator with a usable sign-in method.");
        }

        configLoader.SaveCore(core);
        return AuthSettingsMapper.ToDto(prospective, configLoader.LoadNetwork(), restartRequired: true);
    }

    public async Task<SettingsOutcome<AuthSettingsDto>> UpdateExternalProviderAsync(
        string providerId, UpdateExternalAuthProviderRequest request, CancellationToken ct)
    {
        var error = ExternalAuthProviderRules.Validate(providerId, request);
        if (error is not null)
        {
            return SettingsOutcome.BadRequest(error);
        }

        if (request.Enabled && await secureAccount.IsLockedAsync(ct).ConfigureAwait(false))
        {
            return SettingsOutcome.SecureAccountFirst();
        }

        using var mutation = await mutationGate.EnterAsync(ct).ConfigureAwait(false);
        var core = configLoader.LoadCore();
        var authWithSecrets = providerConfiguration.LoadWithSecrets();
        var provider = ExternalAuthProviderRules.ToSettings(providerId, request);
        var previous = authWithSecrets.ExternalProviders.FirstOrDefault(candidate =>
            candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        provider.ClientSecret = request.ClearClientSecret
            ? string.Empty
            : request.ClientSecret?.Trim() ?? previous?.ClientSecret ?? string.Empty;
        authWithSecrets.ExternalProviders.RemoveAll(candidate =>
            candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        authWithSecrets.ExternalProviders.Add(provider);
        if (!await usableAdministrators.HasUsableAdministratorSignInAsync(authWithSecrets, ct).ConfigureAwait(false))
        {
            return SettingsOutcome.Conflict("The provider change would remove the last usable administrator sign-in method.");
        }

        core.Auth.ExternalProviders.RemoveAll(candidate =>
            candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        core.Auth.ExternalProviders.Add(provider);
        configLoader.SaveCore(core);
        await providerConfiguration.UpdateSecretAsync(
            providerId, request.ClientSecret, request.ClearClientSecret, ct).ConfigureAwait(false);
        return AuthSettingsMapper.ToDto(providerConfiguration.LoadWithSecrets(), configLoader.LoadNetwork(), restartRequired: true);
    }

    public async Task<SettingsOutcome<SettingsDone>> RemoveExternalProviderAsync(string providerId, CancellationToken ct)
    {
        using var mutation = await mutationGate.EnterAsync(ct).ConfigureAwait(false);
        var core = configLoader.LoadCore();
        var authWithSecrets = providerConfiguration.LoadWithSecrets();
        var removed = authWithSecrets.ExternalProviders.RemoveAll(candidate =>
            candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return SettingsOutcome.NotFound("Authentication provider not found.");
        }

        if (!await usableAdministrators.HasUsableAdministratorSignInAsync(authWithSecrets, ct).ConfigureAwait(false))
        {
            return SettingsOutcome.Conflict("The provider change would remove the last usable administrator sign-in method.");
        }

        core.Auth.ExternalProviders.RemoveAll(candidate =>
            candidate.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
        configLoader.SaveCore(core);
        await providerConfiguration.RemoveSecretAsync(providerId, ct).ConfigureAwait(false);
        return new SettingsDone();
    }
}
