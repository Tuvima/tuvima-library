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
/// Chooses or deletes one picture variant and keeps the canonical artwork and exported files in step. Moved out of
/// <c>MetadataEndpoints.cs</c> unchanged (health pass WP19).
/// </summary>
internal sealed class ArtworkVariantService(
    IEntityAssetRepository entityAssetRepo,
    IAssetExportService assetExportService,
    ArtworkScopeService artworkScopeService)
{
    public async Task<MetadataOutcome<ArtworkVariantPreferredResponse>> SetPreferredAsync(Guid variantId, CancellationToken ct)
    {
        var target = await entityAssetRepo.FindByIdAsync(variantId, ct);
        if (target is null)
        {
            return MetadataOutcome.NotFound($"Artwork variant {variantId} not found.");
        }

        // Choosing a variant is the user's choice, kept through later artwork passes like an upload.
        await entityAssetRepo.SetUserChoiceAsync(variantId, ct);
        target = await entityAssetRepo.FindByIdAsync(variantId, ct);
        if (target is null)
        {
            return MetadataOutcome.NotFound($"Artwork variant {variantId} not found.");
        }

        if (!string.Equals(target.EntityType, "Person", StringComparison.OrdinalIgnoreCase))
        {
            await artworkScopeService.SyncArtworkCanonicalAsync(
                Guid.Parse(target.EntityId),
                target.AssetTypeValue,
                target,
                ct);
            await assetExportService.ReconcileArtworkAsync(target.EntityId, target.EntityType, target.AssetTypeValue, ct);
        }

        return new ArtworkVariantPreferredResponse(
            variantId,
            target.AssetTypeValue,
            target.ImageUrl);
    }

    public async Task<MetadataOutcome<ArtworkVariantDeletedResponse>> DeleteAsync(Guid variantId, CancellationToken ct)
    {
        var target = await entityAssetRepo.FindByIdAsync(variantId, ct);
        if (target is null)
        {
            return MetadataOutcome.NotFound($"Artwork variant {variantId} not found.");
        }

        var entityId = Guid.Parse(target.EntityId);
        var siblings = await entityAssetRepo.GetByEntityAsync(target.EntityId, target.AssetTypeValue, ct);
        var wasPreferred = target.IsPreferred;
        var ownsLocalFile = string.Equals(target.SourceProvider, "user_upload", StringComparison.OrdinalIgnoreCase)
            || target.IsUserOverride;

        if (ownsLocalFile && !string.IsNullOrWhiteSpace(target.LocalImagePath))
        {
            try
            {
                if (File.Exists(target.LocalImagePath))
                {
                    File.Delete(target.LocalImagePath);
                }
            }
            catch
            {
                // Best-effort cleanup. The row delete should still proceed.
            }
        }

        await entityAssetRepo.DeleteAsync(variantId, ct);

        var remaining = siblings
            .Where(asset => asset.Id != variantId)
            .OrderByDescending(asset => asset.IsPreferred)
            .ThenByDescending(asset => asset.CreatedAt)
            .ToList();

        var nextPreferred = remaining.FirstOrDefault();
        if (nextPreferred is not null && (wasPreferred || !remaining.Any(asset => asset.IsPreferred)))
        {
            await entityAssetRepo.SetPreferredAsync(nextPreferred.Id, ct);
            nextPreferred = await entityAssetRepo.FindByIdAsync(nextPreferred.Id, ct);
        }

        if (!string.Equals(target.EntityType, "Person", StringComparison.OrdinalIgnoreCase))
        {
            await artworkScopeService.SyncArtworkCanonicalAsync(entityId, target.AssetTypeValue, nextPreferred, ct);
            if (nextPreferred is not null)
            {
                await assetExportService.ReconcileArtworkAsync(nextPreferred.EntityId, nextPreferred.EntityType, nextPreferred.AssetTypeValue, ct);
            }
            else
            {
                await assetExportService.ClearArtworkExportAsync(target.EntityId, target.EntityType, target.AssetTypeValue, ct);
            }
        }

        return new ArtworkVariantDeletedResponse(
            variantId,
            target.AssetTypeValue,
            nextPreferred?.Id);
    }
}
