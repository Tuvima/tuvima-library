using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.View;

/// <summary>
/// Galleries: the list, create, change and delete of a person's own, the items in them and who they are shared with. Every action checks
/// the caller's access to the Gallery first; the item and cover routes leave out whatever the profile may not use (documents included), so a
/// Gallery never tells that profile a document is in it.
/// </summary>
internal sealed class ViewGalleryService(
    IViewRequestProfileContext identity,
    IViewResourceAuthorizationService authorization,
    IViewProfileRepository preferences,
    IViewGalleryRepository repository,
    ILocalAssetRepository assets,
    IViewPersonalSpaceRepository spaces,
    IViewScopeStore scopes)
{
    public async Task<ViewOutcome<ViewGalleryListResponse>> ListAsync(CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Gallery, null), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        // A saved Documents view is a shelf of documents, so a profile that may not use Documents never sees one.
        // Every other Gallery counts only the items that profile may see, and never names a document as its cover.
        var documents = await ViewAccessChecks.MayUseDocumentsAsync(authority, preferences, ct);
        var blocked = await ViewAccessChecks.BlockedKindsAsync(authority, preferences, ct);
        return new ViewGalleryListResponse(
            (await repository.GetOwnedAsync(profileId, documents, ct, blocked)).Where(gallery => documents || !ViewAccessChecks.IsDocumentView(gallery)).Select(gallery => ViewContractMapper.ToContract(gallery, blocked, assets)).ToList(),
            (await repository.GetSharedWithAsync(profileId, documents, ct, blocked)).Where(gallery => documents || !ViewAccessChecks.IsDocumentView(gallery)).Select(gallery => ViewContractMapper.ToContract(gallery, blocked, assets)).ToList());
    }

    public async Task<ViewOutcome<ViewGalleryPreviewDto>> PreviewAsync(ViewGalleryPreviewRequest request, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Gallery, null, ViewResourceAction.Manage), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        var documents = await ViewAccessChecks.MayUseDocumentsAsync(authority, preferences, ct);
        if (!documents && ViewSmartGalleryRules.IsDocumentView(request.SmartRuleJson))
        {
            return ViewRefusals.DocumentsRefused();
        }

        var space = await spaces.GetByOwnerAsync(profileId, ct);
        if (space is null)
        {
            return ViewOutcome.Missing();
        }

        var blocked = await ViewAccessChecks.BlockedKindsAsync(authority, preferences, ct);
        try
        {
            var rule = ViewSmartGalleryRules.Normalize(request.SmartRuleJson);
            var result = await repository.PreviewMatchesAsync(space.Id, rule, documents, blocked, ct);
            return new ViewGalleryPreviewDto(result.Count, result.Samples.Select(item => new ViewGallerySampleDto(item.LibraryId, item.Id)).ToList());
        }
        catch (ArgumentException error) { return ViewOutcome.BadRequest(error.Message); }
    }

    public async Task<ViewOutcome<ViewGalleryOrderDto>> ReorderAsync(ViewGalleryOrderRequest request, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Gallery, null, ViewResourceAction.Manage), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        if (request.ExpectedIds is null || request.OrderedIds is null || request.ExpectedIds.Count != request.OrderedIds.Count
            || request.OrderedIds.Distinct().Count() != request.OrderedIds.Count || !request.OrderedIds.ToHashSet().SetEquals(request.ExpectedIds))
        {
            return ViewOutcome.BadRequest("The gallery order must contain the same IDs once each.");
        }

        if (!await repository.ReorderAsync(profileId, request.ExpectedIds, request.OrderedIds, ct))
        {
            return ViewOutcome.Conflict("The gallery list changed. Reload it before reordering.");
        }

        return new ViewGalleryOrderDto(request.OrderedIds);
    }

    public async Task<ViewOutcome<ViewGalleryDto>> CreateAsync(ViewGalleryRequest request, CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var documents = await ViewAccessChecks.MayUseDocumentsAsync(authority, preferences, ct);
        if (!documents && request.Kind == ViewGalleryKind.Smart && ViewSmartGalleryRules.IsDocumentView(request.SmartRuleJson))
        {
            return ViewRefusals.DocumentsRefused();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Gallery, null,
                ViewResourceAction.Manage), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        // After the access check, so a profile that may not manage Galleries cannot tell kinds of id apart.
        var blocked = await ViewAccessChecks.BlockedKindsAsync(authority, preferences, ct);
        if (BlockedCoverRefusal(request.CoverItemId, blocked) is { } coverRefusal)
        {
            return coverRefusal;
        }

        var space = await spaces.GetByOwnerAsync(profileId, ct);
        if (space is null)
        {
            return ViewOutcome.Missing();
        }

        try
        {
            var gallery = await repository.CreateAsync(new CreateViewGalleryCommand(
                profileId, space.Id, request.Name, request.Kind,
                request.Description, request.SmartRuleJson, request.CoverItemId,
                request.SortOrder, request.SoundtrackPlaylistId), ct);
            return ViewOutcome.Created($"/view/galleries/{gallery.Id:D}", ViewContractMapper.ToContract(gallery, blocked, assets));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return ViewOutcome.BadRequest(exception.Message);
        }
    }

    public async Task<ViewOutcome<ViewGalleryDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Read, identity, authorization, ct);
        if (decision.IsAllowed)
        {
            var galleryAuthority = await identity.ResolveAuthorityAsync(ct);
            var documents = await ViewAccessChecks.MayUseDocumentsAsync(galleryAuthority, preferences, ct);
            var blocked = await ViewAccessChecks.BlockedKindsAsync(galleryAuthority, preferences, ct);
            if (await repository.GetAsync(id, documents, ct, blocked) is { } gallery)
            {
                return ViewAccessChecks.IsDocumentView(gallery) && !documents
                    ? ViewRefusals.DocumentsRefused()
                    : ViewContractMapper.ToContract(gallery, blocked, assets);
            }
        }

        return ViewOutcome.Denied(decision.Outcome);
    }

    public async Task<ViewOutcome<ViewGalleryDto>> UpdateAsync(Guid id, ViewGalleryRequest request, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Manage, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        var authority = await identity.ResolveAuthorityAsync(ct);
        var documents = await ViewAccessChecks.MayUseDocumentsAsync(authority, preferences, ct);
        var blocked = await ViewAccessChecks.BlockedKindsAsync(authority, preferences, ct);
        var existing = await repository.GetAsync(id, documents, ct);
        var coverItemId = request.CoverItemId;
        if (!documents
            && (request.Kind == ViewGalleryKind.Smart && ViewSmartGalleryRules.IsDocumentView(request.SmartRuleJson)
                || existing is not null && ViewAccessChecks.IsDocumentView(existing)))
        {
            return ViewRefusals.DocumentsRefused();
        }

        if (BlockedCoverRefusal(coverItemId, blocked) is { } coverRefusal)
        {
            return coverRefusal;
        }

        // This profile is never told about a cover of a kind it may not use (it reads as none), so saving the
        // Gallery with "no cover" must not wipe the one the owner chose.
        if (coverItemId is null && existing?.CoverItemId is { } stored && ViewAccessChecks.IsBlockedKind(assets, stored, blocked))
        {
            coverItemId = stored;
        }

        try
        {
            var gallery = await repository.UpdateAsync(new UpdateViewGalleryCommand(
                id, request.Name, request.Description, request.Kind,
                request.SmartRuleJson, coverItemId,
                request.SortOrder, request.SoundtrackPlaylistId), ct);
            // The answer counts only what this profile may see, like every other read of the Gallery.
            return gallery is null ? ViewOutcome.Missing()
                : ViewContractMapper.ToContract(documents && blocked.Count == 0
                    ? gallery
                    : await repository.GetAsync(id, documents, ct, blocked) ?? gallery, blocked, assets);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return ViewOutcome.BadRequest(exception.Message);
        }
    }

    public async Task<ViewOutcome<ViewDone>> DeleteAsync(Guid id, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Manage, identity, authorization, ct);
        return !decision.IsAllowed ? ViewOutcome.Denied(decision.Outcome)
            : await repository.DeleteAsync(id, ct) ? ViewOutcome.NoContent() : ViewOutcome.Missing();
    }

    // The item methods below leave documents out for a profile that may not use Documents (the page, the add,
    // the remove and the reorder alike), so a Gallery never tells that profile a document is in it.
    public async Task<ViewOutcome<ViewGalleryItemPageDto>> GetItemsAsync(Guid id, int? afterPosition, Guid? afterItemId, int limit, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Read, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        var itemsAuthority = await identity.ResolveAuthorityAsync(ct);
        var documents = await ViewAccessChecks.MayUseDocumentsAsync(itemsAuthority, preferences, ct);
        return ViewContractMapper.ToContract(await repository.GetItemsAsync(id, afterPosition, afterItemId,
            limit, documents, ct,
            await ViewAccessChecks.BlockedKindsAsync(itemsAuthority, preferences, ct)));
    }

    public async Task<ViewOutcome<AddViewGalleryItemsResponseDto>> AddItemsAsync(Guid id, ViewGalleryItemsRequest request, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Contribute, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        var authority = await identity.ResolveAuthorityAsync(ct);
        var blocked = await ViewAccessChecks.BlockedKindsAsync(authority, preferences, ct);
        try { return ViewContractMapper.ToContract(await repository.AddItemsAsync(id, request.ItemIds, blocked, ct)); }
        catch (UnauthorizedAccessException)
        {
            // An item of a kind this profile may not use (Photos, Personal videos or Documents) gets the answer for
            // an id that is not in the owner's space, for everyone including the owner, so the answer never
            // confirms that an id is of that kind.
            return ViewOutcome.BadRequest(ViewRefusals.UnknownGalleryItem);
        }
        catch (InvalidOperationException exception) { return ViewOutcome.BadRequest(exception.Message); }
    }

    public async Task<ViewOutcome<ViewItemsRemovedResponse>> RemoveItemsAsync(Guid id, ViewGalleryItemsRequest request, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Contribute, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        var documents = await ViewAccessChecks.MayUseDocumentsAsync(await identity.ResolveAuthorityAsync(ct), preferences, ct);
        return new ViewItemsRemovedResponse(
            await repository.RemoveItemsAsync(id, request.ItemIds, documents, ct));
    }

    public async Task<ViewOutcome<IReadOnlyList<ViewGalleryShareDto>>> GetSharesAsync(Guid id, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Manage, identity, authorization, ct);
        return !decision.IsAllowed ? ViewOutcome.Denied(decision.Outcome)
            : (await repository.GetSharesAsync(id, ct)).Select(ViewContractMapper.ToContract).ToList();
    }

    public async Task<ViewOutcome<ViewDone>> UpdateSharesAsync(Guid id, ViewGallerySharesRequest request, CancellationToken ct)
    {
        if ((await identity.ResolveAuthorityAsync(ct)).ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var decision = await ViewAccessChecks.GalleryAccessAsync(id, ViewResourceAction.Manage, identity, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        // A saved Documents view stays private: its rule can hold search words and it lists private documents.
        if (await repository.GetAsync(id, ct: ct) is { } shared && ViewAccessChecks.IsDocumentView(shared))
        {
            return ViewOutcome.Forbidden("A saved Documents view is private and cannot be shared.");
        }

        var targets = await GetGalleryShareTargetsAsync(
            profileId, preferences, scopes, ct).ConfigureAwait(false);
        if (targets is null)
        {
            return ViewOutcome.Missing();
        }

        if (!TryValidateGalleryShares(request.Shares, profileId, targets, out var shares))
        {
            return ViewOutcome.BadRequest("One or more selected profiles cannot receive Gallery shares.");
        }

        await repository.ReplaceSharesAsync(id,
            shares, ct);
        return ViewOutcome.NoContent();
    }

    /// <summary>The people the caller may share a Gallery with, or the standard "not found" when their own policy does not let them share.</summary>
    public async Task<ViewOutcome<IReadOnlyList<ViewGalleryShareTargetDto>>> GetShareTargetsAsync(CancellationToken ct)
    {
        var authority = await identity.ResolveAuthorityAsync(ct);
        if (authority.ActiveProfileId is not { } profileId)
        {
            return ViewOutcome.Unauthenticated();
        }

        var access = await authorization.AuthorizeAsync(authority,
            new ViewResourceRequest(ViewScopeRequest.Mine, ViewResourceKind.Gallery, null), ct);
        if (!access.IsAllowed)
        {
            return ViewOutcome.Denied(access.Outcome);
        }

        var targets = await GetGalleryShareTargetsAsync(
            profileId, preferences, scopes, ct).ConfigureAwait(false);
        if (targets is null)
        {
            return ViewOutcome.Missing();
        }

        return new ViewOutcome<IReadOnlyList<ViewGalleryShareTargetDto>>(
            ViewOutcomeKind.Ok, targets, null, null, 0, null, ViewAccessOutcome.Allowed);
    }

    internal static async Task<IReadOnlyList<ViewGalleryShareTargetDto>?> GetGalleryShareTargetsAsync(
        Guid callerProfileId,
        IViewProfileRepository policies,
        IViewScopeStore scopes,
        CancellationToken ct = default)
    {
        var callerPolicy = await policies.GetPolicyAsync(callerProfileId, ct).ConfigureAwait(false);
        if (!callerPolicy.ViewEnabled || !callerPolicy.ShareGalleries)
        {
            return null;
        }

        return (await scopes.GetProfilesAsync(ct).ConfigureAwait(false))
            .Where(profile => profile.Policy.ProfileId != callerProfileId
                && profile.Policy.ViewEnabled
                && profile.PersonalSpace is not null)
            .OrderBy(profile => profile.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(profile => profile.Policy.ProfileId)
            .Select(profile => new ViewGalleryShareTargetDto(
                profile.Policy.ProfileId,
                profile.DisplayName,
                profile.AvatarColor,
                profile.AvatarUrl))
            .ToList();
    }

    internal static bool TryValidateGalleryShares(
        IReadOnlyCollection<ViewGalleryShareRequest>? requested,
        Guid callerProfileId,
        IReadOnlyCollection<ViewGalleryShareTargetDto> targets,
        out IReadOnlyCollection<(Guid ProfileId, ViewGallerySharePermission Permission)> shares)
    {
        shares = [];
        if (requested is null)
        {
            return false;
        }

        var eligible = targets.Select(target => target.ProfileId).ToHashSet();
        if (requested.Any(share => share.ProfileId == Guid.Empty
                || share.ProfileId == callerProfileId
                || !eligible.Contains(share.ProfileId)
                || !Enum.IsDefined(share.Permission))
            || requested.Select(share => share.ProfileId).Distinct().Count() != requested.Count)
        {
            return false;
        }

        shares = requested.Select(share => (share.ProfileId, share.Permission)).ToList();
        return true;
    }

    /// <summary>
    /// A profile cannot name an item of a kind it may not use as a Gallery cover. Everyone, the item's owner included,
    /// gets the answer for a cover that is not in the owner's space (400), so the answer never confirms the item's kind.
    /// </summary>
    private ViewFailure? BlockedCoverRefusal(Guid? coverItemId, IReadOnlyCollection<string> blockedKinds) =>
        coverItemId is { } cover && ViewAccessChecks.IsBlockedKind(assets, cover, blockedKinds)
            ? ViewOutcome.BadRequest("Gallery cover must belong to its owner's Personal Space.")
            : null;
}
