using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

internal static class PrivateWorldEndpoints
{
    public static void MapPrivateWorldEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/me/worlds").WithTags("Private Worlds")
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireEffectiveAdministrator();
        group.MapGet("/", (HttpContext http, CancellationToken ct) =>
            HandleAsync(http, null, null, ct)).WithName("ListPrivateWorlds").Produces<PrivateWorld>();
        group.MapGet("/{title:guid}", (Guid title, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, null, ct)).WithName("ReadPrivateWorld").Produces<PrivateWorld>();
        group.MapPost("/{title:guid}/draft", (Guid title, WorldDraftCommand command, HttpContext http, CancellationToken ct) =>
            DraftAsync(http, title, command, ct)).WithName("PrivateWorldDraft").Produces<WorldDraftView>();
        group.MapPost("/{title:guid}", (Guid title, CrewEdit edit, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, edit, ct)).WithName("SavePrivateWorld").Produces<PrivateWorld>();
    }

    internal static async Task<IResult> DraftAsync(HttpContext http, Guid title, WorldDraftCommand command, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var simulation = services.GetService<IWorldDraftSimulation>();
        var production = services.GetService<WorldDraftRuntime>() ??
            (services.GetService<WorldRuntimeHost>() is { } host && host.Active(WorldPurpose.Draft) ? host.Drafts() : null);
        IWorldDraftAccess? runtime = production == null ? simulation : simulation == null && production.Enabled ? production : null;
        if (runtime == null)
        {
            return Results.Ok(new WorldDraftView("Unavailable"));
        }
        var resolver = services.GetRequiredService<IRequestAuthorityResolver>();
        var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        RequestAuthority? actor = null;
        async Task<Guid?> Owner()
        {
            actor = await resolver.ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.IsEffectiveAdministrator ? actor.ActiveProfileId : null;
        }
        async Task<bool> CanEdit(Guid asset) => actor != null &&
            await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed;
        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        if (command.Action is "Capabilities" or "Sample")
        {
            if (title != Guid.Empty || simulation is not WorldDraftSimulation fixture || await Owner() is not Guid profile)
            {
                return ApiErrors.NotFound("Unavailable.");
            }

            var report = fixture.Inspect(profile, clock.GetUtcNow());
            if (report == null)
            {
                return Results.Ok(new WorldDraftView("Unavailable"));
            }

            if (command.Action == "Sample")
            {
                var ok = command.Confirmed && command.Connection != null &&
                    await fixture.CheckAsync(profile, command.Connection, clock.GetUtcNow(), ct);
                report = report with { Reason = ok ? "Passed" : "Check" };
            }
            return Results.Ok(report);
        }
        var service = ActivatorUtilities.CreateInstance<WorldDraftService>(services, runtime, clock);
        var result = await service.ExecuteAsync(title, command, Owner, CanEdit, ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }

    internal static async Task<IResult> HandleAsync(HttpContext http, Guid? title, CrewEdit? edit, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        var resolver = services.GetRequiredService<IRequestAuthorityResolver>();
        var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        RequestAuthority? actor = null;
        async Task<Guid?> Owner()
        {
            actor = await resolver.ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.IsEffectiveAdministrator ? actor.ActiveProfileId : null;
        }
        async Task<bool> CanEdit(Guid asset) => actor != null &&
            await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed;

        var result = await service.ExecuteAsync(title, edit, Owner, CanEdit, ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }
}
