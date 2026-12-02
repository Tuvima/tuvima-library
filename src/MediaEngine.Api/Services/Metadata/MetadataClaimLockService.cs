using MediaEngine.Api.Services;
using MediaEngine.Application.Services;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Contracts.Realtime;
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
/// Locks a metadata field to a value a person chose: validates the field, writes the user-locked claim and its canonical value,
/// journals it and tells the Dashboard. Moved out of <c>MetadataEndpoints.cs</c> unchanged (health pass WP19); the resource
/// check stays on the connection point, ahead of this call.
/// </summary>
internal sealed class MetadataClaimLockService(
    IMetadataClaimRepository claimRepo,
    ICanonicalValueRepository canonicalRepo,
    ITransactionJournal journal,
    IEventPublisher publisher)
{
    /// <summary>
    /// Fields that may be set via user-locked claims. Structured metadata
    /// (title, author, year, genre, series, description, etc.) must come from
    /// the provider hierarchy only. Users may only contribute personal ratings,
    /// media-type corrections, and custom collection tags.
    /// </summary>
    private static readonly HashSet<string> UserLockableFields =
        new(StringComparer.OrdinalIgnoreCase)
        {
            MetadataFieldConstants.Rating,          // User's personal rating for this title
            MetadataFieldConstants.MediaTypeField,  // User correction of detected media type (see /reclassify)
            MetadataFieldConstants.CustomTags,      // User-defined collection / labelling tags
        };

    public async Task<MetadataOutcome<LockClaimResponse>> LockAsync(LockClaimRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ClaimKey))
        {
            return MetadataOutcome.BadRequest("claim_key must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(request.ChosenValue))
        {
            return MetadataOutcome.BadRequest("chosen_value must not be empty.");
        }

        if (!UserLockableFields.Contains(request.ClaimKey))
        {
            return MetadataOutcome.BadRequest(
                $"Field '{request.ClaimKey}' cannot be user-locked. " +
                $"Only these fields accept user locks: {string.Join(", ", UserLockableFields)}. " +
                "Structured metadata (title, author, year, etc.) is resolved by the provider hierarchy.");
        }

        var lockedAt = DateTimeOffset.UtcNow;

        // 1. Insert a user-locked claim (confidence 1.0).
        var claim = new MetadataClaim
        {
            Id = Guid.NewGuid(),
            EntityId = request.EntityId,
            ProviderId = WellKnownProviders.UserManual,
            ClaimKey = request.ClaimKey,
            ClaimValue = request.ChosenValue,
            ClaimedAt = lockedAt,
            IsUserLocked = true,
        };
        await claimRepo.InsertBatchAsync([claim], ct);

        // 2. Upsert the canonical value so the Dashboard sees the change immediately.
        //    User-locked claims resolve any conflict, so is_conflicted is set to 0.
        await canonicalRepo.UpsertBatchAsync(
            [new CanonicalValue
            {
                EntityId = request.EntityId,
                Key = request.ClaimKey,
                Value = request.ChosenValue,
                LastScoredAt = lockedAt,
                IsConflicted = false,
            }],
            ct);

        // 3. Audit trail.
        journal.Log("CLAIM_USER_LOCKED", "MetadataClaim", request.EntityId);

        // 4. Broadcast so the Dashboard refreshes.
        await publisher.PublishAsync(
            SignalREvents.MetadataHarvested,
            new MetadataHarvestedEvent(
                request.EntityId,
                "user_manual",
                [request.ClaimKey]));

        return new LockClaimResponse
        {
            EntityId = request.EntityId,
            ClaimKey = request.ClaimKey,
            ChosenValue = request.ChosenValue,
            LockedAt = lockedAt,
        };
    }
}
