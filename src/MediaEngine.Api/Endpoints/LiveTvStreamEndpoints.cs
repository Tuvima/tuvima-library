using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Watching Live TV (spec live-tv-and-dvr WP3): start a channel as a live stream that goes through the playback decision ladder, keep it
/// alive while paused, stop it, and read the stream's pieces. A stream's pieces are served under a short-lived grant like adaptive video (the
/// pieces are read from the adaptive video route), so a player needs no sign-in header. The address of a channel is never returned. The logic is in <c>MediaEngine.Application.LiveTv</c>; these only
/// map requests and answers.
/// </summary>
public static class LiveTvStreamEndpoints
{
    internal static IEndpointRouteBuilder MapLiveTvStreamEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/livetv").WithTags("Live TV");

        group.MapPost("/streams", async (
            StartLiveStreamRequest request,
            HttpContext http,
            ClaimsPrincipal user,
            [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvStreamPlanner planner,
            [FromServices] LiveStreamService streams,
            [FromServices] HlsAccessGrantService grants,
            CancellationToken ct) =>
        {
            LiveTvCaller? caller = null;
            try
            {
                var authority = await authorities.ResolveAsync(http, ct).ConfigureAwait(false);
                caller = await callers.FromAuthorityAsync(authority, ct).ConfigureAwait(false);
                var decide = await planner.PrepareAsync(http, user, request, ct).ConfigureAwait(false);
                var stream = await streams.StartAsync(caller, request.ChannelId, decide, ct).ConfigureAwait(false);
                if (!TryAttachGrant(stream, authority, user, grants))
                {
                    await streams.StopAsync(stream.Id, caller, CancellationToken.None).ConfigureAwait(false);
                    return ApiErrors.Forbidden("This sign-in cannot open a live stream. Sign in again and retry.");
                }

                return Results.Ok(stream);
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal, caller);
            }
        })
        .WithName("StartLiveTvStream")
        .WithSummary("Starts a channel as a live stream for the caller. A start through the playback ladder; refused with the tuners busy sentence and what is using them when no stream is free.")
        .Produces<LiveTvStreamDto>(StatusCodes.Status200OK)
        .Produces<LiveTvBusyResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/streams/{streamId:guid}", async (
            Guid streamId,
            HttpContext http,
            ClaimsPrincipal user,
            [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveStreamService streams,
            [FromServices] HlsAccessGrantService grants,
            CancellationToken ct) =>
        {
            try
            {
                var authority = await authorities.ResolveAsync(http, ct).ConfigureAwait(false);
                var caller = await callers.FromAuthorityAsync(authority, ct).ConfigureAwait(false);
                if (await streams.GetAsync(streamId, caller, ct).ConfigureAwait(false) is not { } stream)
                {
                    return ApiErrors.NotFound("That live stream was not found.");
                }

                return TryAttachGrant(stream, authority, user, grants)
                    ? Results.Ok(stream)
                    : ApiErrors.Forbidden("This sign-in cannot open a live stream. Sign in again and retry.");
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("GetLiveTvStream")
        .WithSummary("The state of a live stream the caller owns: live or ended, how far back they can rewind, what is on now and next, and a fresh playlist address.")
        .Produces<LiveTvStreamDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapPost("/streams/{streamId:guid}/keepalive", async (
            Guid streamId,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveStreamService streams,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                return streams.KeepAlive(streamId, caller) ? Results.NoContent() : ApiErrors.NotFound("That live stream was not found.");
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("KeepLiveTvStreamAlive")
        .WithSummary("A player says it is still there (paused, for instance), so the stream is not ended as idle.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapDelete("/streams/{streamId:guid}", async (
            Guid streamId,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveStreamService streams,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                return await streams.StopAsync(streamId, caller, ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("That live stream was not found.");
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("StopLiveTvStream")
        .WithSummary("Ends a live stream and frees its tuner. A person ends their own; an administrator may end anyone's.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/tuners", async (
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveStreamService streams,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                var status = await streams.TunerStatusAsync(ct).ConfigureAwait(false);
                return Results.Ok(new LiveTvTunerStatusResponse
                {
                    Items =
                    [
                        .. status.Select(item => new LiveTvTunerStatusDto
                        {
                            SourceId = item.Source.Id,
                            SourceName = item.Source.Name,
                            Limit = Math.Max(1, item.Source.MaxStreams),
                            InUse = [.. item.InUse.Select(use => LiveTvEndpointResults.ToDto(use, caller))],
                        }),
                    ],
                });
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("GetLiveTvTunerStatus")
        .WithSummary("How many streams each source allows and what is using them now (who is watching, what is recording), so a person can choose to stop one.")
        .Produces<LiveTvTunerStatusResponse>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        return routes;
    }

    /// <summary>
    /// Puts the playlist address on a stream that is still running. The grant ties the pieces to the person who started it; the channel stands
    /// where a video's file would, and the stream's id where its package would.
    /// </summary>
    private static bool TryAttachGrant(LiveTvStreamDto stream, RequestAuthority authority, ClaimsPrincipal user, HlsAccessGrantService grants)
    {
        if (stream.State is not (LiveTvStreamStates.Live or LiveTvStreamStates.Starting))
        {
            return true;
        }

        try
        {
            var tokenId = PlaybackEndpoints.ClaimGuid(user, TuvimaClaimTypes.TokenId);
            var scopes = user.FindAll(TuvimaClaimTypes.Scope).Select(claim => claim.Value).ToArray();
            var grant = grants.Create(stream.ChannelId, stream.Id, authority, tokenId, scopes);
            stream.HlsUrl = $"/stream/hls/{Uri.EscapeDataString(grant.Value)}/{stream.Id:D}/{ILiveStreamPackager.PlaylistName}";
            stream.ExpiresAt = grant.ExpiresAt;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // The caller's sign-in cannot carry a grant (no revocable session); the endpoint answers with a plain refusal.
            return false;
        }
    }

    /// <summary>
    /// Serves the playlist or one piece of a live stream to the person who owns it (or an administrator). The pieces ride the adaptive video
    /// route, <c>/stream/hls/{grant}/{id}/...</c>: the grant there already ties a request to the person who started the stream, so Live TV adds
    /// no public route of its own. Returns false when the id is not a live stream of this person, so the caller carries on as for a video.
    /// </summary>
    internal static async Task<bool> TryServePieceAsync(
        HttpContext context, RequestAuthority authority, LiveStreamService streams, Guid streamId, string? resourcePath, CancellationToken ct)
    {
        if (LiveTvCallerResolver.ForPiece(authority) is not { } caller || !streams.CanAccess(streamId, caller))
        {
            return false;
        }

        await using var piece = streams.OpenResource(streamId, resourcePath ?? string.Empty);
        if (piece is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return true;
        }

        context.Response.ContentType = Path.GetExtension(piece.Name).ToLowerInvariant() switch
        {
            ".m3u8" => "application/vnd.apple.mpegurl",
            ".ts" => "video/mp2t",
            _ => "video/mp4",
        };
        context.Response.ContentLength = piece.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await piece.CopyToAsync(context.Response.Body, ct).ConfigureAwait(false);
        }

        return true;
    }
}
