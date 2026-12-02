using MediaEngine.Domain.Authorization;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Api.Services.View;

/// <summary>
/// The checks every View action runs before it reads or changes anything: who the caller is, which scope they asked for, and which
/// kinds of item (Photos, Personal videos, Documents) their profile may use. They moved here unchanged from the View connection point
/// so the services and the remaining route files share one copy; the order the actions call them in is part of their behaviour.
/// </summary>
internal static class ViewAccessChecks
{
    internal static Guid? PreferenceScopeProfileId(ViewScopeKind kind, Guid? profileId) =>
        kind == ViewScopeKind.Profile ? profileId : null;

    internal static bool IsDocumentView(ViewGallery gallery) =>
        gallery.Kind == ViewGalleryKind.Smart && ViewSmartGalleryRules.IsDocumentView(gallery.SmartRuleJson);

    /// <summary>A profile with no saved policy gets the default: Documents on, except for child profiles.</summary>
    internal static async Task<bool> MayUseDocumentsAsync(
        RequestAuthority authority, IViewProfileRepository preferences, CancellationToken ct) =>
        authority.ActiveProfileId is not { } profileId
        || (await preferences.GetPolicyAsync(profileId, ct)).DocumentsEnabled;

    /// <summary>The View kinds (photos, personal_videos, documents) the signed-in profile may not use.</summary>
    internal static async Task<IReadOnlyList<string>> BlockedKindsAsync(
        RequestAuthority authority, IViewProfileRepository preferences, CancellationToken ct) =>
        authority.ActiveProfileId is not { } profileId
            ? []
            : (await preferences.GetPolicyAsync(profileId, ct)).BlockedContentKinds;

    /// <summary>
    /// True for a Documents item the profile may not use. Gated by the item's View kind, so a picture of paper kept in a
    /// Documents folder is hidden from a profile without Documents. Callers answer "not found", like for Photos and
    /// Personal videos, so a profile without Documents never learns that an item exists.
    /// </summary>
    internal static async Task<bool> DocumentsBlockedAsync(Guid id, ILocalAssetRepository assets,
        IViewRequestProfileContext identity, IViewProfileRepository preferences, CancellationToken ct) =>
        string.Equals(assets.GetContentKind(id), ViewContentKinds.Documents, StringComparison.Ordinal)
        && !await MayUseDocumentsAsync(await identity.ResolveAuthorityAsync(ct), preferences, ct);

    /// <summary>
    /// True for a Photos or Personal videos item the profile may not use. The answer for it is "not found": a profile
    /// without a kind never learns that an item of that kind exists.
    /// </summary>
    internal static async Task<bool> OtherKindBlockedAsync(Guid id, ILocalAssetRepository assets,
        IViewRequestProfileContext identity, IViewProfileRepository preferences, CancellationToken ct) =>
        assets.GetContentKind(id) is { } kind
        && kind is ViewContentKinds.Photos or ViewContentKinds.PersonalVideos
        && (await BlockedKindsAsync(await identity.ResolveAuthorityAsync(ct), preferences, ct)).Contains(kind);

    /// <summary>
    /// A profile that may not use Documents never gets document files back from a search or listing. Asking only for
    /// documents is refused (null); asking for everything is narrowed to the other kinds.
    /// </summary>
    internal static async Task<string[]?> KindsWithoutBlockedDocumentsAsync(
        RequestAuthority authority, string[]? kinds, IViewProfileRepository preferences, CancellationToken ct)
    {
        if (await MayUseDocumentsAsync(authority, preferences, ct))
        {
            return kinds;
        }

        var requested = kinds?.Where(value => !string.IsNullOrWhiteSpace(value)).ToArray() ?? [];
        if (requested.Length == 0)
        {
            return [LocalAssetMediaKinds.Image, LocalAssetMediaKinds.Video, LocalAssetMediaKinds.Audio, LocalAssetMediaKinds.Other];
        }

        var remaining = requested.Where(value => !string.Equals(value.Trim(), LocalAssetMediaKinds.Document, StringComparison.OrdinalIgnoreCase)).ToArray();
        return remaining.Length == 0 ? null : remaining;
    }

    internal static async Task<ViewAccessDecision> AuthorizeItemAsync(Guid id,
        ViewResourceKind kind, ViewResourceAction action, string? scope, Guid? scopeProfileId,
        IViewRequestProfileContext identity, IViewProfileRepository preferences,
        IViewResourceAuthorizationService authorization, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (!authority.IsAuthenticated)
        {
            return ViewAccessDecision.Unauthenticated();
        }

        var preferenceAccess = await AuthorizeDefaultScopePreferenceAsync(
            authority, scope, authorization, ct);
        if (preferenceAccess is not null)
        {
            return preferenceAccess;
        }

        var selected = authority.ActiveProfileId is { } profileId
            ? await GetScopeAsync(profileId, scope, scopeProfileId, preferences, ct)
            : ParseScope(scope, scopeProfileId);
        return await authorization.AuthorizeAsync(authority, new ViewResourceRequest(
            selected, kind, id, action, string.IsNullOrWhiteSpace(scope)), ct);
    }

