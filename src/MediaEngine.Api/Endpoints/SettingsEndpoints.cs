using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Api.Services.Security;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Application.Networking;
using MediaEngine.Application.Settings;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Contracts.WriteBack;
using MediaEngine.Domain;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;
using AuthSettingsDto = MediaEngine.Contracts.Settings.AuthSettingsDto;
using LibrariesConfigurationSettingsDto = MediaEngine.Contracts.Settings.LibrariesConfigurationDto;
using OrganizationTemplateResponse = MediaEngine.Contracts.Settings.OrganizationTemplateDto;
using ServerGeneralRequest = MediaEngine.Contracts.Settings.ServerGeneralSettingsDto;
using ServerGeneralResponse = MediaEngine.Contracts.Settings.ServerGeneralSettingsDto;
using TestPathRequest = MediaEngine.Contracts.Settings.TestPathRequest;
using TestPathResponse = MediaEngine.Contracts.Settings.PathTestResultDto;
using UpdateAuthSettingsRequest = MediaEngine.Contracts.Settings.UpdateAuthSettingsRequest;
using UpdateExternalAuthProviderRequest = MediaEngine.Contracts.Settings.UpdateExternalAuthProviderRequest;
using UpdateLibrariesRequest = MediaEngine.Contracts.Settings.UpdateLibrariesRequest;
using UpdateOrganizationTemplateRequest = MediaEngine.Contracts.Settings.UpdateOrganizationTemplateRequest;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Settings endpoints for library/source configuration, path testing, and provider status.
/// All routes are grouped under <c>/settings</c>. Each route reads the request, calls one service in
/// <c>Services/Settings</c> and shapes the answer; the rules live in those services.
///
/// Access:
///   Libraries, test-path, organization-template — Administrator only.
///   Providers (read) — Administrator or Curator.
///   Providers (write) — Administrator only.
///
/// <list type="bullet">
///   <item><c>GET/PUT /settings/libraries</c> — complete library and approved server-root configuration</item>
///   <item><c>GET /settings/library-kinds</c> — the list of library kinds (built in and from switched-on plugins)</item>
///   <item><c>POST   /settings/test-path</c> — probe a path for existence / read / write access</item>
///   <item><c>GET    /settings/providers</c> — enabled state + async reachability for each provider</item>
/// </list>
/// </summary>
public static partial class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var grp = app.MapGroup("/settings").WithTags("Settings");
        grp.MapLibraryMutations();
        grp.MapVaultLibraries();
        grp.MapVaultMoves();

        MapSignInPolicyRoutes(grp);
        grp.MapTranscodingSettings();
        MapLibraryRoutes(grp);
        MapWriteBackRoutes(grp);
        MapPathTestRoute(grp);
        MapProviderStatusRoutes(grp);
        MapOrganizationTemplateRoutes(grp);
        MapProviderEditRoutes(grp);
        MapPipelineRoutes(grp);
        MapMediaTypeRoutes(grp);
        MapProviderIconRoutes(grp);
        MapServerRoutes(grp);

        return app;
    }

    private static void MapSignInPolicyRoutes(RouteGroupBuilder grp)
    {
        grp.MapGet("/security/auth", (AuthSettingsService auth) => Results.Ok(auth.Get()))
        .WithName("GetAuthSettings")
        .WithSummary("Returns user sign-in and external provider configuration without secrets.")
        .Produces<AuthSettingsDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        grp.MapPut("/security/auth", async (UpdateAuthSettingsRequest request,
            AuthSettingsService auth,
            CancellationToken ct) =>
            (await auth.UpdatePolicyAsync(request, ct)).ToResult())
        .WithName("UpdateAuthSettings")
        .Produces<AuthSettingsDto>()
        .RequireEffectiveAdministrator();

        grp.MapPut("/security/auth/providers/{providerId}", async (
            string providerId,
            UpdateExternalAuthProviderRequest request,
            AuthSettingsService auth,
            ClaimsPrincipal user,
            [FromServices] RecentSignInGuard recentSignIn,
            CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseHumanIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            return (await auth.UpdateExternalProviderAsync(providerId, request, ct)).ToResult();
        }).WithName("UpdateExternalAuthProvider")
          .Produces<AuthSettingsDto>()
          .RequireEffectiveAdministrator();

        grp.MapDelete("/security/auth/providers/{providerId}", async (
            string providerId,
            AuthSettingsService auth,
            ClaimsPrincipal user,
            [FromServices] RecentSignInGuard recentSignIn,
            CancellationToken ct) =>
        {
            if (await recentSignIn.RefuseHumanIfStaleAsync(user, ct).ConfigureAwait(false) is { } stale)
            {
                return stale;
            }

            return (await auth.RemoveExternalProviderAsync(providerId, ct)).ToNoContentResult();
        }).WithName("DeleteExternalAuthProvider")
          .Produces(StatusCodes.Status204NoContent)
          .RequireEffectiveAdministrator();
    }

    // ── GET/PUT /settings/libraries ───────────────────────────────────────
    private static void MapLibraryRoutes(RouteGroupBuilder grp)
    {
        grp.MapGet("/libraries", async (
            HttpContext http,
            [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] LibrarySettingsReadService libraries,
            CancellationToken ct) =>
            Results.Ok(await libraries.GetAsync(() => authorities.ResolveAsync(http, ct), ct)))
        .WithName("GetLibraries")
        .WithSummary("Returns schema 8 catalogued libraries, the single View root, and approved storage.")
        .Produces<LibrariesConfigurationSettingsDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageStatusRead);

        // ── GET /settings/library-kinds ───────────────────────────────────────
        grp.MapGet("/library-kinds", ([FromServices] LibraryKindListService kinds) =>
        {
            return Results.Ok(kinds.GetDtos());
        })
        .WithName("GetLibraryKinds")
        .WithSummary("Returns every library kind (type of library) in order: the built-in ones and those of switched-on plugins, each with an available flag.")
        .Produces<IReadOnlyList<MediaEngine.Contracts.Settings.LibraryKindDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageStatusRead);

        grp.MapPut("/libraries", async (UpdateLibrariesRequest request, [FromServices] LibrarySettingsWriteService libraries, CancellationToken ct) =>
            (await libraries.SaveAsync(request, ct)).ToResult())
        .WithName("UpdateLibraries")
        .WithSummary("Replaces schema 8 catalogued libraries, the single View root, and approved storage.")
        .Produces<LibrariesConfigurationSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);
    }

    private static void MapWriteBackRoutes(RouteGroupBuilder grp)
    {
        grp.MapGet("/writeback/artwork", (WriteBackSettingsService writeBack) => Results.Ok(writeBack.GetArtwork()))
        .WithName("GetArtworkWritebackSettings")
        .Produces<ArtworkWritebackSettingsDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageStatusRead);

        grp.MapPut("/writeback/artwork", (UpdateArtworkWritebackSettingsDto request, WriteBackSettingsService writeBack) =>
            Results.Ok(writeBack.SaveArtwork(request)))
        .WithName("UpdateArtworkWritebackSettings")
        .Produces<ArtworkWritebackSettingsDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);

        // ── Batched write-back: schedule, status, Write now, failures ───────────────

        // The counts and the failed list leave out files in libraries the caller may not know about, exactly as the recycle bin does.
        grp.MapGet("/writeback/schedule", async (HttpContext http, [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] VaultAccessResolver vaultAccess, WriteBackSettingsService writeBack, CancellationToken ct) =>
            Results.Ok(await writeBack.GetScheduleAsync(HiddenLibraries(http, authorities, vaultAccess, ct), ct)))
        .WithName("GetFileWriteSchedule")
        .WithSummary("How often waiting file writes are worked through, how many are waiting or failed, the progress of a run in flight, and the last and next run.")
        .Produces<FileWriteScheduleDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageStatusRead);

        grp.MapPut("/writeback/schedule", async (UpdateFileWriteScheduleDto request, HttpContext http,
            [FromServices] IRequestAuthorityResolver authorities, [FromServices] VaultAccessResolver vaultAccess,
            WriteBackSettingsService writeBack, CancellationToken ct) =>
            (await writeBack.SaveScheduleAsync(request, HiddenLibraries(http, authorities, vaultAccess, ct), ct)).ToResult())
        .WithName("UpdateFileWriteSchedule")
        .WithSummary("Saves the number of minutes between scheduled file write runs (1 to 1440). The scheduler reads it again on its next pass.")
        .Produces<FileWriteScheduleDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);

        grp.MapPost("/writeback/run", async (HttpContext http, [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] VaultAccessResolver vaultAccess, WriteBackSettingsService writeBack,
            CancellationToken ct) =>
            (await writeBack.StartRunAsync(HiddenLibraries(http, authorities, vaultAccess, ct), ct)).ToAcceptedResult())
        .WithName("StartFileWriteRun")
        .WithSummary("Write now: starts a run over everything waiting. 202 when it was started, 409 when a run is already going or write-back is off.")
        .Produces<FileWriteScheduleDto>(StatusCodes.Status202Accepted)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);

        grp.MapGet("/writeback/failed", async (HttpContext http, [FromServices] IRequestAuthorityResolver authorities,
            [FromServices] VaultAccessResolver vaultAccess, WriteBackSettingsService writeBack, CancellationToken ct) =>
            Results.Ok(await writeBack.GetFailedAsync(HiddenLibraries(http, authorities, vaultAccess, ct), ct)))
        .WithName("GetFailedFileWrites")
        .WithSummary("The files that could not be written, with the reason.")
        .Produces<IReadOnlyList<FailedFileWriteDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageStatusRead);
    }

    /// <summary>The libraries the caller may not know about, worked out only when the service asks for them.</summary>
    private static Func<Task<IReadOnlySet<string>>> HiddenLibraries(
        HttpContext http, IRequestAuthorityResolver authorities, VaultAccessResolver vaultAccess, CancellationToken ct) =>
        () => LibraryItemEndpoints.HiddenLibrariesAsync(http, authorities, vaultAccess, ct);

    // ── POST /settings/test-path ────────────────────────────────────────────
    private static void MapPathTestRoute(RouteGroupBuilder grp) =>
        grp.MapPost("/test-path", (TestPathRequest request, PathProbeService probe) => probe.Test(request).ToResult())
        .WithName("TestPath")
        .WithSummary("Probes a directory path for existence, read access, and write access.")
        .Produces<TestPathResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);

    private static void MapOrganizationTemplateRoutes(RouteGroupBuilder grp)
    {
        // ── GET /settings/organization-template ───────────────────────────────────

        grp.MapGet("/organization-template", (OrganizationTemplateService templates) => Results.Ok(templates.Get()))
        .WithName("GetOrganizationTemplate")
        .WithSummary("Returns the current file organization templates (default + per-media-type) and a sample preview.")
        .Produces<OrganizationTemplateResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageStatusRead);

        // ── PUT /settings/organization-template ───────────────────────────────────

        grp.MapPost("/organization-template/preview", (
            UpdateOrganizationTemplateRequest request,
            OrganizationTemplateService templates) => templates.Preview(request).ToResult())
        .WithName("PreviewOrganizationTemplate")
        .WithSummary("Validates file organization templates and returns a sample preview without saving.")
        .Produces<OrganizationTemplateResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);

        grp.MapPut("/organization-template", (
            UpdateOrganizationTemplateRequest request,
            OrganizationTemplateService templates) => templates.Save(request).ToResult())
        .WithName("UpdateOrganizationTemplate")
        .WithSummary("Validates and saves file organization templates (default + per-media-type).")
        .Produces<OrganizationTemplateResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.StorageConfigWrite);
    }

    private static void MapServerRoutes(RouteGroupBuilder grp)
    {
        // ── GET /settings/server-general ──────────────────────────────────────

        grp.MapGet("/server-general", (ServerGeneralSettingsService general) => Results.Ok(general.Get()))
        .WithName("GetServerGeneral")
        .WithSummary("Returns server identity and regional settings.")
        .Produces<ServerGeneralResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        // ── PUT /settings/server-general ──────────────────────────────────────

        grp.MapPut("/server-general", (
            ServerGeneralRequest request,
            ServerGeneralSettingsService general) => general.Save(request).ToEmptyOkResult())
        .WithName("UpdateServerGeneral")
        .WithSummary("Saves server identity and regional settings.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        // ── GET / PUT /settings/server-identity ───────────────────────────────
        // The Library's friendly name and its network name (Settings > General). Setup writes the same two values through ServerIdentityService.

        grp.MapGet("/server-identity", (IConfigurationLoader configLoader) =>
            Results.Ok(ServerIdentityService.Read(configLoader)))
        .WithName("GetServerIdentity")
        .WithSummary("Returns the Library's friendly name and its network name.")
        .Produces<MediaEngine.Contracts.Setup.SetupServerIdentityDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        grp.MapPut("/server-identity", (
            MediaEngine.Contracts.Setup.SetupServerIdentityDto request,
            IConfigurationLoader configLoader) =>
        {
            var (saved, error) = ServerIdentityService.Save(configLoader, request);
            return saved is null ? ApiErrors.BadRequest(error!) : Results.Ok(saved);
        })
        .WithName("UpdateServerIdentity")
        .WithSummary("Saves the Library's friendly name; the network name follows it unless it was set by hand.")
        .Produces<MediaEngine.Contracts.Setup.SetupServerIdentityDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();
    }
}
