using MediaEngine.Api.Security;
using MediaEngine.Application.TuvimaId;
using MediaEngine.Contracts.TuvimaId;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Linking this server to Tuvima ID (spec tuvima-id-sign-in, ID-WP1). Server administrators only. Reading the status never calls Tuvima; the
/// other three are the owner's own link, check and unlink actions and need an administrator in person at the Dashboard (never a paired
/// app or service). No answer carries the server's key, a token, or its Tuvima address.
/// </summary>
internal static class TuvimaIdEndpoints
{
    internal static IEndpointRouteBuilder MapTuvimaIdEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(TuvimaIdRoutes.Base).WithTags("Tuvima ID");

        group.MapGet("", async ([FromServices] ITuvimaIdLinkService links, [FromServices] ITuvimaIdPlan plan, CancellationToken ct) =>
            {
                var status = await links.GetStatusAsync(ct).ConfigureAwait(false);
                if (status.State == TuvimaIdLinkStates.Linked)
                {
                    // The plan as the server already holds it (the last good plan proof); this never calls Tuvima ID.
                    status.Plan = await plan.GetStatusPlanAsync(ct).ConfigureAwait(false);
                }

                return Results.Ok(status);
            })
            .WithName("GetTuvimaIdStatus")
            .WithSummary("Whether this server is linked to Tuvima ID, and the plan it last learned, with no call to Tuvima.")
            .Produces<TuvimaIdStatusResponse>(StatusCodes.Status200OK)
            .RequireEffectiveAdministrator();

        group.MapPost("/link", async (
                TuvimaIdStartLinkRequest? request,
                [FromServices] ITuvimaIdLinkService links,
                [FromServices] IConfigurationLoader configuration,
                CancellationToken ct) =>
            {
                var name = string.IsNullOrWhiteSpace(request?.ServerName) ? configuration.LoadCore().ServerName : request!.ServerName;
                return Results.Ok(await links.StartLinkAsync(name, ct).ConfigureAwait(false));
            })
            .WithName("StartTuvimaIdLink")
            .WithSummary("Starts linking: makes this server's key the first time, and returns the code to approve on Tuvima ID.")
            .Produces<TuvimaIdStartLinkResponse>(StatusCodes.Status200OK)
            .RequireEffectiveAdministratorInPerson();

        group.MapPost("/link/check", async ([FromServices] ITuvimaIdLinkService links, CancellationToken ct) =>
                Results.Ok(await links.PollLinkAsync(ct).ConfigureAwait(false)))
            .WithName("CheckTuvimaIdLink")
            .WithSummary("Checks whether the owner approved the code, and finishes linking when they did.")
            .Produces<TuvimaIdLinkPollResponse>(StatusCodes.Status200OK)
            .RequireEffectiveAdministratorInPerson();

        group.MapPost("/unlink", async ([FromServices] ITuvimaIdLinkService links, CancellationToken ct) =>
                Results.Ok(await links.UnlinkAsync(ct).ConfigureAwait(false)))
            .WithName("UnlinkTuvimaId")
            .WithSummary("Unlinks this server from Tuvima ID and removes the link and key here. Local accounts are not touched.")
            .Produces<TuvimaIdUnlinkResponse>(StatusCodes.Status200OK)
            .RequireEffectiveAdministratorInPerson();

        return routes;
    }
}
