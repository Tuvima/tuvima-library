using MediaEngine.Application.Display;
using MediaEngine.Application.Extras;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static partial class ViewEndpoints
{
    private static void MapMediaDocuments(RouteGroupBuilder group)
    {
        group.MapGet("/documents/attachments", async (string scope, string? q,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, [FromServices] IDisplayProjectionReadService display,
            [FromServices] SupportingFileSearchService documents, CancellationToken ct) =>
        {
            if (scope is not ("mine" or "shared")) return Results.BadRequest();
            var (access, refusal) = await ResolveCatalogueAccessAsync(scope, null, true, identity, preferences, resolver, authorization, ct);
            if (access is null) return refusal!;
            if (access.Authority.PrincipalKind != PrincipalKind.Human) return Results.Forbid();

            var rows = await display.LoadWorksAsync(ct);
            return Results.Ok(await documents.DocumentsAsync(access.Authority.ActiveProfileId!.Value, rows, q, ct));
        }).WithName("GetMediaDocuments").Produces<IReadOnlyList<MediaDocumentDto>>();

        group.MapPut("/documents/attachments/{id:guid}/tag", async (Guid id, string scope, MediaDocumentTagRequest request,
            IViewRequestProfileContext identity, IViewProfileRepository preferences, IViewScopeResolver resolver,
            IViewResourceAuthorizationService authorization, [FromServices] IDisplayProjectionReadService display,
            [FromServices] SupportingFileSearchService documents, [FromServices] IItemExtraRepository extras, CancellationToken ct) =>
        {
            if (scope is not ("mine" or "shared") || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 64)
                return Results.BadRequest();
            var (access, refusal) = await ResolveCatalogueAccessAsync(scope, null, true, identity, preferences, resolver, authorization, ct);
            if (access is null) return refusal!;
            if (access.Authority.PrincipalKind != PrincipalKind.Human) return Results.Forbid();

            var profileId = access.Authority.ActiveProfileId!.Value;
            var rows = await documents.DocumentsAsync(profileId, await display.LoadWorksAsync(ct), null, ct);
            if (!rows.Any(row => row.ExtraId == id)) return Results.NotFound();
            await extras.SetDocumentTagAsync(profileId, id, request.Name, request.Present, ct);
            return Results.NoContent();
        }).WithName("SetMediaDocumentTag").Produces(StatusCodes.Status204NoContent);
    }
}
