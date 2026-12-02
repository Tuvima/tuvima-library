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
/// Reads an entity's current canonical values with who supplied each one, whether a person locked it and whether claims disagree.
/// Moved out of <c>MetadataEndpoints.cs</c> unchanged (health pass WP19).
/// </summary>
internal sealed class MetadataCanonicalReadService(
    ICanonicalValueRepository canonicalRepo,
    IMetadataClaimRepository claimRepo,
    IMediaAssetRepository assetRepo,
    IEnumerable<IExternalMetadataProvider> providers)
{
    public async Task<MetadataOutcome<List<CanonicalFieldDto>>> GetAsync(Guid entityId, CancellationToken ct)
    {
        // entityId may be a work ID (from the libraryItem) — resolve to the
        // underlying media asset ID where canonical values are stored.
        var resolvedId = entityId;
        var canonicals = await canonicalRepo.GetByEntityAsync(resolvedId, ct);
        if (canonicals.Count == 0)
        {
            // Try resolving as a work ID ? find the first media asset.
            var asset = await assetRepo.FindFirstByWorkIdAsync(resolvedId, ct);
            if (asset is not null)
            {
                resolvedId = asset.Id;
                canonicals = await canonicalRepo.GetByEntityAsync(resolvedId, ct);
            }
        }

        if (canonicals.Count == 0)
        {
            return MetadataOutcome.NotFound($"No canonical values found for entity {entityId}.");
        }

        // Load claims to determine user-lock and conflict status per field.
        var allClaims = await claimRepo.GetByEntityAsync(resolvedId, ct);
        var providerList = providers.ToList();

        var fields = canonicals.Select(cv =>
        {
            // Find the winning claim for this field.
            var fieldClaims = allClaims
                .Where(c => string.Equals(c.ClaimKey, cv.Key, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var isUserLocked = fieldClaims.Any(c => c.IsUserLocked);

            // Check for conflict: multiple claims with substantially different values.
            var distinctValues = fieldClaims
                .Select(c => c.ClaimValue)
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var isConflicted = distinctValues.Count > 1;

            // Find provider name from the winning claim's provider ID.
            string? providerName = null;
            var winningClaim = fieldClaims
                .OrderByDescending(c => c.IsUserLocked)
                .ThenByDescending(c => c.Confidence)
                .FirstOrDefault();
            if (winningClaim is not null)
            {
                var matchedProvider = providerList.FirstOrDefault(
                    p => p.ProviderId == winningClaim.ProviderId);
                providerName = matchedProvider?.Name ?? winningClaim.ProviderId.ToString();
            }

            return new CanonicalFieldDto
            {
                Key = cv.Key,
                Value = cv.Value,
                Confidence = (winningClaim?.Confidence ?? 0.0),
                ProviderName = providerName,
                IsUserLocked = isUserLocked,
                IsConflicted = isConflicted,
            };
        }).ToList();

        return fields;
    }
}
