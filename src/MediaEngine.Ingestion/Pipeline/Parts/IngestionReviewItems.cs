using MediaEngine.Contracts.Realtime;
using MediaEngine.Domain;
using MediaEngine.Domain.Aggregates;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Constants;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Ingestion;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Ingestion.Detection;
using MediaEngine.Ingestion.Models;
using MediaEngine.Ingestion.Services;
using MediaEngine.Intelligence.Contracts;
using MediaEngine.Intelligence.Models;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using static MediaEngine.Ingestion.Pipeline.IngestionConstants;

namespace MediaEngine.Ingestion.Pipeline;

/// <summary>Raises the Needs Review items the pipeline asks for: low confidence, an unclear media type, or a disagreement in the metadata.</summary>
public sealed class IngestionReviewItems
{
    private readonly IReviewQueueRepository _reviewRepo;
    private readonly OrganizeStageDependencies _organizeStageDependencies;
    private readonly IngestionVaultGuard _vaultGuard;
    private readonly ILogger<IngestionEngine> _logger;

    public IngestionReviewItems(
        IReviewQueueRepository reviewRepo,
        OrganizeStageDependencies organizeStageDependencies,
        IngestionVaultGuard vaultGuard,
        ILogger<IngestionEngine> logger)
    {
        _reviewRepo = reviewRepo;
        _organizeStageDependencies = organizeStageDependencies;
        _vaultGuard = vaultGuard;
        _logger = logger;
    }

    /// <summary>
    /// Creates a review queue entry from the ingestion pipeline. Used when the
    /// confidence gate blocks organization or when the file would be placed in
    /// the "Other" category.
    /// </summary>
    internal async Task CreateIngestionReviewItemAsync(
        Guid entityId,
        string trigger,
        double confidence,
        string detail,
        CancellationToken ct)
    {
        // A Vault file never enters Needs Review (Videos spec D32): a doubtful one simply stays Unmatched.
        if (await _vaultGuard.IsVaultEntityAsync(entityId, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_organizeStageDependencies.StageOutcomeFactory is not null)
            {
                await _organizeStageDependencies.StageOutcomeFactory.CreateProvisionalAsync(
                    entityId,
                    trigger,
                    confidence,
                    detail,
                    ct).ConfigureAwait(false);
                return;
            }

            // Check if a pending review item already exists for this entity
            // (the hydration pipeline may also create one asynchronously).
            var existing = await _reviewRepo.GetByEntityAsync(entityId, ct)
                .ConfigureAwait(false);

            if (existing.Any(r => r.Status == Domain.Constants.ReviewStatus.Pending
                                  && r.Trigger == trigger))
            {
                _logger.LogDebug(
                    "Review item '{Trigger}' already exists for entity {Id} — skipping duplicate.",
                    trigger, entityId);
                return;
            }

            var entry = new ReviewQueueEntry
            {
                Id = Guid.NewGuid(),
                EntityId = entityId,
                EntityType = "MediaAsset",
                Trigger = trigger,
                ConfidenceScore = confidence,
                Detail = detail,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            await _reviewRepo.InsertAsync(entry, ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Hidden provisional review item parked for entity {Id}: {Trigger} — {Detail}",
                entityId, trigger, detail);
        }
        catch (Exception ex)
        {
            // Review item creation failure must not abort the ingestion pipeline.
            _logger.LogWarning(ex,
                "Failed to create review item for entity {Id}", entityId);
        }
    }

    /// <summary>
    /// Creates an <see cref="ReviewTrigger.AmbiguousMediaType"/> review queue entry
    /// with the full list of media type candidates serialized as JSON.
    /// </summary>
    internal async Task CreateAmbiguousMediaTypeReviewItemAsync(
        Guid entityId,
        double confidence,
        string candidatesJson,
        string detail,
        CancellationToken ct)
    {
        if (await _vaultGuard.IsVaultEntityAsync(entityId, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_organizeStageDependencies.StageOutcomeFactory is not null)
            {
                await _organizeStageDependencies.StageOutcomeFactory.CreateProvisionalAsync(
                    entityId,
                    ReviewTrigger.AmbiguousMediaType,
                    confidence,
                    detail,
                    ct,
                    candidatesJson: candidatesJson).ConfigureAwait(false);
                return;
            }

            var existing = await _reviewRepo.GetByEntityAsync(entityId, ct)
                .ConfigureAwait(false);

            if (existing.Any(r => r.Status == Domain.Constants.ReviewStatus.Pending
                                  && r.Trigger == ReviewTrigger.AmbiguousMediaType))
            {
                _logger.LogDebug(
                    "AmbiguousMediaType review item already exists for entity {Id} — skipping.",
                    entityId);
                return;
            }

            var entry = new ReviewQueueEntry
            {
                Id = Guid.NewGuid(),
                EntityId = entityId,
                EntityType = "MediaAsset",
                Trigger = ReviewTrigger.AmbiguousMediaType,
                ConfidenceScore = confidence,
                CandidatesJson = candidatesJson,
                Detail = detail,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            await _reviewRepo.InsertAsync(entry, ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Hidden AmbiguousMediaType review item parked for entity {Id}: {Detail}",
                entityId, detail);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to create AmbiguousMediaType review item for entity {Id}", entityId);
        }
    }

    /// <summary>
    /// Creates a <see cref="ReviewTrigger.MetadataConflict"/> review queue entry
    /// when the scoring engine detects conflicting canonical values. The file still
    /// organises with the best guess — conflicts don't block the confidence gate.
    /// </summary>
    internal async Task CreateMetadataConflictReviewItemAsync(
        Guid entityId,
        double confidence,
        List<string> conflictedFields,
        CancellationToken ct)
    {
        if (await _vaultGuard.IsVaultEntityAsync(entityId, ct).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var detail = $"Conflicting metadata: {string.Join(", ", conflictedFields)}";
            if (_organizeStageDependencies.StageOutcomeFactory is not null)
            {
                await _organizeStageDependencies.StageOutcomeFactory.CreateProvisionalAsync(
                    entityId,
                    ReviewTrigger.MetadataConflict,
                    confidence,
                    detail,
                    ct).ConfigureAwait(false);
                return;
            }

            var existing = await _reviewRepo.GetByEntityAsync(entityId, ct)
                .ConfigureAwait(false);

            if (existing.Any(r => r.Status == Domain.Constants.ReviewStatus.Pending
                                  && r.Trigger == ReviewTrigger.MetadataConflict))
            {
                _logger.LogDebug(
                    "MetadataConflict review item already exists for entity {Id} — skipping.",
                    entityId);
                return;
            }

            var entry = new ReviewQueueEntry
            {
                Id = Guid.NewGuid(),
                EntityId = entityId,
                EntityType = "MediaAsset",
                Trigger = ReviewTrigger.MetadataConflict,
                ConfidenceScore = confidence,
                Detail = detail,
                CreatedAt = DateTimeOffset.UtcNow,
            };

            await _reviewRepo.InsertAsync(entry, ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Hidden MetadataConflict review item parked for entity {Id}: {Detail}",
                entityId, detail);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to create MetadataConflict review item for entity {Id}", entityId);
        }
    }
}
