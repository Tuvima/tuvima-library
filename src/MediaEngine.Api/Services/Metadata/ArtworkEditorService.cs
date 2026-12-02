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
/// Reads the artwork editor: every picture variant an item holds, or the variants of one editor scope. Moved out of
/// <c>MetadataEndpoints.cs</c> unchanged (health pass WP19).
/// </summary>
internal sealed class ArtworkEditorService(
    IEntityAssetRepository entityAssetRepo,
    ICanonicalValueRepository canonicalRepo,
    ILibraryItemRepository libraryItemRepo,
    IMetadataEditorRepository metadataData,
    ArtworkScopeService artworkScopeService)
{
    public async Task<ArtworkEditorEnvelope> GetAsync(Guid entityId, CancellationToken ct)
    {
        var context = await metadataData.ResolveArtworkContextAsync(entityId, ct);
        var detail = context.WorkId is Guid workId
            ? await libraryItemRepo.GetDetailAsync(workId, ct)
            : null;

        var assets = (await entityAssetRepo.GetByEntitiesAsync(
                context.ArtworkEntityIds.Select(id => id.ToString()).ToArray(),
                null,
                ct))
            .ToList();

        var canonicalSources = new List<Guid>();
        ArtworkScopeService.AddCanonicalSource(canonicalSources, context.WorkId);
        ArtworkScopeService.AddCanonicalSource(canonicalSources, context.RootWorkId);
        ArtworkScopeService.AddCanonicalSource(canonicalSources, context.PrimaryAssetId);
        ArtworkScopeService.AddCanonicalSource(canonicalSources, context.RootPrimaryAssetId);

        var canonicals = (await canonicalRepo.GetByEntitiesAsync(canonicalSources, ct))
            .Values
            .SelectMany(values => values)
            .ToList();

        var slots = new[]
        {
            "CoverArt",
            "Background",
            "Logo",
        };

        var payload = slots.Select(assetType =>
        {
            var variants = assets
                .Where(asset => string.Equals(asset.AssetTypeValue, assetType, StringComparison.OrdinalIgnoreCase))
                .GroupBy(ArtworkScopeService.BuildArtworkVariantIdentity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group
                    .OrderByDescending(asset => asset.IsPreferred)
                    .ThenByDescending(asset => asset.CreatedAt)
                    .First())
                .OrderByDescending(asset => asset.IsPreferred)
                .ThenByDescending(asset => asset.CreatedAt)
                .Select(ArtworkScopeService.MapArtworkVariant)
                .ToList();

            var preferredUrl = ArtworkScopeService.GetArtworkCanonicalValue(canonicals, assetType)
                               ?? ArtworkScopeService.GetArtworkDetailUrl(detail, assetType);

            if (!string.IsNullOrWhiteSpace(preferredUrl)
                && !variants.Any(variant => string.Equals(variant.ImageUrl, preferredUrl, StringComparison.OrdinalIgnoreCase)))
            {
                variants.Insert(0, new ArtworkVariantEnvelope(
                    Guid.Empty,
                    assetType,
                    preferredUrl,
                    true,
                    ArtworkScopeService.InferSyntheticArtworkOrigin(canonicals, assetType, detail?.ArtworkSource),
                    ProviderName: null,
                    CanDelete: false,
                    CreatedAt: null));
            }

            return new ArtworkSlotEnvelope(assetType, variants);
        }).ToList();

        return new ArtworkEditorEnvelope(entityId, payload);
    }

    public async Task<MetadataOutcome<ArtworkEditorEnvelope>> GetScopedAsync(
        Guid entityId,
        string scopeId,
        IMetadataResourceAccess access,
        CancellationToken ct)
    {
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

        if (!await access.AllowsScopeAsync(scope, ApplicationPermissionIds.MetadataRead, ct).ConfigureAwait(false))
        {
            return MetadataOutcome.NotFound("Artwork scope was not found.");
        }

        var artwork = await artworkScopeService.BuildScopedArtworkEnvelopeAsync(scope, ct);
        return artwork;
    }
}
