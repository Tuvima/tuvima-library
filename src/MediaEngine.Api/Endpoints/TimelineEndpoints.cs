using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Timeline;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Timeline API endpoints. The one route, <c>POST /timeline/{entityId}/rematch</c>, sends an entity back through the pipeline.
/// </summary>
public static class TimelineEndpoints
{
    public static IEndpointRouteBuilder MapTimelineEndpoints(this IEndpointRouteBuilder app)
    {
        var grp = app.MapGroup("/timeline").WithTags("Timeline");

        // ── POST /timeline/{entityId}/rematch ─────────────────────────────────
        grp.MapPost("/{entityId:guid}/rematch", async (
            Guid entityId,
            IEntityTimelineRepository timelineRepo,
            ICanonicalValueRepository canonicalRepo,
            IHydrationPipelineService pipeline,
            IMediaAssetRepository assetRepo,
            CancellationToken ct) =>
        {
            // Verify the entity exists
            var asset = await assetRepo.FindByIdAsync(entityId, ct);
            if (asset is null)
            {
                return ApiErrors.NotFound("Entity not found");
            }

            // Snapshot current canonicals for pre/post diff
            var beforeValues = await canonicalRepo.GetByEntityAsync(entityId, ct);

            // Resolve media type from canonical values (fallback to Unknown)
            var mediaTypeStr = beforeValues
                .FirstOrDefault(cv => string.Equals(cv.Key, "media_type", StringComparison.OrdinalIgnoreCase))
                ?.Value;
            if (!Enum.TryParse<MediaType>(mediaTypeStr, ignoreCase: true, out var mediaType))
            {
                mediaType = MediaType.Unknown;
            }

            // Record the re-match initiation event
            await timelineRepo.InsertEventAsync(new EntityEvent
            {
                EntityId = entityId,
                EntityType = "Work",
                EventType = "retail_rematched",
                Stage = 1,
                Trigger = "user_rematch",
                Detail = $"Re-match initiated by user — {beforeValues.Count} existing canonicals",
            }, ct);

            // Re-enqueue through the pipeline
            var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cv in beforeValues)
            {
                if (!string.IsNullOrWhiteSpace(cv.Value))
                {
                    hints[cv.Key] = cv.Value;
                }
            }

            await pipeline.EnqueueAsync(new HarvestRequest
            {
                EntityId = entityId,
                EntityType = EntityType.MediaAsset,
                MediaType = mediaType,
                Hints = hints,
            }, ct);

            return Results.Ok(new RematchEntityResponse(queued: true, entityId));
        })
        .WithName("RematchEntity")
        .WithSummary("Re-matches an entity through the full pipeline.")
        .Produces<RematchEntityResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataMatch)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.MetadataMatch);

        return app;
    }
}
