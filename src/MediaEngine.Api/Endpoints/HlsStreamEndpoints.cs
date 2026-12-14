using System.Security.Claims;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Application.LiveTv;
using MediaEngine.Application.Playback;
using MediaEngine.Domain.Authorization;

namespace MediaEngine.Api.Endpoints;

public static class HlsStreamEndpoints
{
    public static IEndpointRouteBuilder MapHlsStreamEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMethods(
            "/stream/hls/{grant}/{packageId:guid}/{**resourcePath}",
            [HttpMethods.Get, HttpMethods.Head],
            HandleAsync)
            .WithName("GetAdaptiveHlsResource")
            .WithSummary("Serve one resource from a path-scoped adaptive HLS package grant.")
            .AllowAnonymous()
            .RequireRateLimiting("adaptive_streaming");
        return app;
    }

    private static async Task HandleAsync(
        string grant,
        Guid packageId,
        string? resourcePath,
        HttpContext context,
        HlsAccessGrantService grants,
        [Microsoft.AspNetCore.Mvc.FromServices] LiveStreamService liveStreams,
        [Microsoft.AspNetCore.Mvc.FromServices] CatalogueResourceAuthorizationService authorization,
        AdaptiveHlsService hls,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        var validation = await grants.ValidateAsync(grant, packageId, ct).ConfigureAwait(false);
        if (validation is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        // A Live TV stream's pieces ride the same grant: the id names a live stream of the person the grant belongs to, never a video package.
        if (await LiveTvStreamEndpoints.TryServePieceAsync(context, validation.Authority, liveStreams, packageId, resourcePath, ct).ConfigureAwait(false))
        {
            return;
        }

        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            validation.Scopes.Select(scope => new Claim(TuvimaClaimTypes.Scope, scope)),
            "hls-grant"));
        var access = await authorization.EvaluateAssetAsync(
            validation.Authority,
            validation.AssetId,
            ApplicationPermissionIds.PlaybackRead,
            ct).ConfigureAwait(false);
        if (access != CatalogueResourceAccess.Allowed)
        {
            // A file the caller cannot know about (for example a Vault file once Vault mode is off) is not found, never forbidden.
            context.Response.StatusCode = access == CatalogueResourceAccess.NotFound
                ? StatusCodes.Status404NotFound
                : StatusCodes.Status403Forbidden;
            return;
        }

        // A segment fetched for a Vault video keeps the unlocked session awake like any other request for the file (Videos spec D33),
        // so the idle lock cannot interrupt a video that is playing between two ordinary stream requests.
        await authorization.KeepVaultSessionAwakeAsync(validation.Authority, validation.AssetId, ct).ConfigureAwait(false);

        await using var resource = await hls.OpenResourceAsync(
            packageId,
            validation.AssetId,
            resourcePath ?? string.Empty,
            ct, validation.Authority).ConfigureAwait(false);
        if (resource is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = resource.ContentType;
        context.Response.ContentLength = resource.Stream.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await resource.Stream.CopyToAsync(context.Response.Body, ct).ConfigureAwait(false);
            context.RequestServices.GetRequiredService<PlaybackActivityRegistry>().NoteBytes(resource.Stream.Length);
        }
    }
}
