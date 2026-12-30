using MediaEngine.Application.Services;
using MediaEngine.Contracts.Artwork;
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
using static MediaEngine.Application.Metadata.EditorScopeRules;
using ArtworkEditorEnvelope = MediaEngine.Contracts.Metadata.ArtworkEditorDto;
using ArtworkSlotEnvelope = MediaEngine.Contracts.Metadata.ArtworkSlotDto;
using ArtworkVariantEnvelope = MediaEngine.Contracts.Metadata.ArtworkVariantDto;
using ProviderArtworkRefreshEnvelope = MediaEngine.Contracts.Metadata.ProviderArtworkRefreshDto;

namespace MediaEngine.Application.Metadata;

/// <summary>
/// Refreshes the provider's pictures for one editor scope without rerunning the whole match. Moved out of
/// <c>MetadataEndpoints.cs</c> unchanged (health pass WP19). The TheTVDB step, which still lives with the connection point's
/// TheTVDB code, is handed in as <c>tvdbRefresh</c> and runs at the same point in the sequence; it answers null for a scope
/// that is not matched to TheTVDB.
/// </summary>
internal sealed class ProviderArtworkRefreshService(
    ICanonicalValueRepository canonicalRepo,
    ILibraryItemRepository libraryItemRepo,
    IMetadataEditorRepository metadataData,
    IImageEnrichmentService imageEnrichment,
    CoverArtWorker coverArtWorker,
    ArtworkScopeService artworkScopeService)
{
    public async Task<MetadataOutcome<ProviderArtworkRefreshEnvelope>> RefreshAsync(
        Guid entityId,
        string scopeId,
        IMetadataResourceAccess access,
        Func<EditorScopeContext, EditorScopeResolution, CancellationToken, Task<MetadataOutcome<ProviderArtworkRefreshEnvelope>?>> tvdbRefresh,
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

        if (!await access.AllowsScopeAsync(scope, ApplicationPermissionIds.MetadataEnrichmentRun, ct).ConfigureAwait(false))
        {
            return MetadataOutcome.NotFound("Artwork scope was not found.");
        }

        if (!ArtworkScopeService.IsProviderArtworkRefreshSupported(scope))
        {
            return ArtworkScopeService.CreateProviderArtworkRefreshEnvelope(
                status: "Skipped",
                skippedReason: "unsupported_scope",
                message: "Provider artwork refresh is not available for this artwork scope.",
                mediaType: scope.MediaType);
        }

        if (await tvdbRefresh(context, scope, ct) is { } tvdbRefreshed)
        {
            return tvdbRefreshed;
        }

        if (NormalizeEditorMediaType(scope.MediaType) == "TV")
        {
            return ArtworkScopeService.CreateProviderArtworkRefreshEnvelope(
                    status: "Skipped", skippedReason: "missing_tvdb_match",
                    message: ProviderArtworkDiscoveryDto.UnmatchedTvShowMessage,
                    mediaType: scope.MediaType, provider: "tvdb", providerName: "TheTVDB");
        }

        var target = await artworkScopeService.ResolveProviderArtworkRefreshTargetAsync(scope, ct);
        if (target.Skipped is not null)
        {
            return target.Skipped;
        }

        if (target.RepresentativeAssetId is not { } representativeAssetId ||
            !await access.AllowsAssetAsync(
                representativeAssetId,
                ApplicationPermissionIds.MetadataEnrichmentRun,
                ct).ConfigureAwait(false))
        {
            return MetadataOutcome.NotFound("Artwork scope was not found.");
        }

        if (!string.IsNullOrWhiteSpace(target.CoverUrl))
        {
            var available = await coverArtWorker.DownloadAndPersistAsync(
                representativeAssetId,
                target.WorkQid,
                ct,
                target.CoverUrl,
                preservePreferred: true);
            var refreshedArtwork = await artworkScopeService.BuildScopedArtworkEnvelopeAsync(scope, ct);
            var coverCount = refreshedArtwork.Slots
                .FirstOrDefault(slot => string.Equals(slot.AssetType, "CoverArt", StringComparison.OrdinalIgnoreCase))
                // The editor also lists the canonical URL when no image was stored.
                ?.Variants.Count(variant => variant.Id != Guid.Empty) ?? 0;
            return ArtworkScopeService.CreateProviderArtworkRefreshEnvelope(
                status: available && coverCount > 0 ? "Completed" : "NoImages",
                skippedReason: available && coverCount > 0 ? null : "no_cover_available",
                message: available && coverCount > 0
                    ? "The provider cover is available in managed artwork."
                    : "The provider did not supply a usable cover for this item.",
                mediaType: scope.MediaType,
                downloadedCount: 0,
                updatedPreferredCount: 0,
                storedCounts: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["CoverArt"] = coverCount,
                },
                provider: "retail_provider",
                providerName: "Metadata provider");
        }

        var result = await imageEnrichment.RefreshWorkImagesAsync(
            representativeAssetId,
            target.WorkQid,
            ct);

        return ArtworkScopeService.MapProviderArtworkRefreshResult(result);
    }
}
