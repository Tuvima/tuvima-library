using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Paging;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Live TV channels and the guide (spec live-tv-and-dvr WP1, WP2): rename, reorder and hide channels, find channels with no guide match, the
/// channel list for watching, and "now and next". Management is administrators only; the watching reads are for any signed-in profile and
/// never carry a stream address.
/// </summary>
public static class LiveTvChannelEndpoints
{
    private const int DefaultPage = 100;

    internal static IEndpointRouteBuilder MapLiveTvChannelEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/livetv").WithTags("Live TV");

        group.MapGet("/sources/{sourceId:guid}/channels", async (
            Guid sourceId, string? search, int? limit, int? offset, [FromServices] LiveTvChannelService channels, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            if (await sources.GetAsync(sourceId, ct).ConfigureAwait(false) is null)
            {
                return ApiErrors.NotFound("That source was not found.");
            }

            var paging = PagedRequest.From(offset, limit, DefaultPage, LiveTvChannelService.MaxPageSize);
            return Results.Ok(LiveTvContractMapper.ToResponse(await channels.ListForManagingAsync(sourceId, search, paging.Limit, paging.Offset, ct).ConfigureAwait(false)));
        })
        .WithName("ListLiveTvSourceChannels")
        .WithSummary("A source's channels for managing: hidden ones included, groups that are not ticked left out. Searchable.")
        .Produces<LiveTvChannelsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapPut("/channels", async (EditLiveTvChannelsRequest request, [FromServices] LiveTvChannelService channels, CancellationToken ct) =>
        {
            try
            {
                await channels.EditAsync(request, ct).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (LiveTvSourceException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("EditLiveTvChannels")
        .WithSummary("Renames channels and hides or shows them. A name left out keeps the name; an empty name goes back to the channel's own.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapPut("/sources/{sourceId:guid}/channels/order", async (Guid sourceId, ReorderLiveTvChannelsRequest request, [FromServices] LiveTvChannelService channels, CancellationToken ct) =>
            await channels.ReorderAsync(sourceId, request.ChannelIds, ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("That source was not found."))
        .WithName("ReorderLiveTvChannels")
        .WithSummary("Puts the listed channels first, in this order; the source's other channels follow in the order they had.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapGet("/sources/{sourceId:guid}/unmatched", async (Guid sourceId, int? limit, int? offset, [FromServices] LiveTvChannelService channels, CancellationToken ct) =>
        {
            var paging = PagedRequest.From(offset, limit, DefaultPage, LiveTvChannelService.MaxPageSize);
            return await channels.ListUnmatchedAsync(sourceId, paging.Limit, paging.Offset, ct).ConfigureAwait(false) is { } items
                ? Results.Ok(new LiveTvChannelsResponse { Total = items.Count, Items = [.. items.Select(LiveTvContractMapper.ToDto)] })
                : ApiErrors.NotFound("That source was not found.");
        })
        .WithName("ListLiveTvUnmatchedChannels")
        .WithSummary("Channels in ticked groups that the guide file had no match for, so the person can see what could not be joined.")
        .Produces<LiveTvChannelsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapGet("/channels", async (Guid? sourceId, string? search, int? limit, int? offset, [FromServices] LiveTvChannelService channels, CancellationToken ct) =>
        {
            var paging = PagedRequest.From(offset, limit, DefaultPage, LiveTvChannelService.MaxPageSize);
            return Results.Ok(LiveTvContractMapper.ToResponse(await channels.ListForWatchingAsync(sourceId, search, paging.Limit, paging.Offset, ct).ConfigureAwait(false)));
        })
        .WithName("ListLiveTvChannels")
        .WithSummary("The channels to watch, in the person's order: hidden channels, unticked groups and paused sources are left out.")
        .Produces<LiveTvChannelsResponse>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/guide/now-next", async (
            Guid? sourceId, string? search, DateTimeOffset? at, int? limit, int? offset, [FromServices] LiveTvGuideReadService guide, CancellationToken ct) =>
        {
            var paging = PagedRequest.From(offset, limit, DefaultPage, LiveTvChannelService.MaxPageSize);
            var (moment, page) = await guide.NowAndNextAsync(sourceId, search, at, paging.Limit, paging.Offset, ct).ConfigureAwait(false);
            return Results.Ok(new LiveTvNowNextResponse
            {
                At = moment,
                Total = page.Total,
                Items = [.. page.Items.Select(item => new LiveTvNowNextDto
                {
                    Channel = LiveTvContractMapper.ToDto(item.Channel),
                    Now = item.Now is null ? null : LiveTvContractMapper.ToDto(item.Now),
                    Next = item.Next is null ? null : LiveTvContractMapper.ToDto(item.Next),
                })],
            });
        })
        .WithName("GetLiveTvNowAndNext")
        .WithSummary("For a page of channels to watch, what is on now and what is next. A channel with no guide data has neither.")
        .Produces<LiveTvNowNextResponse>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        return routes;
    }
}
