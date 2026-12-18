using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment;
using MediaEngine.Contracts.Ai;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

internal static class CloudAiEndpoints
{
    public static void MapCloudAiEndpoints(this IEndpointRouteBuilder app)
    {
        var shared = app.MapGroup("/ai/cloud").WithTags("AI");
        shared.MapGet("/", ([FromServices] CloudInference cloud, CancellationToken ct) => cloud.OverviewAsync(CloudInference.Shared, ct))
            .WithName("ReadCloudAi").Produces<CloudOverview>().RequireEffectiveAdministrator();
        shared.MapPost("/", (CloudCommand command, [FromServices] CloudInference cloud, CancellationToken ct) =>
            cloud.ChangeAsync(CloudInference.Shared, command, ct))
            .WithName("ManageCloudAi").Produces<CloudResult>().RequireEffectiveAdministrator();

        var personal = app.MapGroup("/api/v1/me/ai").WithTags("Personal AI");
        personal.MapGet("/", async (HttpContext http, IRequestAuthorityResolver resolver, [FromServices] IPersonalScopeAuthorizer scope,
            [FromServices] CloudInference cloud, CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            if (authority.ActiveProfileId is not { } id || !scope.CanEditTaste(authority, id))
            {
                return Results.Forbid();
            }

            return Results.Ok(await cloud.OverviewAsync(id.ToString("D"), ct));
        }).WithName("ReadMyCloudAi").Produces<CloudOverview>().RequireHumanSelfService();

        personal.MapPost("/", async (CloudCommand command, HttpContext http, IRequestAuthorityResolver resolver,
            [FromServices] IPersonalScopeAuthorizer scope, [FromServices] CloudInference cloud, CancellationToken ct) =>
        {
            var authority = await resolver.ResolveAsync(http, ct);
            if (authority.ActiveProfileId is not { } id || !scope.CanEditTaste(authority, id))
            {
                return Results.Forbid();
            }

            return Results.Ok(await cloud.ChangeAsync(id.ToString("D"), command, ct));
        }).WithName("ManageMyCloudAi").Produces<CloudResult>().RequireHumanSelfService();
    }
}
