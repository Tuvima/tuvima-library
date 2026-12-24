using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Contracts.Details;

namespace MediaEngine.Api.Endpoints;

internal static class PrivateWorldEndpoints
{
    public static void MapPrivateWorldEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/me/worlds").WithTags("Private Worlds")
            .AddEndpointFilter(new PersonalUiSettingsFilter()).RequireEffectiveAdministrator();
        group.MapGet("/{title:guid}", (Guid title, HttpContext http, CancellationToken ct) =>
            PrivateWorldService.HandleAsync(http, title, null, ct)).WithName("ReadPrivateWorld").Produces<PrivateWorld>();
        group.MapPost("/{title:guid}", (Guid title, CrewEdit edit, HttpContext http, CancellationToken ct) =>
            PrivateWorldService.HandleAsync(http, title, edit, ct)).WithName("SavePrivateWorld").Produces<PrivateWorld>();
    }
}
