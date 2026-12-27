using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.LocalAi;
using MediaEngine.Application.Playback;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Companion actions: a second device (for example a phone) follows where one of the caller's own devices is playing,
/// or holds a position set by hand. The profile and the companion's own device id come from the caller's claims; only
/// the caller's own profile is ever visible.
/// </summary>
public static class CompanionEndpoints
{
    public static IEndpointRouteBuilder MapCompanionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/companion")
            .WithTags("Companion")
            .AddEndpointFilter(new PlayerResourceFailureFilter());

        group.MapGet("/devices", async (
            Guid? profileId,
            ClaimsPrincipal user,
            ICompanionSessionService companion,
            CancellationToken ct) =>
        {
            var identity = PlayerEndpoints.Bind(user, profileId, null, null);
            return Results.Ok(await companion.GetDevicesAsync(identity.ProfileId, ct));
        })
        .WithName("GetCompanionDevices")
        .WithSummary("List the caller's own devices that are playing or paused right now (heard from within 45 seconds).")
        .Produces<CompanionDeviceListDto>(StatusCodes.Status200OK)
        .RequireClientScope(ClientApiScopes.QueueRead);

        group.MapGet("/session", async (
            Guid? profileId,
            string? companionDeviceId,
            ClaimsPrincipal user,
            ICompanionSessionService companion,
            CancellationToken ct) =>
        {
            try
            {
                var identity = PlayerEndpoints.Bind(user, profileId, companionDeviceId, null);
                return Results.Ok(await companion.GetSessionAsync(identity.ProfileId, identity.DeviceId, ct));
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("GetCompanionSession")
        .WithSummary("Return this device's companion choice (following a device, a manual position, or none) with the followed device's latest state.")
        .Produces<CompanionSessionDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.QueueRead);

        group.MapPut("/session/follow", async (
            CompanionFollowRequestDto request,
            ClaimsPrincipal user,
            ICompanionSessionService companion,
            CancellationToken ct) =>
        {
            try
            {
                var identity = PlayerEndpoints.Bind(user, request.ProfileId, request.CompanionDeviceId, null);
                return Results.Ok(await companion.FollowAsync(
                    request with { ProfileId = identity.ProfileId, CompanionDeviceId = identity.DeviceId }, ct));
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("FollowCompanionDevice")
        .WithSummary("Follow one of the caller's own devices from this device.")
        .Produces<CompanionSessionDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapPut("/session/manual", async (
            CompanionManualPositionRequestDto request,
            ClaimsPrincipal user,
            ICompanionSessionService companion,
            CancellationToken ct) =>
        {
            try
            {
                var identity = PlayerEndpoints.Bind(user, request.ProfileId, request.CompanionDeviceId, null);
                return Results.Ok(await companion.SetManualAsync(
                    request with { ProfileId = identity.ProfileId, CompanionDeviceId = identity.DeviceId }, ct));
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("SetCompanionManualPosition")
        .WithSummary("Hold a position set by hand, such as an episode or chapter, instead of following a device.")
        .Produces<CompanionSessionDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        group.MapGet("/context", async (
            Guid workId,
            int? chapterIndex,
            double? positionSeconds,
            Guid? profileId,
            ClaimsPrincipal user,
            IProfileRepository profiles,
            CompanionContextReadService context,
            CancellationToken ct) =>
        {
            if (workId == Guid.Empty || chapterIndex is < 0 || positionSeconds is { } seconds && (!double.IsFinite(seconds) || seconds < 0))
            {
                return ApiErrors.BadRequest("A work id is required, a chapter must be zero or more and a position must be zero or more.");
            }

            // The profile comes from the caller's claims alone. A query that names a different profile is refused, and a caller
            // with no profile claim is judged at the default protection level, so no one can read another profile's spoiler level.
            var claimed = Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var claimedId) ? claimedId : (Guid?)null;
            if (profileId is { } asked && claimed is { } own && asked != own)
            {
                return Results.Problem(
                    detail: "The companion only answers for the signed-in profile.",
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Forbidden.");
            }

            var profile = claimed is { } id ? await profiles.GetByIdAsync(id, ct) : null;
            var result = await context.GetAsync(workId, chapterIndex, positionSeconds, profile, ct);
            return result is null ? ApiErrors.NotFound($"Work '{workId}' not found.") : Results.Ok(result);
        })
        .WithName("GetCompanionContext")
        .WithSummary("Return what the companion shows for one work at one position: who is here up to that point, where else they appear, the previous episode and the Universe.")
        .Produces<CompanionContextDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.QueueRead)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPost("/lookup", async (CompanionQuestion request, ClaimsPrincipal user, HttpContext http,
            IProfileRepository profiles, CompanionContextReadService context, CancellationToken ct) =>
        {
            if (!Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var id)
                || id == Guid.Empty || request.ProfileId != id || await profiles.GetByIdAsync(id, ct) is not { } profile)
            {
                return ApiErrors.Forbidden("Use the active profile for Companion lookups.");
            }
            if (request.WorkId == Guid.Empty || string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > 180)
            {
                return ApiErrors.BadRequest("Choose a title and enter a short question.");
            }
            var current = await context.GetAsync(request.WorkId, null, null, profile, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            if (current == null)
            {
                return ApiErrors.NotFound("The requested title is unavailable.");
            }
            var services = http.RequestServices;
            var device = user.FindFirstValue(TuvimaClaimTypes.DeviceId);
            var host = services.GetService<WorldRuntimeHost>();
            var attached = device != null && host?.Attached(request, device) == true;
            if (request.WorldApproval == null && !attached)
            {
                return Results.Ok(CompanionLookup.Answer(current, request.Question));
            }

            var selected = services.GetService<WorldCompanionRuntime>() ?? (attached ? host!.Questions() : null);
            if (device != null && selected is { Enabled: true } runtime)
            {
                var resolver = services.GetRequiredService<IRequestAuthorityResolver>();
                var permissions = services.GetRequiredService<CompanionPermissions>();
                var sessions = services.GetRequiredService<ICompanionSessionService>();
                async Task<bool> Allowed(WorldReading reading, CancellationToken token)
                {
                    var actor = await resolver.ResolveAsync(http, token);
                    if (actor.ActiveProfileId != id || actor.ActiveProfileIsRestricted ||
                        !Guid.TryParse(device, out var bound) || actor.DeviceId != bound)
                    {
                        return false;
                    }
                    var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
                    var assets = new HashSet<Guid> { reading.Asset };
                    if (reading.Playback?.Mode is WorldSpoilers.Balanced or WorldSpoilers.Unrestricted)
                    {
                        foreach (var prior in (reading.Related ?? []).Take(12).Where(x => x.Confirmed))
                        {
                            assets.Add(prior.Reading.Asset);
                        }
                    }
                    foreach (var asset in assets)
                    {
                        if (await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.LibraryRead, token)
                            != CatalogueResourceAccess.Allowed)
                        {
                            return false;
                        }
                    }
                    return true;
                }
                if (request.WorldApproval == null)
                {
                    var local = CompanionLookup.Answer(current, request.Question);
                    var view = await permissions.ReadAsync(await resolver.ResolveAsync(http, ct), ct);
                    Task<CompanionSessionDto> Session(CancellationToken token) => sessions.GetSessionAsync(id, device, token);
                    return Results.Ok(local with { WorldPreview = await host!.AuthorizedPreviewAsync(request, device, view, Session, Allowed, ct) });
                }
                var answer = await runtime.LookupAsync(request, device,
                    async token => await permissions.ReadAsync(await resolver.ResolveAsync(http, token), token),
                    token => sessions.GetSessionAsync(id, device, token),
                    services.GetService<TimeProvider>() ?? TimeProvider.System, ct, Allowed);
                if (answer != null)
                {
                    return Results.Ok(new CompanionAnswer(answer.Work, "World", answer.Statement, Source: answer.Citation.Reference));
                }
            }
            return ApiErrors.NotFound("World answers are unavailable.");
        })
        .WithName("LookupCompanionCredit")
        .Produces<CompanionAnswer>()
        .RequireClientScope(ClientApiScopes.QueueRead)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapDelete("/session", async (
            Guid? profileId,
            string? companionDeviceId,
            ClaimsPrincipal user,
            ICompanionSessionService companion,
            CancellationToken ct) =>
        {
            try
            {
                var identity = PlayerEndpoints.Bind(user, profileId, companionDeviceId, null);
                await companion.ClearAsync(identity.ProfileId, identity.DeviceId, ct);
                return Results.NoContent();
            }
            catch (ArgumentException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("ClearCompanionSession")
        .WithSummary("Stop following and clear any manual position for this device.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireClientScope(ClientApiScopes.ProgressWrite);

        return app;
    }
}
