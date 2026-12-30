using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Display;
using MediaEngine.Contracts.Activity;

namespace MediaEngine.Api.Endpoints;

internal static class PersonalReviewEndpoints
{
    internal static void MapPersonalReviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/me/activity-review", async (ReviewAction action, HttpContext http,
            PlayerCatalogueScope scope, IViewerAccessService viewer, PersonalReviewService reviews, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var profile = await scope.RequireProfileAsync(null, ct);
            if (!Valid(action))
            {
                return ApiErrors.BadRequest("Check the year, goals and copy position.");
            }

            var allowed = await viewer.GetCatalogueAsync(ct);
            var visible = (await scope.AssetsAsync(ct)).Where(row => allowed.CanSeeAsset(row.AssetId));
            var (review, conflict) = await reviews.UpdateAsync(profile, action, visible, ct);
            if (conflict)
            {
                return ApiErrors.Conflict("This copy already exists or changed. Refresh your personal activity.");
            }

            return review is null ? ApiErrors.NotFound("Title unavailable.") : Results.Ok(review);
        }).WithTags("Personal activity").RequireAuthorization(AuthPolicies.DashboardInteractive)
            .AddEndpointFilter(new PlayerResourceFailureFilter()).Produces<PersonalReview>();
    }

    internal static bool Valid(ReviewAction action) =>
        action.Year is >= 1 and <= 9999 &&
        (action.Options is null || action.Options is { DayGoal: >= 0 and <= 366, TitleGoal: >= 0 and <= 100000 }) &&
        (action.Save is not { } copy || action.Options is null && copy.Id != Guid.Empty && copy.WorkId != Guid.Empty &&
            copy.Label is { Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(copy.Label) && !copy.Label.Any(char.IsControl) &&
            copy.Revision >= 0 && copy.Unit is "Page" or "Chapter" or "Episode" or "Track" or "Minutes" or "Percent" &&
            copy.Position >= 0 && (copy.Total is null || copy.Total > 0 && copy.Position <= copy.Total) &&
            (copy.Unit != "Percent" || copy.Position <= 100 && copy.Total is null or 100));
}
