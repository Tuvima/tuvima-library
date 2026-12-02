using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Paging;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Live TV sources (spec live-tv-and-dvr WP1, WP1b): finding and confirming a network tuner, adding an IPTV provider, choosing its groups, the
/// refresh and the stream limit. Administrators only; Live TV setup stays on the desktop. A provider's address is stored encrypted and never
/// returned. The logic is in <c>Services/LiveTv</c>; these only map requests and answers.
/// </summary>
public static class LiveTvEndpoints
{
    private const int DefaultGroupPage = 100;
    private const int MaxGroupPage = 500;

    internal static IEndpointRouteBuilder MapLiveTvEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/livetv").WithTags("Live TV");

        group.MapGet("/status", async ([FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            var count = await sources.CountAsync(ct).ConfigureAwait(false);
            return Results.Ok(new LiveTvStatusDto { HasSources = count > 0, SourceCount = count });
        })
        .WithName("GetLiveTvStatus")
        .WithSummary("Whether any Live TV source has been added. Live TV appears in Watch only when one has.")
        .Produces<LiveTvStatusDto>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/sources", async ([FromServices] LiveTvSourceService sources, CancellationToken ct) =>
            Results.Ok(new LiveTvSourcesResponse { Items = [.. (await sources.ListAsync(ct).ConfigureAwait(false)).Select(LiveTvContractMapper.ToDto)] }))
        .WithName("ListLiveTvSources")
        .WithSummary("Every Live TV source with its channel counts, schedule and the plain note about its last refresh.")
        .Produces<LiveTvSourcesResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPost("/tuners/discover", async (DiscoverTunersRequest? request, [FromServices] TunerDiscoveryService discovery, CancellationToken ct) =>
        {
            var result = await discovery.DiscoverAsync(request?.Address, ct).ConfigureAwait(false);
            return Results.Ok(new DiscoverTunersResponse { Tuners = [.. result.Tuners.Select(LiveTvContractMapper.ToDto)], Note = result.Note });
        })
        .WithName("DiscoverLiveTvTuners")
        .WithSummary("Looks for network tuners on the home network (or asks one typed address). Nothing is saved and nothing goes outside the home network.")
        .Produces<DiscoverTunersResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPost("/tuners/confirm", async (ConfirmTunerRequest request, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            try
            {
                var view = await sources.ConfirmTunerAsync(request.Address, request.Name, ct).ConfigureAwait(false);
                return Results.Ok(LiveTvContractMapper.ToDto(view));
            }
            catch (LiveTvSourceException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("ConfirmLiveTvTuner")
        .WithSummary("Adds a network tuner a person confirmed and queues reading its channels. The box is asked again; only its address is taken from the request.")
        .Produces<LiveTvSourceDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapGet("/usb-tuners", ([FromServices] UsbTunerService usb) => Results.Ok(usb.Scan()))
        .WithName("ListLiveTvUsbTuners")
        .WithSummary("The USB tuners Library supports on this operating system and the ones the computer sees now.")
        .Produces<UsbTunersResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPost("/sources/iptv", async (AddIptvSourceRequest request, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            try
            {
                var view = await sources.AddIptvAsync(request, ct).ConfigureAwait(false);
                return Results.Ok(LiveTvContractMapper.ToDto(view));
            }
            catch (LiveTvSourceException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("AddLiveTvIptvSource")
        .WithSummary("Adds an IPTV source from a playlist (and optionally a guide), each an address or a file. The locations are stored encrypted and never returned. Queues reading the channels.")
        .Produces<LiveTvSourceDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministratorInPerson();

        group.MapGet("/sources/{sourceId:guid}", async (Guid sourceId, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
            await sources.GetAsync(sourceId, ct).ConfigureAwait(false) is { } view
                ? Results.Ok(LiveTvContractMapper.ToDto(view))
                : ApiErrors.NotFound("That source was not found."))
        .WithName("GetLiveTvSource")
        .WithSummary("One Live TV source.")
        .Produces<LiveTvSourceDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapPut("/sources/{sourceId:guid}", async (Guid sourceId, UpdateLiveTvSourceRequest request, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            try
            {
                return await sources.UpdateAsync(sourceId, request, ct).ConfigureAwait(false) is { } view
                    ? Results.Ok(LiveTvContractMapper.ToDto(view))
                    : ApiErrors.NotFound("That source was not found.");
            }
            catch (LiveTvSourceException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithName("UpdateLiveTvSource")
        .WithSummary("Changes a source's name, whether it is paused, its streams at once, its refresh schedule, or its playlist and guide locations. Parts left out keep their value.")
        .Produces<LiveTvSourceDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministratorInPerson();

        group.MapDelete("/sources/{sourceId:guid}", async (Guid sourceId, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
            await sources.DeleteAsync(sourceId, ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("That source was not found."))
        .WithName("DeleteLiveTvSource")
        .WithSummary("Removes a source with its channels and guide, and forgets its saved addresses.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministratorInPerson();

        group.MapPost("/sources/{sourceId:guid}/refresh", async (Guid sourceId, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
            await sources.RefreshAsync(sourceId, ct).ConfigureAwait(false) is { } queued
                ? Results.Accepted(null as string, new LiveTvRefreshQueuedResponse { OperationId = queued.OperationId, AlreadyQueued = queued.AlreadyQueued })
                : ApiErrors.NotFound("That source was not found."))
        .WithName("RefreshLiveTvSource")
        .WithSummary("Queues reading a source's channels and guide now. A refresh already waiting or running is reused.")
        .Produces<LiveTvRefreshQueuedResponse>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapGet("/sources/{sourceId:guid}/groups", async (
            Guid sourceId, string? search, int? limit, int? offset, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            var page = PagedRequest.From(offset, limit, DefaultGroupPage, MaxGroupPage);
            var found = await sources.ListGroupsAsync(sourceId, search, page.Limit, page.Offset, ct).ConfigureAwait(false);
            return found is null
                ? ApiErrors.NotFound("That source was not found.")
                : Results.Ok(new LiveTvGroupsResponse
                {
                    Total = found.Value.Total,
                    Items = [.. found.Value.Groups.Select(item => new LiveTvGroupDto { Name = item.Name, ChannelCount = item.ChannelCount, IsEnabled = item.IsEnabled })],
                });
        })
        .WithName("ListLiveTvSourceGroups")
        .WithSummary("The groups of an IPTV playlist, searchable. On a big playlist every group starts unticked.")
        .Produces<LiveTvGroupsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapPut("/sources/{sourceId:guid}/groups", async (Guid sourceId, SetLiveTvGroupsRequest request, [FromServices] LiveTvSourceService sources, CancellationToken ct) =>
        {
            var choices = request.Groups.Where(item => !string.IsNullOrEmpty(item.Name))
                .GroupBy(item => item.Name, StringComparer.Ordinal)
                .ToDictionary(item => item.Key, item => item.Last().IsEnabled, StringComparer.Ordinal);
            return await sources.SetGroupsAsync(sourceId, choices, ct).ConfigureAwait(false) is null
                ? ApiErrors.NotFound("That source was not found.")
                : Results.NoContent();
        })
        .WithName("SetLiveTvSourceGroups")
        .WithSummary("Ticks or unticks groups. Only ticked groups reach the channel list and the guide; a change queues a refresh so the guide follows.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        return routes;
    }
}
