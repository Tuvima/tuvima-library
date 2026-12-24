using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Services;

namespace MediaEngine.Api.Endpoints;

public static partial class MetadataEndpoints
{
    private static void MapMusicTagReview(RouteGroupBuilder group)
    {
        group.MapGet("/music-tags/{entityId:guid}", async (
            Guid entityId, HttpContext context, IRequestAuthorityResolver authorities,
            CatalogueResourceAuthorizationService resources, IWorkRepository works,
            IMediaAssetRepository assets, WriteBackService writer, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            var profile = (await authorities.ResolveAsync(context, ct)).ActiveProfileId;
            var files = new List<MusicTagFileDto>();
            var seen = new HashSet<Guid>();
            var children = await works.GetDirectChildrenAsync(entityId, ct);
            foreach (var work in children.Where(child => !child.IsCatalogOnly).Select(child => child.WorkId).Prepend(entityId))
            {
                var allowed = await resources.GetAuthorizedAssetIdsForWorkAsync(
                    context, work, profile, ApplicationPermissionIds.MetadataRead, ct);
                foreach (var assetId in allowed)
                {
                    if (seen.Add(assetId) && await writer.PreviewMusicTagsAsync(assetId, ct) is { } file)
                    {
                        files.Add(file);
                    }
                }
            }

            var copies = new List<MusicCopyDto>();
            foreach (var matches in files.GroupBy(MusicCopyEvidence.Key))
            {
                if (matches.Key is not { } key)
                {
                    continue;
                }

                var first = matches.First().AssetId;
                foreach (var other in matches.Skip(1))
                {
                    var choice = profile is { } owner
                        ? await assets.GetMusicCopyDecisionAsync(owner, first, other.AssetId, key, ct) : null;
                    copies.Add(new MusicCopyDto(first, other.AssetId, key.Split('/')[0], choice));
                }
            }
            return Results.Ok(new MusicTagReviewDto(files, copies, profile.HasValue));
        })
        .WithName("PreviewMusicTags")
        .Produces<MusicTagReviewDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead, "Work", "entityId");

        group.MapPost("/assets/{assetId:guid}/music-tags", async (
            Guid assetId, MusicTagApprovalDto request, WriteBackService writer,
            IFileWriteQueue queue, CancellationToken ct) =>
        {
            var current = await writer.PreviewMusicTagsAsync(assetId, ct);
            if (current?.Revision is null || current.Revision != request.Revision)
            {
                return Results.Ok(new MusicTagResultDto(false));
            }
            return Results.Ok(new MusicTagResultDto(await queue.TryQueueMusicReviewAsync(assetId, current.Revision, ct)));
        })
        .WithName("ApproveMusicTags")
        .Produces<MusicTagResultDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapPost("/assets/{assetId:guid}/music-copy", async (
            Guid assetId, MusicCopyChoiceDto request, HttpContext context, IRequestAuthorityResolver authorities,
            CatalogueResourceAuthorizationService resources, IMediaAssetRepository assets, WriteBackService writer, CancellationToken ct) =>
        {
            var profile = (await authorities.ResolveAsync(context, ct)).ActiveProfileId;
            if (profile is null || request.OtherAssetId == assetId
                || request.Decision is not ("keep" or "alternate" or "ignore" or "clear"))
            {
                return ApiErrors.BadRequest("An active profile, two different files and a review decision are required.");
            }
            if (await resources.EvaluateAssetAsync(context, request.OtherAssetId, ApplicationPermissionIds.MetadataWrite, ct)
                != CatalogueResourceAccess.Allowed)
            {
                return ApiErrors.NotFound("Copy unavailable.");
            }
            var first = await writer.PreviewMusicTagsAsync(assetId, ct);
            var second = await writer.PreviewMusicTagsAsync(request.OtherAssetId, ct);
            if (first is null || second is null || MusicCopyEvidence.Key(first) is not { } key || MusicCopyEvidence.Key(second) != key)
            {
                return Results.Ok(new MusicTagResultDto(false));
            }
            await assets.SetMusicCopyDecisionAsync(profile.Value, assetId, request.OtherAssetId, key, request.Decision, ct);
            return Results.Ok(new MusicTagResultDto(true));
        })
        .WithName("ClassifyMusicCopy")
        .Produces<MusicTagResultDto>()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.MetadataWrite);
    }
}
