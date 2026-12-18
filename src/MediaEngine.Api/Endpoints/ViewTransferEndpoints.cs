using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.View;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.LocalAssets;

namespace MediaEngine.Api.Endpoints;

internal static class ViewTransferEndpoints
{
    internal static void MapViewTransfers(this IEndpointRouteBuilder app)
    {
        var mobile = app.MapGroup("/api/v1/view").WithTags("Camera backup").RequireAuthorization(AuthPolicies.Authenticated);
        mobile.MapGet("/backup", async (IViewRequestProfileContext identity, PhoneBackupChoiceService choices, CancellationToken ct) =>
            (await choices.ResolveAsync(await identity.ResolveAuthorityAsync(ct), null, ct)).ToResult())
            .WithName("GetPhoneBackupChoice").Produces<BackupChoiceDto>().RequireClientScope(ClientApiScopes.ViewUpload);
        mobile.MapPut("/backup", async (IViewRequestProfileContext identity, PhoneBackupChoiceService choices, BackupChoiceRequest change, CancellationToken ct) =>
            (await choices.ResolveAsync(await identity.ResolveAuthorityAsync(ct), change, ct)).ToResult())
            .WithName("ConfirmPhoneBackupChoice").Produces<BackupChoiceDto>().RequireClientScope(ClientApiScopes.ViewUpload);

        mobile.MapPut("/backup/progress", async (IViewRequestProfileContext identity, PhoneBackupChoiceService choices, BackupProgressRequest input, CancellationToken ct) =>
            (await choices.ReportAsync(await identity.ResolveAuthorityAsync(ct), input, ct)).ToNoContentResult())
            .WithName("ReportPhoneBackupProgress").Produces(StatusCodes.Status204NoContent).RequireClientScope(ClientApiScopes.ViewUpload);

        Map(mobile.MapGroup("/transfers"), true);
        Map(app.MapGroup("/view/transfers").WithTags("View").RequireAuthorization(AuthPolicies.Authenticated), false);
    }

    private static void Map(RouteGroupBuilder group, bool native)
    {
        var suffix = native ? "PhoneTransfer" : "ViewTransfer";
        group.MapPost("", async (ViewTransferService service, ViewTransferRequest input, CancellationToken ct) =>
            (await service.RunAsync(native, ct, input: input)).ToResult())
            .WithName("Start" + suffix).Produces<ViewTransferDto>().ForSurface(native);
        group.MapGet("/{id:guid}", async (ViewTransferService service, Guid id, CancellationToken ct) =>
            (await service.RunAsync(native, ct, id)).ToResult())
            .WithName("Get" + suffix).Produces<ViewTransferDto>().ForSurface(native);
        group.MapPut("/{id:guid}", async (ViewTransferService service, Guid id, long offset, Stream body, CancellationToken ct) =>
            (await service.RunAsync(native, ct, id, body: body, offset: offset)).ToResult())
            .WithName("Append" + suffix).Produces<ViewTransferDto>().ForSurface(native);
        group.MapPost("/{id:guid}/complete", async (ViewTransferService service, Guid id, CancellationToken ct) =>
            (await service.RunAsync(native, ct, id, commit: true)).ToResult())
            .WithName("Complete" + suffix).Produces<ViewTransferDto>().ForSurface(native);
        group.MapDelete("/{id:guid}", async (ViewTransferService service, Guid id, CancellationToken ct) =>
            (await service.RunAsync(native, ct, id, cancel: true)).ToResult())
            .WithName("Cancel" + suffix).Produces<ViewTransferDto>().ForSurface(native);
    }

    private static void ForSurface(this RouteHandlerBuilder route, bool native)
    {
        if (native)
        {
            route.RequireClientScope(ClientApiScopes.ViewUpload);
        }
    }
}
