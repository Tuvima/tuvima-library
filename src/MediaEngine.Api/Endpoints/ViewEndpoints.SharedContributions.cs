using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Contracts.Paging;
using static MediaEngine.Api.Http.ViewOutcomeResults;

namespace MediaEngine.Api.Endpoints;

/// <summary>The Shared Library contributions: preview, submit, list, read, cancel, decide, retry, and an administrator's direct add.</summary>
public static partial class ViewEndpoints
{
    private static void MapSharedContributions(RouteGroupBuilder group)
    {
        group.MapPost("/shared/contributions/preview", async (ViewSharedContributionPreviewRequest request,
            IViewRequestProfileContext identity, ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.PreviewAsync(authority, request, ct)); }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
            catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
            catch (InvalidOperationException exception) { return ApiErrors.Unprocessable(exception.Message); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("PreviewViewSharedContribution").Produces<ViewSharedContributionPreviewDto>();

        group.MapPost("/shared/contributions", async (ViewSharedContributionSubmitRequest request,
            IViewRequestProfileContext identity, ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.SubmitAsync(authority, request, ct)); }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
            catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
            catch (InvalidOperationException exception) { return ApiErrors.Conflict(exception.Message); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("SubmitViewSharedContribution").Produces<ViewSharedContributionDto>();

        group.MapGet("/shared/contributions", async (string? mode, string? status, int? offset, int? limit,
            IViewRequestProfileContext identity, ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            var page = PagedRequest.From(offset, limit, defaultLimit: 50, maxLimit: 100);
            try
            {
                return Results.Ok(await contributions.ListAsync(authority, mode ?? "mine", status,
                page.Offset, page.Limit, ct));
            }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
            catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
        }).WithName("ListViewSharedContributions").Produces<ViewSharedContributionPageDto>();

        group.MapGet("/shared/contributions/{id:guid}", async (Guid id,
            IViewRequestProfileContext identity, ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.GetRequiredAsync(authority, id, false, ct)); }
            catch (UnauthorizedAccessException) { return Missing(); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("GetViewSharedContribution").Produces<ViewSharedContributionDto>();

        group.MapPost("/shared/contributions/{id:guid}/cancel", async (Guid id,
            ViewSharedContributionRevisionRequest request, IViewRequestProfileContext identity,
            ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.CancelAsync(authority, id, request.ExpectedRevision, ct)); }
            catch (UnauthorizedAccessException) { return Missing(); }
            catch (InvalidOperationException exception) { return ApiErrors.Conflict(exception.Message); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("CancelViewSharedContribution").Produces<ViewSharedContributionDto>();

        group.MapPost("/shared/contributions/{id:guid}/decision", async (Guid id,
            ViewSharedContributionDecisionRequest request, IViewRequestProfileContext identity,
            ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.DecideAsync(authority, id, request, ct)); }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
            catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
            catch (InvalidOperationException exception) { return ApiErrors.Conflict(exception.Message); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("DecideViewSharedContribution").Produces<ViewSharedContributionDto>();

        group.MapPost("/shared/contributions/{id:guid}/retry", async (Guid id,
            ViewSharedContributionRevisionRequest request, IViewRequestProfileContext identity,
            ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.RetryAsync(authority, id, request.ExpectedRevision, ct)); }
            catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
            catch (InvalidOperationException exception) { return ApiErrors.Conflict(exception.Message); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("RetryViewSharedContribution").Produces<ViewSharedContributionDto>();

        group.MapPost("/shared/items/direct", async (ViewSharedDirectAddRequest request,
            IViewRequestProfileContext identity, ViewSharedContributionService contributions, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (authority.ActiveProfileId is null)
            {
                return Unauthenticated();
            }

            try { return Results.Ok(await contributions.AddDirectAsync(authority, request, ct)); }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
            catch (UnauthorizedAccessException exception) { return ApiErrors.Forbidden(exception.Message); }
            catch (InvalidOperationException exception) { return ApiErrors.Conflict(exception.Message); }
            catch (KeyNotFoundException) { return Missing(); }
        }).WithName("AddViewItemsDirectlyToSharedLibrary").Produces<ViewSharedContributionDto>();
    }
}
