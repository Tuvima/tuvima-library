using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.WatchTogether;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Watch Together (watch-together spec v1): thin actions over <see cref="IWatchTogetherService"/>. Every action acts for the signed-in
/// person's own active profile and never for anyone else. A room's video is never relayed: each member streams from this Engine with the
/// ordinary playback actions.
/// </summary>
public static class WatchTogetherEndpoints
{
    public static IEndpointRouteBuilder MapWatchTogetherEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WatchTogetherRoutes.Base).WithTags("Watch Together");

        group.MapGet("/invitees", async (
                Guid assetId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.InviteesAsync(await authorities.ResolveAsync(context, ct), IsOutside(context), assetId, ct)))
            .WithName("ListWatchTogetherInvitees")
            .WithSummary("List the people the caller could invite to watch one title together: profiles that may watch it, allow invites and (for a Kid's profile) have a parent's yes.")
            .Produces<WatchTogetherInviteeListDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapGet("/estimate", (int? height, int? people) =>
                Results.Ok(WatchTogetherBandwidthEstimator.Estimate(height, people)))
            .WithName("GetWatchTogetherBandwidthEstimate")
            .WithSummary("The plain estimate shown to a host before inviting away friends, such as \"About 4 Mbps per person at 1080p\".")
            .Produces<WatchTogetherBandwidthEstimateDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPost("/sessions", async (
                WatchTogetherStartRequestDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.StartAsync(await authorities.ResolveAsync(context, ct), IsOutside(context), request, ct)))
            .WithName("StartWatchTogetherSession")
            .WithSummary("Start a Watch Together room for one title with the caller as host, and invite the people named.")
            .Produces<WatchTogetherStartResultDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet("/sessions/{sessionId:guid}", async (
                Guid sessionId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(service.Get(await authorities.ResolveAsync(context, ct), sessionId)))
            .WithName("GetWatchTogetherSession")
            .WithSummary("The room as a member sees it (members only). Apps that cannot hold the live channel poll this and the report action.")
            .Produces<WatchTogetherSessionDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPost("/sessions/{sessionId:guid}/invite", async (
                Guid sessionId,
                WatchTogetherInviteRequestDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.InviteAsync(await authorities.ResolveAsync(context, ct), sessionId, request, ct)))
            .WithName("InviteToWatchTogetherSession")
            .WithSummary("Invite more people to a room the caller is in (the host only, in a host-only room).")
            .Produces<WatchTogetherInviteResultDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/sessions/{sessionId:guid}/join", async (
                Guid sessionId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.JoinAsync(await authorities.ResolveAsync(context, ct), IsOutside(context), sessionId, ct)))
            .WithName("JoinWatchTogetherSession")
            .WithSummary("Join a room the caller was invited to. Refused with a plain reason when the profile may not watch the title, is a Kid's profile without a parent's yes, or is away without being set up for it.")
            .Produces<WatchTogetherSessionDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/sessions/{sessionId:guid}/decline", async (
                Guid sessionId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service) =>
            AnswerNoContent(service.Decline(await authorities.ResolveAsync(context, context.RequestAborted), sessionId)))
            .WithName("DeclineWatchTogetherInvite")
            .WithSummary("Turn down an invitation.")
            .Produces(StatusCodes.Status204NoContent)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/sessions/{sessionId:guid}/leave", async (
                Guid sessionId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service) =>
            AnswerNoContent(service.Leave(await authorities.ResolveAsync(context, context.RequestAborted), sessionId)))
            .WithName("LeaveWatchTogetherSession")
            .WithSummary("Leave a room. It carries on, or ends by the rules in the spec (nobody left, or the host left a host-only room).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/sessions/{sessionId:guid}/control", async (
                Guid sessionId,
                WatchTogetherControlRequestDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.ControlAsync(await authorities.ResolveAsync(context, ct), sessionId, request, ct)))
            .WithName("ControlWatchTogetherSession")
            .WithSummary("Play, pause, seek, change speed or change the title for everyone. Any member may, unless the room is host-only; the room records who did it.")
            .Produces<WatchTogetherSessionDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/sessions/{sessionId:guid}/report", async (
                Guid sessionId,
                WatchTogetherReportDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service) =>
            Answer(service.Report(await authorities.ResolveAsync(context, context.RequestAborted), sessionId, request)))
            .WithName("ReportWatchTogetherPosition")
            .WithSummary("A member's player reports its position every couple of seconds; the answer says what to do to stay within about 1.5 seconds of the room.")
            .Produces<WatchTogetherSyncAdviceDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet("/invites", async (
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service) =>
            Answer(service.Invites(await authorities.ResolveAsync(context, context.RequestAborted))))
            .WithName("ListWatchTogetherInvites")
            .WithSummary("Invitations waiting for the caller. Apps with no live channel (TV, Roku) show these on start and when they poll.")
            .Produces<WatchTogetherInviteListDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapGet("/settings", async (
                Guid? profileId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.GetSettingsAsync(await authorities.ResolveAsync(context, ct), profileId, ct)))
            .WithName("GetWatchTogetherSettings")
            .WithSummary("The caller's Watch Together settings (or, for a parent or administrator, another profile's).")
            .Produces<WatchTogetherSettingsDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPut("/settings/{profileId:guid}", async (
                Guid profileId,
                WatchTogetherSettingsUpdateDto update,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherService service,
                CancellationToken ct) =>
            Answer(await service.UpdateSettingsAsync(await authorities.ResolveAsync(context, ct), profileId, update, ct)))
            .WithName("UpdateWatchTogetherSettings")
            .WithSummary("Change \"allow invites\" (the person, or a parent) or \"a Kid's profile may join\" (a parent only).")
            .Produces<WatchTogetherSettingsDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        return app;
    }

    /// <summary>The place the request came from, judged the way every other action judges it: forwarded, unknown or marked outside all count as away.</summary>
    private static bool IsOutside(HttpContext context) =>
        ClientIngress.IsClearlyOutside(RequestIngress.CurrentForDevice(context.Request, context.Connection.RemoteIpAddress));

    private static IResult Answer<T>(WatchTogetherCall<T> call) =>
        call.IsOk ? Results.Ok(call.Value) : Problem(call.Failure!);

    private static IResult AnswerNoContent(WatchTogetherCall<bool> call) =>
        call.IsOk ? Results.NoContent() : Problem(call.Failure!);

    private static IResult Problem(WatchTogetherFailure failure) => failure.Status switch
    {
        StatusCodes.Status404NotFound => ApiErrors.NotFound(failure.Message),
        StatusCodes.Status409Conflict => ApiErrors.Conflict(failure.Code, failure.Message),
        StatusCodes.Status403Forbidden => ApiErrors.Forbidden(failure.Code, failure.Message),
        _ => ApiErrors.BadRequest(failure.Message),
    };
}
