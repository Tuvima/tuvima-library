using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Notifications;
using MediaEngine.Application.Playback;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Notifications;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Api.Endpoints;

internal static class ReleaseEndpoints
{
    internal static void MapReleaseEndpoints(this IEndpointRouteBuilder app)
    {
        // Refresh is a POST because observing a change updates this profile's comparison baseline.
        app.MapPost("/api/v1/me/releases", async (ReleaseAction action, HttpContext http, PlayerCatalogueScope scope,
            IProfileRepository profiles, IViewerAccessService viewer, ReleaseFeedService releases,
            CollectionCatalogReadService collections, IUserPlaybackSettingsService playback, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var id = await scope.RequireProfileAsync(null, ct);
            if (await profiles.GetByIdAsync(id, ct) is not { } profile)
            {
                return ApiErrors.NotFound("Profile unavailable.");
            }

            var feed = await releases.RefreshAsync(profile, action, async () =>
            {
                var allowed = await viewer.GetCatalogueAsync(ct);
                return (await viewer.GetVisibleWorksAsync(ct)).Where(row => allowed.CanSeeAsset(row.AssetId));
            }, ids => collections.GetCatalogAsync(profile, ct, ids, listSingleFilmSeries: true),
                () => playback.GetSpoilerLevelAsync(id, ct), ct);
            return feed is null
                ? ApiErrors.BadRequest("Choose a visible title or follow and check the alert preference.")
                : Results.Ok(feed);
        }).WithTags("Releases").RequireAuthorization(AuthPolicies.DashboardInteractive)
            .AddEndpointFilter(new PlayerResourceFailureFilter()).Produces<ReleaseFeed>();
    }
}
