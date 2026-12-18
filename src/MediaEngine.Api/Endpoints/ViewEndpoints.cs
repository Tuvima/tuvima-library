using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.View;
using MediaEngine.Contracts.LocalAssets;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;
using static MediaEngine.Api.Http.ViewOutcomeResults;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The View connection point: it reads the request, calls one service (<c>Services/View</c>) and shapes the answer. The checks every action
/// runs (who is asking, which scope, which kinds the profile may use) live in the services, in the order they were always run.
/// </summary>
public static partial class ViewEndpoints
{
    public static IEndpointRouteBuilder MapViewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/view").WithTags("View")
            .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/library-capacity", async (string? area, ViewLibraryCapacityService capacity,
            HttpContext http, CancellationToken ct) =>
            (await capacity.GetAsync(area, token => http.IsVaultUnlockedAsync(token), ct)).ToResult())
            .WithName("GetLibraryCapacity").Produces<LibraryCapacityDto>();

        group.MapGet("/scopes", async (string? scope, Guid? scopeProfileId, ViewScopeService scopes, CancellationToken ct) =>
            (await scopes.ResolveScopesAsync(scope, scopeProfileId, ct)).ToResult())
            .WithName("GetViewScopes").Produces<ViewScopeResolutionDto>();

        group.MapGet("/preferences", async (ViewScopeService scopes, CancellationToken ct) =>
            (await scopes.GetPreferencesAsync(ct)).ToResult())
            .WithName("GetViewPreferences").Produces<ViewPreferencesDto>();

        group.MapPut("/preferences", async (ViewPreferencesRequest request, ViewScopeService scopes, CancellationToken ct) =>
            (await scopes.SavePreferencesAsync(request, ct)).ToResult())
            .WithName("UpdateViewPreferences").Produces<ViewPreferencesDto>();

        group.MapGet("/assets", async (string? scope, Guid? scopeProfileId,
            int? limit, string? cursor, DateTimeOffset? anchorBefore, string? q, string[]? kind,
            bool? favorite, bool? hidden, Guid? galleryId, string? lifecycle,
            bool? withoutLocation, string? personKey, DateTimeOffset? from, DateTimeOffset? to,
            Guid[]? tag, Guid[]? correspondent, Guid[]? docType, bool? anyTag, DateOnly? docFrom, DateOnly? docTo,
            string? filing, string[]? field, string? docSort, string? sort,
            [FromQuery(Name = "added_by")] Guid[]? addedBy, bool? missing,
            [FromQuery(Name = "source")] Guid[]? source, [FromQuery(Name = "range")] string[]? ranges, bool? collapseStacks,
            [FromQuery(Name = "rating")] string[]? ratings,
            ViewAssetListingService listing, CancellationToken ct) =>
            (await listing.ListAsync(new ViewAssetListQuery(scope, scopeProfileId, PagedRequest.From(0, limit, 120, 500).Limit,
                cursor, anchorBefore, q, kind, favorite, hidden, galleryId, lifecycle, withoutLocation, personKey, from, to,
                tag, correspondent, docType, docFrom, docTo, filing, field, docSort, sort, addedBy, missing, source, anyTag == true, collapseStacks == true, ranges, ratings), ct)).ToResult())
            .WithName("GetViewAssets").Produces<ViewAssetTimelinePageDto>();

        // On this day: photos and videos taken on this month and day in earlier years. The scopes are fixed in the service, never taken
        // from the request: only the caller's own space and the Shared Library are read, so no look at another person is logged.
        group.MapGet("/assets/on-this-day", async (int month, int day, int year, ViewAssetListingService listing, CancellationToken ct) =>
            (await listing.OnThisDayAsync(month, day, year, ct)).ToResult())
            .WithName("GetViewOnThisDay").Produces<ViewOnThisDayDto>();

        group.MapGet("/assets/timeline-index", async (string? scope, Guid? scopeProfileId, DateTimeOffset? from, DateTimeOffset? to,
            string? q, string[]? kind, bool? favorite, bool? hidden, Guid? galleryId, string? lifecycle,
            [FromQuery(Name = "added_by")] Guid[]? addedBy, Guid[]? tag, bool? missing,
            [FromQuery(Name = "source")] Guid[]? source, [FromQuery(Name = "range")] string[]? ranges, bool? collapseStacks,
            [FromQuery(Name = "rating")] string[]? ratings,
            ViewAssetListingService listing, CancellationToken ct) =>
            (await listing.TimelineIndexAsync(new ViewAssetListQuery(Scope: scope, ScopeProfileId: scopeProfileId, Search: q, Kind: kind,
                Favorite: favorite, Hidden: hidden, GalleryId: galleryId, Lifecycle: lifecycle, AddedBy: addedBy, Tag: tag, Source: source, CollapseStacks: collapseStacks == true, DynamicRanges: ranges, Ratings: ratings,
                From: from, To: to, Missing: missing), ct)).ToResult())
            .WithName("GetViewTimelineIndex").Produces<ViewTimelineIndexDto>();

        // The profiles that added items in a scope, with counts: the chips that filter a shared gallery by who added it.
        group.MapGet("/assets/added-by", async (string? scope, Guid? scopeProfileId, string[]? kind,
            ViewAssetListingService listing, CancellationToken ct) =>
            (await listing.AddedByAsync(new ViewAssetListQuery(Scope: scope, ScopeProfileId: scopeProfileId, Kind: kind), ct)).ToResult())
            .WithName("GetViewAssetsAddedBy").Produces<IReadOnlyList<ViewAddedByDto>>();

        group.MapPost("/uploads", async (IFormFile file, ViewUploadRequestService uploads, CancellationToken ct) =>
            (await uploads.UploadAsync(file.FileName, file.Length, file.OpenReadStream, ct)).ToResult())
            .WithName("UploadViewAsset").Produces<ViewUploadResponseDto>().DisableAntiforgery();

        group.MapGet("/items/{id:guid}", async (Guid id, string? scope, Guid? scopeProfileId,
            ViewItemReadService items, CancellationToken ct) =>
            (await items.GetItemAsync(id, scope, scopeProfileId, ct)).ToResult())
            .WithName("GetViewItem").Produces<LocalAssetDto>();

        group.MapGet("/items/{id:guid}/text", async (Guid id, string? scope, Guid? scopeProfileId,
            ViewItemReadService items, CancellationToken ct) =>
            (await items.GetTextAsync(id, scope, scopeProfileId, ct)).ToResult())
            .WithName("GetViewItemText").Produces<ViewDocumentTextDto>();

        group.MapGet("/items/{id:guid}/content", async (Guid id, string? role, string? scope, Guid? scopeProfileId,
            ViewItemReadService items, CancellationToken ct) =>
            (await items.GetContentAsync(id, role, scope, scopeProfileId, ct)).ToFileResult())
            .WithName("GetViewItemContent").Produces(StatusCodes.Status200OK).RequireRateLimiting("streaming");

        group.MapGet("/items/{id:guid}/thumbnail", async (Guid id, string? scope, Guid? scopeProfileId,
            ViewItemReadService items, CancellationToken ct) =>
            (await items.GetThumbnailAsync(id, scope, scopeProfileId, ct)).ToFileResult())
            .WithName("GetViewItemThumbnail").Produces(StatusCodes.Status200OK).RequireRateLimiting("view_images");

        group.MapGet("/items/{id:guid}/preview", async (Guid id, string? scope, Guid? scopeProfileId, string? rendition,
            ViewItemReadService items, CancellationToken ct) =>
            (await items.GetPreviewAsync(id, scope, scopeProfileId, ct, rendition)).ToFileResult())
            .WithName("GetViewItemPreview").Produces(StatusCodes.Status200OK).RequireRateLimiting("view_images");

        MapFlag(group, "favorite", (states, id, value, ct) => states.SetFavoriteAsync(id, value, ct));
        MapFlag(group, "hidden", (states, id, value, ct) => states.SetHiddenAsync(id, value, ct));
        MapLifecycle(group, "archive", ViewItemLifecycle.Archive);
        MapLifecycle(group, "trash", ViewItemLifecycle.Trash);
        MapLifecycle(group, "restore", ViewItemLifecycle.Restore);

        MapDocumentOrganisation(group);
        MapDocumentFiling(group);
        MapDocumentBulk(group);
        MapMapPreference(group);
        MapPhotoWordsPreference(group);
        MapPeople(group);
        MapItemsEdit(group);
        MapPhotoGroups(group);
        MapTrash(group);
        MapIntake(group);
        MapSharedContributions(group);
        MapGalleries(group);

        // "Other people": the households a server administrator can open, read-only. Opening one is recorded.
        group.MapGet("/other-people", async (IViewRequestProfileContext identity,
            IViewOtherPeopleService otherPeople, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (!authority.IsAuthenticated)
            {
                return Unauthenticated();
            }

            // Server administrators only, signed in as a person: not household administrators, members or apps.
            return authority.PrincipalKind != PrincipalKind.Human || !authority.IsEffectiveAdministrator
                ? ApiErrors.Forbidden("Only a server administrator can see other households.")
                : Results.Ok(await otherPeople.ListAsync(authority, ct));
        }).WithName("GetViewOtherPeople")
            .WithSummary("List other households and their people for a server administrator (read-only browsing).")
            .RequireEffectiveAdministrator()
            .Produces<ViewOtherPeopleDto>();

        // "Who viewed your photos": read-only audit trail of server administrators opening the CALLER's own photos (plus, for
        // the household's own administrator, its Shared Library). Never another person's personal-space views.
        group.MapGet("/photo-views", async (int? offset, int? limit, IViewRequestProfileContext identity,
            IViewOtherPeopleService otherPeople, CancellationToken ct) =>
        {
            var authority = await identity.ResolveAuthorityAsync(ct);
            if (!authority.HasHumanContext)
            {
                return Unauthenticated();
            }

            // A person signed in as themselves only: a paired app's device token (DelegatedUserClient) is refused.
            if (authority.PrincipalKind != PrincipalKind.Human)
            {
                return ApiErrors.Forbidden("Only a signed-in person can see who viewed their photos.");
            }

            return Results.Ok(await otherPeople.ListViewsAsync(authority,
                PagedRequest.From(offset, limit, defaultLimit: 25, maxLimit: 100), ct));
        }).WithName("GetViewPhotoViews")
            .WithSummary("Page who opened the caller's own photos (and the household's Shared Library for its administrator), newest first.")
            .Produces<ViewPhotoViewsPageDto>();


        group.MapGet("/share-targets", async (ViewGalleryService galleries, CancellationToken ct) =>
            (await galleries.GetShareTargetsAsync(ct)).ToResult())
            .WithName("GetViewGalleryShareTargets")
            .WithSummary("List enabled profiles eligible to receive an individual Gallery share.")
            .Produces<IReadOnlyList<ViewGalleryShareTargetDto>>();

        MapSourceAdmin(group);

        return app;
    }

    private static void MapFlag(RouteGroupBuilder group, string name,
        Func<ViewItemStateService, Guid, bool, CancellationToken, Task<ViewOutcome<ViewDone>>> operation) =>
        group.MapPut($"/items/{{id:guid}}/{name}", async (Guid id, SetLocalAssetFlagRequest request,
            ViewItemStateService states, CancellationToken ct) =>
            (await operation(states, id, request.Value, ct)).ToNoContentResult())
            .WithName($"SetViewItem{char.ToUpperInvariant(name[0])}{name[1..]}")
            .Produces<Microsoft.AspNetCore.Http.HttpResults.NoContent>(StatusCodes.Status204NoContent);

    private static void MapLifecycle(RouteGroupBuilder group, string name, ViewItemLifecycle action) =>
        group.MapPost($"/items/{{id:guid}}/{name}", async (Guid id, ViewItemStateService states, CancellationToken ct) =>
            (await states.SetLifecycleAsync(id, action, ct)).ToNoContentResult())
            .WithName($"{char.ToUpperInvariant(name[0])}{name[1..]}ViewItem")
            .Produces<Microsoft.AspNetCore.Http.HttpResults.NoContent>(StatusCodes.Status204NoContent);
}