    internal static async Task<ViewAccessDecision> GalleryAccessAsync(Guid id, ViewResourceAction action,
        IViewRequestProfileContext identity, IViewResourceAuthorizationService authorization, CancellationToken ct) =>
        await authorization.AuthorizeAsync(await identity.ResolveAuthorityAsync(ct),
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Gallery, id, action), ct);

    /// <summary>
    /// A person's own item, or (for a document only) a Shared Library document in their household that they may edit
    /// because they may use Documents and open Shared. Anything else answers as before: not theirs, so not found.
    /// </summary>
    internal static async Task<ViewAccessDecision> AuthorizeDocumentEditAsync(Guid id,
        IViewRequestProfileContext identity, IViewProfileRepository preferences,
        IViewResourceAuthorizationService authorization, ILocalAssetRepository assets, CancellationToken ct)
    {
        var owned = await AuthorizeOwnedItemAsync(id, identity, authorization, ct);
        if (owned.IsAllowed || owned.Outcome == ViewAccessOutcome.Unauthenticated)
        {
            return owned;
        }

        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId
            || assets.Find(id, ct) is not { MediaKind: LocalAssetMediaKinds.Document })
        {
            return owned;
        }

        var shared = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Shared, ViewResourceKind.Asset, id), ct);
        if (!shared.IsAllowed || shared.Scope is not { Kind: ViewScopeKind.Shared })
        {
            return owned;
        }

        return ViewSharedDocumentAccess.CanEdit(await preferences.GetPolicyAsync(profileId, ct))
            ? shared
            : ViewAccessDecision.Forbidden();
    }

    internal static async Task<ViewAccessDecision> AuthorizeOwnedItemAsync(Guid id,
        IViewRequestProfileContext identity, IViewResourceAuthorizationService authorization, CancellationToken ct) =>
        await authorization.AuthorizeAsync(await identity.ResolveAuthorityAsync(ct),
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Asset, id,
                ViewResourceAction.Manage), ct);

    internal static async Task<ViewAccessDecision?> AuthorizeDefaultScopePreferenceAsync(
        RequestAuthority authority,
        string? scope,
        IViewResourceAuthorizationService authorization,
        CancellationToken ct)
    {
        if (authority.ActiveProfileId is null || !string.IsNullOrWhiteSpace(scope))
        {
            return null;
        }

        var decision = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Preference, null), ct);
        return decision.IsAllowed ? null : decision;
    }

    internal static async Task<ViewScopeRequest> GetScopeAsync(Guid profileId, string? scope,
        Guid? scopeProfileId, IViewProfileRepository repository, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(scope))
        {
            return ParseScope(scope, scopeProfileId);
        }

        var saved = await repository.GetPreferencesAsync(profileId, ct);
        return saved.LastScopeKind.HasValue
            ? new ViewScopeRequest(saved.LastScopeKind.Value, saved.LastScopeProfileId)
            : ViewScopeRequest.Shared;
    }

    internal static ViewScopeRequest ParseScope(string? value, Guid? profileId) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "mine" => ViewScopeRequest.Mine,
            "shared" => ViewScopeRequest.Shared,
            "profile" when profileId.HasValue => ViewScopeRequest.ForProfile(profileId.Value),
            "othershared" when profileId.HasValue => ViewScopeRequest.ForOtherShared(profileId.Value),
            _ => throw new ArgumentException("Scope must be mine, shared, profile or othershared with scopeProfileId."),
        };

    internal static LocalAssetLifecycleFilter ParseLifecycle(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "active" => LocalAssetLifecycleFilter.Active,
            "archived" => LocalAssetLifecycleFilter.Archived,
            "trashed" => LocalAssetLifecycleFilter.Trashed,
            "all" => LocalAssetLifecycleFilter.All,
            _ => throw new ArgumentException("Lifecycle must be active, archived, trashed, or all."),
        };

    /// <summary>
    /// True when the item's View kind is one the profile may not use. An item with no kind yet counts as Documents when
    /// it is a document.
    /// </summary>
    internal static bool IsBlockedKind(ILocalAssetRepository assets, Guid itemId, IReadOnlyCollection<string> blockedKinds) =>
        blockedKinds.Count > 0
        && (assets.GetContentKind(itemId) is { } kind
            ? blockedKinds.Contains(kind)
            : blockedKinds.Contains(ViewContentKinds.Documents) && assets.IsDocument(itemId));
}
