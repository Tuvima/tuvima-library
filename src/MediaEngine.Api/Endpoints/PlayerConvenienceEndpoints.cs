using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.Playback;
using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The player conveniences (spec player-conveniences): the "Skipping and skip lengths" list, what a person chose for one show, a file's
/// subtitle timing nudge with automatic sync, and the person's own track names. Every read and change belongs to the caller's own active
/// profile, taken from the claim and never from the request, and to a file the caller may play.
/// </summary>
public static class PlayerConvenienceEndpoints
{
    public static IEndpointRouteBuilder MapPlayerConvenienceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/playback").WithTags("Playback");

        // The one list of the person's own skipping choices, drawn by every client (spec player-conveniences D8).
        group.MapGet("/conveniences/options", async (
            ClaimsPrincipal user,
            [FromServices] IUserPlaybackSettingsService settings,
            CancellationToken ct) =>
            ProfileId(user) is { } profileId
                ? Results.Ok(PlayerConvenienceOptionCatalog.Build((await settings.GetAsync(profileId, ct).ConfigureAwait(false)).Watching))
                : Results.Ok(PlayerConvenienceOptionCatalog.Build(null)))
        .WithName("GetPlayerConvenienceOptions")
        .WithSummary("Return the Skipping and skip lengths list with this person's saved values.")
        .Produces<VideoPlaybackOptionsDto>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPut("/conveniences/options", async (
            SetVideoOptionRequest request,
            ClaimsPrincipal user,
            [FromServices] IUserPlaybackSettingsService settings,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return ApiErrors.Forbidden("A signed-in profile is required to change this.");
            }

            if (!PlayerConvenienceOptionCatalog.IsOption(request.Id))
            {
                return ApiErrors.BadRequest("That is not a Skipping and skip lengths option.");
            }

            var current = await settings.GetAsync(profileId, ct).ConfigureAwait(false);
            if (!PlayerConvenienceOptionCatalog.TryApply(current.Watching, request.Id, request.Value))
            {
                return ApiErrors.BadRequest("That is not a choice this option offers.");
            }

            var saved = await settings.UpdateAsync(profileId, current, ct).ConfigureAwait(false);
            return Results.Ok(PlayerConvenienceOptionCatalog.Build(saved.Watching));
        })
        .WithName("SetPlayerConvenienceOption")
        .WithSummary("Save one Skipping and skip lengths option for this person.")
        .Produces<VideoPlaybackOptionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet("/{assetId:guid}/conveniences", async (
            Guid assetId,
            ClaimsPrincipal user,
            [FromServices] IUserPlaybackSettingsService settings,
            [FromServices] PlayerConvenienceService service,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return ApiErrors.Forbidden("A signed-in profile is required.");
            }

            var saved = await settings.GetAsync(profileId, ct).ConfigureAwait(false);
            return Results.Ok(await service.GetAsync(profileId, assetId, saved, ct).ConfigureAwait(false));
        })
        .WithName("GetPlaybackConveniences")
        .WithSummary("Return the language to start with, the subtitle look and nudge, the auto-skip choices and the track names for this person and file.")
        .Produces<PlaybackConveniencesDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapPut("/{assetId:guid}/conveniences/show-choice", async (
            Guid assetId,
            SaveShowPlaybackChoiceRequest request,
            ClaimsPrincipal user,
            [FromServices] PlayerConvenienceService service,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return ApiErrors.Forbidden("A signed-in profile is required.");
            }

            var (saved, problem) = await service.SaveShowChoiceAsync(profileId, assetId, request, ct).ConfigureAwait(false);
            return saved is not null ? Results.Ok(saved) : ApiErrors.BadRequest(problem ?? "The choice could not be saved.");
        })
        .WithName("SavePlaybackShowChoice")
        .WithSummary("Use these languages (and optionally this subtitle look) for the whole show this file belongs to, for the active profile.")
        .Produces<ShowPlaybackChoiceDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapDelete("/{assetId:guid}/conveniences/show-choice", async (
            Guid assetId,
            ClaimsPrincipal user,
            [FromServices] PlayerConvenienceService service,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return ApiErrors.Forbidden("A signed-in profile is required.");
            }

            return await service.ClearShowChoiceAsync(profileId, assetId, ct).ConfigureAwait(false)
                ? Results.NoContent()
                : ApiErrors.NotFound("This show has no saved choice.");
        })
        .WithName("ClearPlaybackShowChoice")
        .WithSummary("Put this show back to the active profile's own language and subtitle choices.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapPut("/{assetId:guid}/conveniences/subtitle-offset", async (
            Guid assetId,
            SetSubtitleOffsetRequest request,
            ClaimsPrincipal user,
            [FromServices] PlayerConvenienceService service,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return ApiErrors.Forbidden("A signed-in profile is required.");
            }

            var (saved, problem) = await service.SetSubtitleOffsetAsync(profileId, assetId, request.OffsetSeconds, ct).ConfigureAwait(false);
            return saved is not null ? Results.Ok(saved) : ApiErrors.BadRequest(problem ?? "The nudge could not be saved.");
        })
        .WithName("SetSubtitleOffset")
        .WithSummary("Nudge this file's subtitles earlier or later for the active profile, in 0.1 second steps. 0 puts them back. The subtitle file is never changed.")
        .Produces<SubtitleOffsetDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapPost("/{assetId:guid}/conveniences/subtitle-sync", async (
            Guid assetId,
            SubtitleSyncRequest request,
            ClaimsPrincipal user,
            [FromServices] PlayerConvenienceService service,
            CancellationToken ct) =>
            ProfileId(user) is { } profileId
                ? Results.Ok(await service.SyncSubtitleAsync(profileId, assetId, request, ct).ConfigureAwait(false))
                : ApiErrors.Forbidden("A signed-in profile is required."))
        .WithName("SyncSubtitles")
        .WithSummary("Line one of this file's subtitles up against a second one. When they clearly agree the result is saved as the nudge; otherwise nothing is saved and the answer says so.")
        .Produces<SubtitleSyncResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        group.MapPut("/{assetId:guid}/conveniences/track-name", async (
            Guid assetId,
            SetTrackNameRequest request,
            ClaimsPrincipal user,
            [FromServices] PlayerConvenienceService service,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return ApiErrors.Forbidden("A signed-in profile is required.");
            }

            return await service.SetTrackNameAsync(profileId, assetId, request, ct).ConfigureAwait(false) is { } problem
                ? ApiErrors.BadRequest(problem)
                : Results.NoContent();
        })
        .WithName("SetPlaybackTrackName")
        .WithSummary("Give one audio or subtitle track of this file your own name; a blank name puts the Engine's words back. Kept for the active profile only and never written into the file.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireClientScope(ClientApiScopes.PlaybackWrite)
        .RequireCatalogueAssetAccess(ApplicationPermissionIds.PlaybackRead);

        return app;
    }

    private static Guid? ProfileId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var value) && value != Guid.Empty ? value : null;
}
