using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using static MediaEngine.Api.Http.ViewOutcomeResults;

namespace MediaEngine.Api.Endpoints;

/// <summary>The administrator's review and changes of the folders View reads: one person's Personal Space sources, and the Shared Library's.</summary>
public static partial class ViewEndpoints
{
    private static void MapSourceAdmin(RouteGroupBuilder group)
    {
        group.MapGet("/admin/profiles/{profileId:guid}/sources", async (
            Guid profileId, ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.GetProfileSourcesAsync(profileId, ct)).ToResult())
        .WithName("GetViewProfileSources")
        .WithSummary("Review the persisted Personal Space sources and devices for one profile.")
        .Produces<ViewPersonalSpaceAdminReviewDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        group.MapPost("/admin/profiles/{profileId:guid}/sources", async (
            Guid profileId, CreateViewSourceRequest request, ViewSourceAdminService admin, HttpContext http, CancellationToken ct) =>
            (await admin.CreateProfileSourceAsync(profileId, request, token => http.HiddenVaultFolderRootsAsync(token), ct)).ToResult())
            .WithName("CreateViewProfileSource").Produces<ViewSourceAdminDto>().RequireEffectiveAdministrator();

        group.MapPut("/admin/profiles/{profileId:guid}/sources/{sourceId:guid}", async (
            Guid profileId, Guid sourceId, UpdateViewSourceRequest request, ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.UpdateProfileSourceAsync(profileId, sourceId, request, ct)).ToResult())
            .WithName("UpdateViewProfileSource").Produces<ViewSourceAdminDto>().RequireEffectiveAdministrator();

        group.MapDelete("/admin/profiles/{profileId:guid}/sources/{sourceId:guid}", async (
            Guid profileId, Guid sourceId, ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.DeleteProfileSourceAsync(profileId, sourceId, ct)).ToNoContentResult())
            .WithName("DeleteViewProfileSource").Produces(StatusCodes.Status204NoContent).RequireEffectiveAdministrator();

        group.MapPost("/admin/profiles/{profileId:guid}/reconcile", async (
            Guid profileId, ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.ReconcileProfileAsync(profileId, ct)).ToResult())
            .WithName("ReconcileViewPersonalSpace").Produces<LocalAssetScanResultDto>().RequireEffectiveAdministrator();

        group.MapGet("/admin/shared/sources", async (ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.GetSharedSourcesAsync(ct)).ToResult())
        .WithName("GetViewSharedSources")
        .WithSummary("Review sources owned by the server Shared Library.")
        .Produces<IReadOnlyList<ViewSourceAdminDto>>()
        .RequireEffectiveAdministrator();

        group.MapPost("/admin/shared/sources", async (
            CreateViewSourceRequest request, ViewSourceAdminService admin, HttpContext http, CancellationToken ct) =>
            (await admin.CreateSharedSourceAsync(request, token => http.HiddenVaultFolderRootsAsync(token), ct)).ToResult())
        .WithName("CreateViewSharedSource")
        .Produces<ViewSourceAdminDto>()
        .RequireEffectiveAdministrator();

        group.MapPut("/admin/shared/sources/{sourceId:guid}", async (
            Guid sourceId, UpdateViewSourceRequest request, ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.UpdateSharedSourceAsync(sourceId, request, ct)).ToResult())
        .WithName("UpdateViewSharedSource")
        .Produces<ViewSourceAdminDto>()
        .RequireEffectiveAdministrator();

        group.MapDelete("/admin/shared/sources/{sourceId:guid}", async (
            Guid sourceId, ViewSourceAdminService admin, CancellationToken ct) =>
            (await admin.DeleteSharedSourceAsync(sourceId, ct)).ToNoContentResult())
        .WithName("DeleteViewSharedSource")
        .Produces(StatusCodes.Status204NoContent)
        .RequireEffectiveAdministrator();
    }
}
