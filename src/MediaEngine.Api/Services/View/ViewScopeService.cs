using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;

namespace MediaEngine.Api.Services.View;

/// <summary>
/// Which View scopes a person may open and what they last chose: the scope picker's list (with what each kind of item is allowed) and the
/// remembered scope and density. Each action checks the caller first, then the permission, and provisions the Personal Space only after
/// the permission is confirmed.
/// </summary>
internal sealed class ViewScopeService(
    IViewRequestProfileContext identity,
    IViewProfileRepository preferences,
    IViewScopeResolver resolver,
    IViewResourceAuthorizationService authorization,
    ViewStorageService storage)
{
    public async Task<ViewOutcome<ViewScopeResolutionDto>> ResolveScopesAsync(string? scope, Guid? scopeProfileId, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewOutcome.Unauthenticated();
        }

        if (authority.ActiveProfileId is { } activeProfileId)
        {
            var featureAccess = await authorization.AuthorizePersonalScopeBootstrapAsync(authority, ct);
            if (featureAccess != ViewAccessOutcome.Allowed)
            {
                return ViewOutcome.Denied(featureAccess);
            }

            var policy = await preferences.GetPolicyAsync(activeProfileId, ct);
            if (policy.ViewEnabled)
            {
                await storage.EnsurePersonalSpaceAsync(activeProfileId, ct);
            }
        }
        var requested = authority.ActiveProfileId is { } profileId
            ? await ViewAccessChecks.GetScopeAsync(profileId, scope, scopeProfileId, preferences, ct)
            : ViewAccessChecks.ParseScope(scope, scopeProfileId);
        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(requested, ViewResourceKind.Search, null,
                AllowStaleSelectionFallback: string.IsNullOrWhiteSpace(scope)), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        var result = await resolver.ResolveAsync(authority, requested,
            allowStaleSelectionFallback: string.IsNullOrWhiteSpace(scope), ct);
        if (result is null)
        {
            return ViewOutcome.Missing();
        }

        // The profile's policy is read once for all three kind switches.
        var blocked = await ViewAccessChecks.BlockedKindsAsync(authority, preferences, ct);
        var canViewDocuments = !blocked.Contains(ViewContentKinds.Documents);
        return ViewContractMapper.ToContract(result) with
        {
            // Only a server administrator signed in as a person sees "Other people" in the scope picker.
            CanBrowseOtherPeople = authority.PrincipalKind == PrincipalKind.Human && authority.IsEffectiveAdministrator,
            CanViewDocuments = canViewDocuments,
            CanEditSharedDocuments = authority.ActiveProfileId is { } editorId
                && ViewSharedDocumentAccess.CanEdit(await preferences.GetPolicyAsync(editorId, ct)),
            CanViewPhotos = !blocked.Contains(ViewContentKinds.Photos),
            CanViewPersonalVideos = !blocked.Contains(ViewContentKinds.PersonalVideos),
        };
    }

    public async Task<ViewOutcome<ViewPreferencesDto>> GetPreferencesAsync(CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Preference, null), ct);
        return access.IsAllowed ? ViewContractMapper.ToContract(await preferences.GetPreferencesAsync(profileId, ct))
            : ViewOutcome.Denied(access.Outcome);
    }

    public async Task<ViewOutcome<ViewPreferencesDto>> SavePreferencesAsync(ViewPreferencesRequest request, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        try
        {
            var access = await authorization.AuthorizeAsync(authority,
                new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Preference, null,
                    ViewResourceAction.Manage), ct);
            if (!access.IsAllowed)
            {
                return ViewOutcome.Denied(access.Outcome);
            }

            var resolution = await resolver.ResolveAsync(authority,
                ViewAccessChecks.ParseScope(request.Scope, request.ScopeProfileId), false, ct);
            if (resolution is null)
            {
                return ViewOutcome.Missing();
            }

            // Looking at another household through "Other people" is never remembered as the last scope, so
            // signing in again never reopens (and records) someone else's photos by itself.
            var remembered = resolution.Scope.IsOtherHousehold
                ? await preferences.GetPreferencesAsync(profileId, ct)
                : null;
            var value = remembered is not null
                ? new ViewProfilePreferences(profileId,
                    remembered.LastScopeKind ?? ViewScopeKind.Mine,
                    remembered.LastScopeKind is null ? null : remembered.LastScopeProfileId,
                    request.TimelineDensity, DateTimeOffset.UtcNow, request.ViewerInfoOpen)
                : new ViewProfilePreferences(profileId,
                    resolution.Scope.Kind,
                    ViewAccessChecks.PreferenceScopeProfileId(resolution.Scope.Kind, resolution.Scope.ProfileId),
                    request.TimelineDensity, DateTimeOffset.UtcNow, request.ViewerInfoOpen);
            await preferences.SavePreferencesAsync(value, ct);
            return ViewContractMapper.ToContract(value);
        }
        catch (ArgumentException exception) { return ViewOutcome.BadRequest(exception.Message); }
    }
}
