using MediaEngine.Api.Http;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static partial class ViewEndpoints
{
    private static void MapPhotoGroups(RouteGroupBuilder group)
    {
        group.MapGet("/photo-groups", async (bool? duplicates, Guid? stackId, [FromServices] ViewPhotoGroupService service, CancellationToken ct) =>
            (await service.ReadAsync(duplicates == true, stackId, ct)).ToResult())
            .WithName("GetViewPhotoGroups").Produces<IReadOnlyList<ViewPhotoGroupDto>>();

        group.MapPost("/photo-groups", async (ViewPhotoGroupChange request, [FromServices] ViewPhotoGroupService service, CancellationToken ct) =>
            (await service.ChangeAsync(request, ct)).ToNoContentResult())
            .WithName("ChangeViewPhotoGroup").Produces(StatusCodes.Status204NoContent);
    }
}
