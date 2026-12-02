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
}
