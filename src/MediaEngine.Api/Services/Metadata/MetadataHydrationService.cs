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
/// Runs the hydration pipeline for one entity at once and reports what it added. Moved out of <c>MetadataEndpoints.cs</c>
/// unchanged (health pass WP19).
/// </summary>
internal sealed class MetadataHydrationService(
    ICanonicalValueRepository canonicalRepo,
    IHydrationPipelineService pipeline)
{
    public async Task<HydrateResponse> HydrateAsync(Guid entityId, CancellationToken ct)
    {
        // Load existing canonical values to build lookup hints.
        var canonicals = await canonicalRepo.GetByEntityAsync(entityId, ct);
        var hints = canonicals.ToDictionary(
            c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);

        // Run the three-stage hydration pipeline synchronously (full Universe pass).
        Domain.Models.HydrationResult result;
        try
        {
            result = await pipeline.RunSynchronousAsync(new Domain.Models.HarvestRequest
            {
                EntityId = entityId,
                EntityType = EntityType.MediaAsset,
                MediaType = Domain.Enums.MediaType.Unknown,
                Hints = hints,
                Pass = Domain.Enums.HydrationPass.Universe,
            }, ct);
        }
        catch (Exception ex)
        {
            return new HydrateResponse
            {
                Success = false,
                Message = $"Hydration pipeline failed: {ex.Message}",
            };
        }

        return new HydrateResponse
        {
            WikidataQid = result.WikidataQid,
            ClaimsAdded = result.TotalClaimsAdded,
            Stage1Claims = result.Stage1ClaimsAdded,
            Stage2Claims = result.Stage2ClaimsAdded,
            NeedsReview = result.NeedsReview,
            ReviewItemId = result.ReviewItemId,
            Success = true,
            Message = $"Hydrated {result.TotalClaimsAdded} claims across 2 stages"
                         + (result.WikidataQid is not null ? $" (QID: {result.WikidataQid})" : "")
                         + (result.NeedsReview ? " — needs review." : "."),
        };
    }
}
