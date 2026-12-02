using MediaEngine.Domain.Authorization;

namespace MediaEngine.Application.Security;

internal static class AuthorityValidity
{
    public static AuthorizationDecision? Validate(RequestAuthority authority)
    {
        if (!authority.IsAuthenticated)
        {
            return AuthorizationDecision.Deny(AuthorizationDenialReason.Unauthenticated);
        }

        return authority.PrincipalKind switch
        {
            PrincipalKind.Human when authority.HasHumanContext &&
                authority.AccountEnabled && authority.ActiveProfileInUserHousehold => null,
            PrincipalKind.DelegatedUserClient when authority.HasHumanContext &&
                authority.HasApplicationContext && authority.AccountEnabled &&
                authority.ActiveProfileInUserHousehold && authority.ApplicationEnabled => null,
            PrincipalKind.ServiceApplication when authority.HasApplicationContext &&
                authority.ApplicationEnabled => null,
            PrincipalKind.Human or PrincipalKind.DelegatedUserClient or PrincipalKind.ServiceApplication =>
                AuthorizationDecision.Deny(AuthorizationDenialReason.DisabledPrincipal),
            _ => AuthorizationDecision.Deny(AuthorizationDenialReason.WrongPrincipalKind),
        };
    }

    public static AuthorizationDecision? ValidateHuman(RequestAuthority authority)
    {
        var invalid = Validate(authority);
        if (invalid is not null)
        {
            return invalid;
        }

        return authority.PrincipalKind is PrincipalKind.Human or PrincipalKind.DelegatedUserClient
            ? null
            : AuthorizationDecision.Deny(AuthorizationDenialReason.MissingHumanContext);
    }
}
