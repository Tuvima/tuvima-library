using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Enrichment.WorldDrafts;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Details;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

internal static class PrivateWorldEndpoints
{
    public static void MapPrivateWorldEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/me/worlds").WithTags("Private Worlds")
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireEffectiveAdministrator();
        app.MapGet("/api/v1/me/lens", BrowseAsync)
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.LibraryRead)
            .WithName("BrowseLocalWorlds").Produces<PrivateWorld>();
        app.MapPost("/api/v1/me/lens/{asset:guid}", LensAsync)
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.LibraryRead)
            .WithName("ReadLocalLens").Produces<LensView>();
        app.MapPost("/api/v1/me/lens/{asset:guid}/copy", CopyAsync)
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireClientScope(ClientApiScopes.ProgressWrite)
            .WithName("CopyLensBookmark").Produces<bool>();
        group.MapPost("/{asset:guid}/transfer", TransferAsync).WithName("TransferLocalWorld").Produces<PrivateWorld>();
        group.MapGet("/", (HttpContext http, CancellationToken ct) =>
            HandleAsync(http, null, null, ct)).WithName("ListPrivateWorlds").Produces<PrivateWorld>();
        group.MapGet("/{title:guid}", (Guid title, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, null, ct)).WithName("ReadPrivateWorld").Produces<PrivateWorld>();
        group.MapPost("/{title:guid}/draft", (Guid title, WorldDraftCommand command, HttpContext http, CancellationToken ct) =>
            DraftAsync(http, title, command, ct)).WithName("PrivateWorldDraft").Produces<WorldDraftView>();
        group.MapPost("/{title:guid}", (Guid title, CrewEdit edit, HttpContext http, CancellationToken ct) =>
            HandleAsync(http, title, edit, ct)).WithName("SavePrivateWorld").Produces<PrivateWorld>();
    }

    private static async Task<IResult> BrowseAsync(Guid? title, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
        if (actor.PrincipalKind != PrincipalKind.Human || actor.ActiveProfileId is not Guid owner)
        {
            return ApiErrors.NotFound("Profile unavailable.");
        }

        var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
        async Task<bool> Access(Guid asset) =>
            await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed;
        var level = await services.GetRequiredService<IUserPlaybackSettingsService>().GetSpoilerLevelAsync(owner, ct);
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        var result = await service.BrowseAsync(title, owner, Access, level, ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }

    private static async Task<IResult> LensAsync(Guid asset, LensRequest request, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        async Task<bool> Access()
        {
            var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.ActiveProfileId == request.Profile &&
                await services.GetRequiredService<CatalogueResourceAuthorizationService>()
                    .EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed;
        }
        var result = await service.LensAsync(asset, request, Access,
            () => services.GetRequiredService<IUserPlaybackSettingsService>().GetSpoilerLevelAsync(request.Profile, ct), ct);
        return result == null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(result);
    }

    private static async Task<IResult> CopyAsync(Guid asset, LensCopy copy, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        async Task<bool> Access()
        {
            var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
            var resources = services.GetRequiredService<CatalogueResourceAuthorizationService>();
            return actor.PrincipalKind == PrincipalKind.Human && actor.ActiveProfileId == copy.Profile &&
                await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.PlaybackRead, ct) == CatalogueResourceAccess.Allowed &&
                await resources.EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.ProgressWrite, ct) == CatalogueResourceAccess.Allowed;
        }
        return Results.Ok(await service.CopyAsync(asset, copy, Access, ct));
    }

    private static async Task<IResult> TransferAsync(Guid asset, WorldTransfer transfer, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        var services = http.RequestServices;
        var service = ActivatorUtilities.CreateInstance<PrivateWorldService>(services);
        async Task<Guid?> Authorize()
        {
            var actor = await services.GetRequiredService<IRequestAuthorityResolver>().ResolveAsync(http, ct);
            return actor.PrincipalKind == PrincipalKind.Human && actor.IsEffectiveAdministrator &&
                await services.GetRequiredService<CatalogueResourceAuthorizationService>()
                    .EvaluateAssetAsync(actor, asset, ApplicationPermissionIds.MetadataWrite, ct) == CatalogueResourceAccess.Allowed
                ? actor.ActiveProfileId : null;
        }
        var result = await service.TransferAsync(asset, transfer, Authorize, ct);
        return result == null ? ApiErrors.NotFound("Transfer unavailable.") : Results.Ok(result);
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
