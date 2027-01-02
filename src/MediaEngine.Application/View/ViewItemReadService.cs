using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.PersonalMedia;
using MediaEngine.Storage.Contracts;

namespace MediaEngine.Application.View;

/// <summary>
/// Reading one View item: its details, document text, original file, thumbnail and preview. Each checks the caller's scope and permission
/// first, then answers "not found" for an item of a kind the profile may not use, so a profile never learns that such an item exists.
/// </summary>
internal sealed class ViewItemReadService(
    IViewRequestProfileContext identity,
    IViewProfileRepository preferences,
    IViewResourceAuthorizationService authorization,
    ILocalAssetRepository assets,
    IViewResourceStore resources,
    IViewGalleryRepository galleries,
    ViewThumbnailService thumbnails)
{
    /// <summary>The longest stretch of document text the viewer text panel is sent.</summary>
    private const int MaximumDocumentTextCharacters = 200_000;

    public async Task<ViewOutcome<LocalAssetDto>> GetItemAsync(Guid id, string? scope, Guid? scopeProfileId, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.AuthorizeItemAsync(id, ViewResourceKind.Asset, ViewResourceAction.Read,
            scope, scopeProfileId, identity, preferences, authorization, ct);
        if (decision.IsAllowed && await ViewAccessChecks.DocumentsBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (decision.IsAllowed && await ViewAccessChecks.OtherKindBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (!decision.IsAllowed || assets.Find(id, ct) is not { } item)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        var viewer = (await identity.ResolveAuthorityAsync(ct)).ActiveProfileId;
        var visible = ViewItemCapabilities.ForViewer(item, viewer);
        if (viewer is { } owner && item.OwnerProfileId == owner && item.MediaKind == "image")
        {
            visible = visible with { GalleryIds = galleries.GetContainingGalleryIds(id, owner, ct) };
        }
        return visible;
    }

    public async Task<ViewOutcome<ViewDocumentTextDto>> GetTextAsync(Guid id, string? scope, Guid? scopeProfileId, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.AuthorizeItemAsync(id, ViewResourceKind.Asset, ViewResourceAction.Read,
            scope, scopeProfileId, identity, preferences, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        if (await ViewAccessChecks.DocumentsBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (await ViewAccessChecks.OtherKindBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (assets.Find(id, ct) is not { } item)
        {
            return ViewOutcome.Missing();
        }

        var text = assets.GetDocumentText(id, MaximumDocumentTextCharacters, ct);
        return new ViewDocumentTextDto(
            id, text?.Text ?? string.Empty, text?.Cut == true,
            item.DocumentInfo ?? new LocalAssetDocumentInfoDto(null, false, false, text is not null));
    }

    public async Task<ViewOutcome<ViewFileAnswer>> GetContentAsync(Guid id, string? role, string? scope, Guid? scopeProfileId, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.AuthorizeItemAsync(id, ViewResourceKind.Original, ViewResourceAction.Read,
            scope, scopeProfileId, identity, preferences, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        if (await ViewAccessChecks.DocumentsBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (await ViewAccessChecks.OtherKindBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        try
        {
            var file = decision.Scope is null ? null : await resources.ResolveContentAsync(id,
                string.IsNullOrWhiteSpace(role) ? LocalAssetFileRoles.Primary : role, decision.Scope, ct);
            return file is null || !File.Exists(file.FilePath)
                ? ViewOutcome.Missing() : new ViewFileAnswer(file.FilePath, file.MimeType, EnableRangeProcessing: true);
        }
        catch (ArgumentException exception) { return ViewOutcome.BadRequest(exception.Message); }
    }

    public Task<ViewOutcome<ViewFileAnswer>> GetThumbnailAsync(Guid id, string? scope, Guid? scopeProfileId, CancellationToken ct) =>
        GetDerivativeAsync(id, scope, scopeProfileId, (itemId, file, token) => thumbnails.GetOrCreateAsync(itemId, file, token), ct);

    public Task<ViewOutcome<ViewFileAnswer>> GetPreviewAsync(Guid id, string? scope, Guid? scopeProfileId, CancellationToken ct,
        string? rendition = null) =>
        GetDerivativeAsync(id, scope, scopeProfileId, (itemId, file, token) => thumbnails.GetViewerPreviewAsync(
            itemId, file, ViewThumbnailService.PreviewEdges[^1], rendition == "auto", identity, token), ct);

    private async Task<ViewOutcome<ViewFileAnswer>> GetDerivativeAsync(Guid id, string? scope, Guid? scopeProfileId,
        Func<Guid, LocalAssetContentLocation, CancellationToken, Task<string?>> create, CancellationToken ct)
    {
        var decision = await ViewAccessChecks.AuthorizeItemAsync(id, ViewResourceKind.Thumbnail, ViewResourceAction.Read,
            scope, scopeProfileId, identity, preferences, authorization, ct);
        if (!decision.IsAllowed)
        {
            return ViewOutcome.Denied(decision.Outcome);
        }

        if (await ViewAccessChecks.DocumentsBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        if (await ViewAccessChecks.OtherKindBlockedAsync(id, assets, identity, preferences, ct))
        {
            return ViewOutcome.Missing();
        }

        var file = decision.Scope is null ? null : await resources.ResolveContentAsync(
            id, LocalAssetFileRoles.Primary, decision.Scope, ct);
        if (file is null || !File.Exists(file.FilePath))
        {
            return ViewOutcome.Missing();
        }

        var derivative = await create(id, file, ct);
        return derivative is null ? ViewOutcome.Placeholder() : new ViewFileAnswer(derivative, "image/jpeg", EnableRangeProcessing: false);
    }
}
