using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.WatchTogether;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Watch Together chat (watch-together spec v4, WT-WP10a): thin actions over <see cref="IWatchTogetherChatService"/>. The Engine opens and closes
/// the room on Tuvima Social and signs each member's seat ticket; chat text never passes through it. Members act only for their own active
/// profile; removing a person from chat is for an administrator. No answer carries a person's private Tuvima ID.
/// </summary>
public static class WatchTogetherChatEndpoints
{
    public static IEndpointRouteBuilder MapWatchTogetherChatEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WatchTogetherRoutes.Base).WithTags("Watch Together");

        group.MapGet("/sessions/{sessionId:guid}" + WatchTogetherChatRoutes.Chat, async (
                Guid sessionId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatService service,
                CancellationToken ct) =>
            Answer(context, await service.GetStatusAsync(await authorities.ResolveAsync(context, ct), sessionId, ct)))
            .WithName("GetWatchTogetherChatStatus")
            .WithSummary("Whether chat is available and on for a session, why not when it is not (not_in_plan, unavailable, hidden, off; hidden means the caller is not signed in with Tuvima ID, so no chat is drawn at all), the room heading and the caps. Members only.")
            .Produces<WatchTogetherChatStatusDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPost("/sessions/{sessionId:guid}" + WatchTogetherChatRoutes.Chat, async (
                Guid sessionId,
                WatchTogetherChatSwitchDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatService service,
                CancellationToken ct) =>
            Answer(context, await service.SetChatAsync(await authorities.ResolveAsync(context, ct), sessionId, request.On, ct)))
            .WithName("SetWatchTogetherChat")
            .WithSummary("Any member turns chat on or off for a session. Off closes the chat room and leaves playback alone.")
            .Produces<WatchTogetherChatStatusDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost("/sessions/{sessionId:guid}" + WatchTogetherChatRoutes.Seat, async (
                Guid sessionId,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatService service,
                CancellationToken ct) =>
            Answer(context, await service.GetSeatAsync(await authorities.ResolveAsync(context, ct), IsOutside(context), sessionId, ct)))
            .WithName("GetWatchTogetherChatSeat")
            .WithSummary("A fresh seat ticket (valid 2 minutes, used once) and the room connection address for the caller's own profile. Only for a member who may watch the title, with chat on, under a Tuvima ID.")
            .Produces<WatchTogetherChatSeatDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapGet(WatchTogetherChatRoutes.Card, async (
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatCardService cards,
                CancellationToken ct) =>
            Answer(context, await cards.GetAsync(await authorities.ResolveAsync(context, ct), ct)))
            .WithName("GetWatchTogetherChatCard")
            .WithSummary("The first-use chat card's wording (one text for every app) and whether the caller's profile has agreed to it.")
            .Produces<WatchTogetherChatCardDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireClientScope(ClientApiScopes.PlaybackRead);

        group.MapPut(WatchTogetherChatRoutes.Card, async (
                WatchTogetherChatCardAnswerDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatCardService cards,
                CancellationToken ct) =>
            Answer(context, await cards.SetAgreedAsync(await authorities.ResolveAsync(context, ct), request.Agreed, ct)))
            .WithName("SetWatchTogetherChatCard")
            .WithSummary("The caller's profile agrees to the chat card (true) or asks to see it again (false). Kept once per profile, on every device.")
            .Produces<WatchTogetherChatCardDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireClientScope(ClientApiScopes.PlaybackWrite);

        group.MapPost(WatchTogetherChatRoutes.Removals, async (
                WatchTogetherChatRemovalDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatService service,
                CancellationToken ct) =>
            AnswerNoContent(context, await service.RemoveTuvimaIdAsync(await authorities.ResolveAsync(context, ct), request.ProfileId, ct)))
            .WithName("RemoveWatchTogetherChatTuvimaId")
            .WithSummary("An administrator removes the Tuvima ID a profile sits under from this server's chat: every profile under it, in every room.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireEffectiveAdministrator();

        group.MapPost(WatchTogetherChatRoutes.RemovalsUndo, async (
                WatchTogetherChatRemovalDto request,
                HttpContext context,
                IRequestAuthorityResolver authorities,
                IWatchTogetherChatService service,
                CancellationToken ct) =>
            AnswerNoContent(context, await service.UndoRemoveTuvimaIdAsync(await authorities.ResolveAsync(context, ct), request.ProfileId, ct)))
            .WithName("UndoRemoveWatchTogetherChatTuvimaId")
            .WithSummary("An administrator lets a removed Tuvima ID back into this server's chat.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireEffectiveAdministrator();

        return app;
    }

    private static bool IsOutside(HttpContext context) =>
        ClientIngress.IsClearlyOutside(RequestIngress.CurrentForDevice(context.Request, context.Connection.RemoteIpAddress));

    private static IResult Answer<T>(HttpContext context, WatchTogetherCall<T> call) =>
        call.IsOk ? Results.Ok(call.Value) : Problem(context, call.Failure!);

    private static IResult AnswerNoContent(HttpContext context, WatchTogetherCall<bool> call) =>
        call.IsOk ? Results.NoContent() : Problem(context, call.Failure!);

    private static IResult Problem(HttpContext context, WatchTogetherFailure failure)
    {
        if (failure.RetryAfterSeconds is { } seconds)
        {
            context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return failure.Status switch
        {
            StatusCodes.Status404NotFound => ApiErrors.NotFound(failure.Message),
            StatusCodes.Status409Conflict => ApiErrors.Conflict(failure.Code, failure.Message),
            StatusCodes.Status403Forbidden => ApiErrors.Forbidden(failure.Code, failure.Message),
            StatusCodes.Status503ServiceUnavailable => ApiErrors.Problem(failure.Status, failure.Code, "Chat is unavailable.", failure.Message),
            _ => ApiErrors.BadRequest(failure.Message),
        };
    }
}
