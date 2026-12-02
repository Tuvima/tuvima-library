using MediaEngine.Api.Services;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Models;
using MediaEngine.Providers.Services;
using MediaEngine.Providers.Workers;
using MediaEngine.Storage.Contracts;
using static MediaEngine.Api.Services.Metadata.EditorScopeRules;
using ArtworkEditorEnvelope = MediaEngine.Contracts.Metadata.ArtworkEditorDto;
using ArtworkSlotEnvelope = MediaEngine.Contracts.Metadata.ArtworkSlotDto;
using ArtworkVariantEnvelope = MediaEngine.Contracts.Metadata.ArtworkVariantDto;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Api.Services.Metadata;

/// <summary>
/// Stores a picture a person chose as managed artwork: uploaded for an item, an editor scope or a cover, or downloaded from a
/// web address. Moved out of <c>MetadataEndpoints.cs</c> unchanged (health pass WP19); the request's form is reached only through
/// <see cref="ArtworkUploadSource"/> and the per-scope resource check through <see cref="IMetadataResourceAccess"/>, both
/// supplied by the connection point.
/// </summary>
internal sealed class ArtworkUploadService(
    ICanonicalValueRepository canonicalRepo,
    IEntityAssetRepository entityAssetRepo,
    IAssetExportService assetExportService,
    ISystemActivityRepository activityRepo,
    ILibraryItemRepository libraryItemRepo,
    IMediaAssetRepository assetRepo,
    IWorkRepository workRepo,
    IMetadataEditorRepository metadataData,
    ArtworkScopeService artworkScopeService,
    AssetPathService assetPathService,
    IHttpClientFactory httpFactory,
    ILoggerFactory loggerFactory)
{
    public async Task<MetadataOutcome<ArtworkUploadResponse>> UploadCoverAsync(
        Guid entityId,
        ArtworkUploadSource upload,
        CancellationToken ct)
    {
        var coverLogger = loggerFactory.CreateLogger("CoverUpload");

        if (!upload.IsForm)
        {
            return MetadataOutcome.BadRequest("Expected multipart form data.");
        }

        var file = await upload.ReadFirstFileAsync(ct);
        if (file is null || file.Length == 0)
        {
            return MetadataOutcome.BadRequest("No file provided.");
        }

        if (file.Length > BoundedHttpContent.MaximumImageBytes)
        {
            return MetadataOutcome.BadRequest("Artwork files must be 20 MB or smaller.");
        }

        var normalizedAssetType = "CoverArt";
        if (!ArtworkScopeService.IsArtworkUploadAllowed(file.ContentType, normalizedAssetType))
        {
            return MetadataOutcome.BadRequest("Only JPEG and PNG images are accepted.");
        }

        var context = await metadataData.ResolveArtworkContextAsync(entityId, ct);
        var targetEntityId = context.RootWorkId ?? context.WorkId;
        if (targetEntityId is null || targetEntityId == Guid.Empty)
        {
            return MetadataOutcome.NotFound($"Asset {entityId} not found.");
        }

        var variantId = Guid.NewGuid();
        var localPath = artworkScopeService.BuildArtworkUploadPath(
            "Work",
            targetEntityId.Value,
            normalizedAssetType,
            variantId,
            file.ContentType);

        AssetPathService.EnsureDirectory(localPath);
        await using (var stream = file.Open())
        {
            await BoundedHttpContent.CopyImageToFileAtomicallyAsync(stream, localPath, ct);
        }

        var storedAsset = new EntityAsset
        {
            Id = variantId,
            EntityId = targetEntityId.Value.ToString(),
            EntityType = "Work",
            AssetTypeValue = normalizedAssetType,
            ImageUrl = BuildArtworkVariantStreamUrl(variantId),
            LocalImagePath = localPath,
            SourceProvider = "user_upload",
            AssetClassValue = "Artwork",
            StorageLocationValue = "Central",
            OwnerScope = "Work",
            IsPreferred = true,
            IsUserOverride = true,
            IsLocallyExported = false,
            IsPreferredExported = false,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await entityAssetRepo.UpsertAsync(storedAsset, ct);
        await entityAssetRepo.SetPreferredAsync(storedAsset.Id, ct);
        await artworkScopeService.SyncArtworkCanonicalAsync(targetEntityId.Value, normalizedAssetType, storedAsset, ct);
        await assetExportService.ReconcileArtworkAsync(storedAsset.EntityId, storedAsset.EntityType, storedAsset.AssetTypeValue, ct);

        coverLogger.LogInformation("Cover uploaded for {EntityId} ? {Path}", entityId, localPath);

        await activityRepo.LogAsync(new SystemActivityEntry
        {
            ActionType = SystemActionType.CoverArtSaved,
            EntityId = entityId,
            EntityType = "MediaAsset",
            Detail = "Cover art uploaded manually",
        }, ct);

        return new ArtworkUploadResponse(
            entityId,
            normalizedAssetType,
            storedAsset.Id,
            storedAsset.ImageUrl);
    }

    public async Task<MetadataOutcome<ArtworkUploadResponse>> UploadEntityArtworkAsync(
        Guid entityId,
        string assetType,
        ArtworkUploadSource upload,
        CancellationToken ct)
    {
        var normalizedAssetType = ArtworkScopeService.NormalizeUploadedArtworkType(assetType);
        if (normalizedAssetType is null)
        {
            return MetadataOutcome.BadRequest("Artwork type must be CoverArt, Background, or Logo.");
        }

        if (!upload.IsForm)
        {
            return MetadataOutcome.BadRequest("Expected multipart form data.");
        }

        var file = await upload.ReadFirstFileAsync(ct);
        if (file is null || file.Length == 0)
        {
            return MetadataOutcome.BadRequest("No file provided.");
        }

        if (file.Length > BoundedHttpContent.MaximumImageBytes)
        {
            return MetadataOutcome.BadRequest("Artwork files must be 20 MB or smaller.");
        }

        if (!ArtworkScopeService.IsArtworkUploadAllowed(file.ContentType, normalizedAssetType))
        {
            return MetadataOutcome.BadRequest(normalizedAssetType == "Logo"
                ? "Logo uploads must be PNG images."
                : "Only JPEG and PNG images are accepted.");
        }

        var context = await metadataData.ResolveArtworkContextAsync(entityId, ct);
        var targetEntityId = context.RootWorkId ?? context.WorkId;
        if (targetEntityId is null || targetEntityId == Guid.Empty)
        {
            return MetadataOutcome.NotFound($"Asset {entityId} not found.");
        }

        var variantId = Guid.NewGuid();
        var localPath = artworkScopeService.BuildArtworkUploadPath(
            "Work",
            targetEntityId.Value,
            normalizedAssetType,
            variantId,
            file.ContentType);

        AssetPathService.EnsureDirectory(localPath);
        await using (var stream = file.Open())
        {
            await BoundedHttpContent.CopyImageToFileAtomicallyAsync(stream, localPath, ct);
        }

        var storedAsset = new EntityAsset
        {
            Id = variantId,
            EntityId = targetEntityId.Value.ToString(),
            EntityType = "Work",
            AssetTypeValue = normalizedAssetType,
            ImageUrl = BuildArtworkVariantStreamUrl(variantId),
            LocalImagePath = localPath,
            SourceProvider = "user_upload",
            AssetClassValue = "Artwork",
            StorageLocationValue = "Central",
            OwnerScope = "Work",
            IsPreferred = true,
            IsUserOverride = true,
            IsLocallyExported = false,
            IsPreferredExported = false,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await entityAssetRepo.UpsertAsync(storedAsset, ct);
        await entityAssetRepo.SetPreferredAsync(storedAsset.Id, ct);
        await artworkScopeService.SyncArtworkCanonicalAsync(targetEntityId.Value, normalizedAssetType, storedAsset, ct);
        await assetExportService.ReconcileArtworkAsync(storedAsset.EntityId, storedAsset.EntityType, storedAsset.AssetTypeValue, ct);

        return new ArtworkUploadResponse(
            entityId,
            normalizedAssetType,
            storedAsset.Id,
            storedAsset.ImageUrl);
    }

    public async Task<MetadataOutcome<ScopedArtworkUploadResponse>> UploadScopedArtworkAsync(
        Guid entityId,
        string scopeId,
        string assetType,
        ArtworkUploadSource upload,
        IMetadataResourceAccess access,
        CancellationToken ct)
    {
        var normalizedAssetType = ArtworkScopeService.NormalizeUploadedArtworkType(assetType);
        if (normalizedAssetType is null)
        {
            return MetadataOutcome.BadRequest("Artwork type is not supported for scoped upload.");
        }

        var context = await ResolveEditorScopeContextAsync(entityId, canonicalRepo, libraryItemRepo, metadataData, ct);
        if (context is null)
        {
            return MetadataOutcome.NotFound($"Editor context for {entityId} not found.");
        }

        var scope = context.Scopes.FirstOrDefault(candidate =>
            string.Equals(candidate.ScopeId, scopeId, StringComparison.OrdinalIgnoreCase));
        if (scope is null)
        {
            return MetadataOutcome.NotFound($"Scope '{scopeId}' was not found for {entityId}.");
        }

        if (!await access.AllowsScopeAsync(scope, ApplicationPermissionIds.MetadataWrite, ct).ConfigureAwait(false))
        {
            return MetadataOutcome.NotFound("Artwork scope was not found.");
        }

        if (!scope.CanEditArtwork || scope.ArtworkOwnerEntityId is null || string.IsNullOrWhiteSpace(scope.ArtworkOwnerEntityKind))
        {
            return MetadataOutcome.BadRequest($"Scope '{scope.Label}' does not accept artwork uploads.");
        }

        if (!upload.IsForm)
        {
            return MetadataOutcome.BadRequest("Expected multipart form data.");
        }

        var allowedSlots = ArtworkScopeService.GetScopedArtworkSlots(scope.MediaType, scope.ScopeId);
        if (!allowedSlots.Contains(normalizedAssetType, StringComparer.OrdinalIgnoreCase))
        {
            return MetadataOutcome.BadRequest($"{normalizedAssetType} is not valid for the {scope.Label} scope.");
        }

        var file = await upload.ReadFirstFileAsync(ct);
        if (file is null || file.Length == 0)
        {
            return MetadataOutcome.BadRequest("No file provided.");
        }

        if (file.Length > BoundedHttpContent.MaximumImageBytes)
        {
            return MetadataOutcome.BadRequest("Artwork files must be 20 MB or smaller.");
        }

        if (!ArtworkScopeService.IsArtworkUploadAllowed(file.ContentType, normalizedAssetType))
        {
            return MetadataOutcome.BadRequest(normalizedAssetType == "Logo"
                ? "Logo uploads must be PNG images."
                : "Only JPEG and PNG images are accepted.");
        }

        var variantId = Guid.NewGuid();
        var localPath = artworkScopeService.BuildScopedArtworkUploadPath(scope, normalizedAssetType, variantId, file.ContentType);
        if (string.IsNullOrWhiteSpace(localPath))
        {
            return MetadataOutcome.NotFound($"Could not resolve an artwork folder for the {scope.Label} scope.");
        }

        AssetPathService.EnsureDirectory(localPath);
        await using (var stream = file.Open())
        {
            await BoundedHttpContent.CopyImageToFileAtomicallyAsync(stream, localPath, ct);
        }

        var storedAsset = new EntityAsset
        {
            Id = variantId,
            EntityId = scope.ArtworkOwnerEntityId.Value.ToString(),
            EntityType = scope.ArtworkOwnerEntityKind!,
            AssetTypeValue = normalizedAssetType,
            ImageUrl = BuildArtworkVariantStreamUrl(variantId),
            LocalImagePath = localPath,
            SourceProvider = "user_upload",
            AssetClassValue = "Artwork",
            StorageLocationValue = "Central",
            OwnerScope = scope.Label,
            IsPreferred = true,
            IsUserOverride = true,
            IsLocallyExported = false,
            IsPreferredExported = false,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await entityAssetRepo.UpsertAsync(storedAsset, ct);
        await entityAssetRepo.SetPreferredAsync(storedAsset.Id, ct);
        await artworkScopeService.SyncArtworkCanonicalAsync(scope.ArtworkOwnerEntityId.Value, normalizedAssetType, storedAsset, ct);
        await assetExportService.ReconcileArtworkAsync(storedAsset.EntityId, storedAsset.EntityType, storedAsset.AssetTypeValue, ct);

        return new ScopedArtworkUploadResponse(
            entityId,
            scope.ScopeId,
            scope.ArtworkOwnerEntityId,
            normalizedAssetType,
            storedAsset.Id,
            storedAsset.ImageUrl);
    }

    public async Task<MetadataOutcome<ScopedArtworkUploadResponse>> DownloadScopedArtworkAsync(
        Guid entityId,
        string scopeId,
        string assetType,
        CoverFromUrlRequest request,
        IMetadataResourceAccess access,
        CancellationToken ct)
    {
        var normalizedAssetType = ArtworkScopeService.NormalizeUploadedArtworkType(assetType);
        if (normalizedAssetType is null)
        {
            return MetadataOutcome.BadRequest("Artwork type is not supported for scoped download.");
        }

        var context = await ResolveEditorScopeContextAsync(entityId, canonicalRepo, libraryItemRepo, metadataData, ct);
        if (context is null)
        {
            return MetadataOutcome.NotFound($"Editor context for {entityId} not found.");
        }

        var scope = context.Scopes.FirstOrDefault(candidate =>
            string.Equals(candidate.ScopeId, scopeId, StringComparison.OrdinalIgnoreCase));
        if (scope is null)
        {
            return MetadataOutcome.NotFound($"Scope '{scopeId}' was not found for {entityId}.");
        }

        if (!await access.AllowsScopeAsync(scope, ApplicationPermissionIds.MetadataWrite, ct).ConfigureAwait(false))
        {
            return MetadataOutcome.NotFound("Artwork scope was not found.");
        }

        if (!scope.CanEditArtwork || scope.ArtworkOwnerEntityId is null || string.IsNullOrWhiteSpace(scope.ArtworkOwnerEntityKind))
        {
            return MetadataOutcome.BadRequest($"Scope '{scope.Label}' does not accept artwork downloads.");
        }

        if (string.IsNullOrWhiteSpace(request.ImageUrl))
        {
            return MetadataOutcome.BadRequest("image_url is required.");
        }

        var allowedSlots = ArtworkScopeService.GetScopedArtworkSlots(scope.MediaType, scope.ScopeId);
        if (!allowedSlots.Contains(normalizedAssetType, StringComparer.OrdinalIgnoreCase))
        {
            return MetadataOutcome.BadRequest($"{normalizedAssetType} is not valid for the {scope.Label} scope.");
        }

        using var client = httpFactory.CreateClient("cover_download");
        using var response = await client.GetAsync(request.ImageUrl, ct);
        if (!response.IsSuccessStatusCode)
        {
            return MetadataOutcome.BadRequest($"Failed to download image: {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        byte[] imageBytes;
        try
        {
            imageBytes = await BoundedHttpContent.ReadImageAsync(response.Content, ct);
        }
        catch (RemoteContentTooLargeException ex)
        {
            return MetadataOutcome.BadRequest(ex.Message);
        }
        if (imageBytes.Length == 0)
        {
            return MetadataOutcome.BadRequest("Downloaded image is empty.");
        }

        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (!ArtworkScopeService.IsArtworkUploadAllowed(contentType, normalizedAssetType))
        {
            return MetadataOutcome.BadRequest(normalizedAssetType == "Logo"
                ? "Logo uploads must be PNG images."
                : "Only JPEG and PNG images are accepted.");
        }

        var variantId = Guid.NewGuid();
        var localPath = artworkScopeService.BuildScopedArtworkUploadPath(scope, normalizedAssetType, variantId, contentType);
        if (string.IsNullOrWhiteSpace(localPath))
        {
            return MetadataOutcome.NotFound($"Could not resolve an artwork folder for the {scope.Label} scope.");
        }

        AssetPathService.EnsureDirectory(localPath);
        await BoundedHttpContent.WriteFileAtomicallyAsync(localPath, imageBytes, ct);

        var storedAsset = new EntityAsset
        {
            Id = variantId,
            EntityId = scope.ArtworkOwnerEntityId.Value.ToString(),
            EntityType = scope.ArtworkOwnerEntityKind!,
            AssetTypeValue = normalizedAssetType,
            ImageUrl = BuildArtworkVariantStreamUrl(variantId),
            LocalImagePath = localPath,
            SourceProvider = "user_upload",
            AssetClassValue = "Artwork",
            StorageLocationValue = "Central",
            OwnerScope = scope.Label,
            IsPreferred = true,
            IsUserOverride = true,
            IsLocallyExported = false,
            IsPreferredExported = false,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        await entityAssetRepo.UpsertAsync(storedAsset, ct);
        await entityAssetRepo.SetPreferredAsync(storedAsset.Id, ct);
        await artworkScopeService.SyncArtworkCanonicalAsync(scope.ArtworkOwnerEntityId.Value, normalizedAssetType, storedAsset, ct);
        await assetExportService.ReconcileArtworkAsync(storedAsset.EntityId, storedAsset.EntityType, storedAsset.AssetTypeValue, ct);

        return new ScopedArtworkUploadResponse(
            entityId,
            scope.ScopeId,
            scope.ArtworkOwnerEntityId,
            normalizedAssetType,
            storedAsset.Id,
            storedAsset.ImageUrl);
    }

    public async Task<MetadataOutcome<CoverFromUrlResponse>> CoverFromUrlAsync(
        Guid entityId,
        CoverFromUrlRequest request,
        CancellationToken ct)
    {
        var logger = loggerFactory.CreateLogger("CoverFromUrl");

        if (string.IsNullOrWhiteSpace(request.ImageUrl))
        {
            return MetadataOutcome.BadRequest("image_url is required.");
        }

        var asset = await assetRepo.FindByIdAsync(entityId, ct);
        if (asset is null)
        {
            return MetadataOutcome.NotFound($"Media asset {entityId} not found.");
        }

        var lineage = await workRepo.GetLineageByAssetAsync(entityId, ct);
        var ownerEntityId = lineage?.TargetForParentScope ?? entityId;

        try
        {
            using var client = httpFactory.CreateClient("cover_download");
            using var response = await client.GetAsync(request.ImageUrl, ct);
            response.EnsureSuccessStatusCode();

            var imageBytes = await BoundedHttpContent.ReadImageAsync(response.Content, ct);

            if (imageBytes.Length == 0)
            {
                return MetadataOutcome.BadRequest("Downloaded image is empty.");
            }

            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (!ArtworkScopeService.IsArtworkUploadAllowed(contentType, "CoverArt"))
            {
                return MetadataOutcome.BadRequest("Only JPEG and PNG images are accepted.");
            }

            var variantId = Guid.NewGuid();
            var coverPath = artworkScopeService.BuildArtworkUploadPath("Work", ownerEntityId, "CoverArt", variantId, contentType);
            AssetPathService.EnsureDirectory(coverPath);
            await BoundedHttpContent.WriteFileAtomicallyAsync(coverPath, imageBytes, ct);

            logger.LogInformation(
                "Cover downloaded from URL for entity {Id}: {Size} bytes → {Path}",
                entityId, imageBytes.Length, coverPath);

            var storedAsset = new EntityAsset
            {
                Id = variantId,
                EntityId = ownerEntityId.ToString(),
                EntityType = "Work",
                AssetTypeValue = "CoverArt",
                ImageUrl = BuildArtworkVariantStreamUrl(variantId),
                LocalImagePath = coverPath,
                SourceProvider = "user_upload",
                AssetClassValue = "Artwork",
                StorageLocationValue = "Central",
                OwnerScope = "Work",
                IsPreferred = true,
                IsUserOverride = true,
                IsLocallyExported = false,
                IsPreferredExported = false,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            ArtworkVariantHelper.StampMetadataAndRenditions(storedAsset, assetPathService);

            await entityAssetRepo.UpsertAsync(storedAsset, ct);
            await entityAssetRepo.SetPreferredAsync(storedAsset.Id, ct);
            await artworkScopeService.SyncArtworkCanonicalAsync(ownerEntityId, "CoverArt", storedAsset, ct);
            await assetExportService.ReconcileArtworkAsync(storedAsset.EntityId, storedAsset.EntityType, storedAsset.AssetTypeValue, ct);

            return new CoverFromUrlResponse(
                entityId,
                storedAsset.Id,
                coverPath,
                storedAsset.PrimaryHex,
                storedAsset.SecondaryHex,
                storedAsset.AccentHex);
        }
        catch (Exception ex) when (ex is HttpRequestException or RemoteContentTooLargeException)
        {
            logger.LogWarning(ex, "Failed to download cover from URL for entity {Id}", entityId);
            return MetadataOutcome.BadRequest($"Failed to download image: {ex.Message}");
        }
    }
}
