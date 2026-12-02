using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.ItemCanonical;
using MediaEngine.Api.Services.Matching;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Items;
using MediaEngine.Contracts.Matching;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Ingestion.Contracts;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The item connection point (<c>/library/items</c>): what a person says about one item, its videos' order and series, the canonical
/// search and the retail and Wikidata matches. Each action reads the request, calls one service and shapes the answer; the work lives in
/// the item services (<c>Services/ItemCanonical</c>), so the checks and their order are the services' own (health pass WP19 file 3).
/// </summary>
public static partial class ItemCanonicalEndpoints
{
    public static IEndpointRouteBuilder MapItemCanonicalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/library/items")
            .WithTags("Items");

        group.MapGet("/editor-suggestions/{field}", (
            string field,
            Guid? profileId,
            int? limit,
            EditorSuggestionReadService suggestions,
            CancellationToken ct) =>
        {
            if (field is not ("genre" or "tag" or "tags" or "custom_tags"))
            {
                return ApiErrors.BadRequest("Suggestions are available only for genres and tags.");
            }

            var page = PagedRequest.From(0, limit, defaultLimit: 100, maxLimit: 500);
            return Results.Ok(suggestions.GetValues(field, profileId, page.Limit, ct));
        })
        .WithName("GetItemEditorSuggestions")
        .WithSummary("Returns existing genre or library-wide custom tag values for editor autocomplete.")
        .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataRead);

        group.MapPut("/{entityId:guid}/preferences", async (
            Guid entityId,
            ItemPreferencesRequest request,
            ItemPreferenceService preferences,
            CancellationToken ct) =>
            (await preferences.SavePreferencesAsync(entityId, request, ct)).ToResult())
        .WithName("SaveItemPreferences")
        .WithSummary("Save user-preferred item fields without changing external IDs.")
        .Produces<ItemPreferencesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapGet("/{entityId:guid}/explicit", async (
            Guid entityId,
            ItemPreferenceService preferences,
            CancellationToken ct) =>
            Results.Ok(await preferences.GetExplicitAsync(entityId, ct)))
        .WithName("GetItemExplicit")
        .WithSummary("Whether the item (or its series) is marked Explicit.")
        .Produces<ItemExplicitResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        // Marking a series Explicit marks the series' own record, so every video inside it is hidden from
        // content-limited profiles; marking one video marks only that video.
        group.MapPut("/{entityId:guid}/explicit", async (
            Guid entityId,
            ItemExplicitRequest request,
            ItemPreferenceService preferences,
            CancellationToken ct) =>
            (await preferences.SaveExplicitAsync(entityId, request, ct)).ToResult())
        .WithName("SaveItemExplicit")
        .WithSummary("Mark an item or series Explicit, or remove the mark.")
        .Produces<ItemExplicitResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        MapItemVideoEndpoints(group);

        group.MapPut("/{entityId:guid}/display-overrides", async (
            Guid entityId,
            ItemDisplayOverridesRequest request,
            ItemDisplayPreferenceService displayPreferences,
            CancellationToken ct) =>
            (await displayPreferences.SaveDisplayOverridesAsync(entityId, request, ct)).ToResult())
        .WithName("SaveItemDisplayOverrides")
        .WithSummary("Save presentation-only display overrides without changing canonical values.")
        .Produces<ItemDisplayOverridesResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
        .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        MapItemMatchEndpoints(group);

        group.MapGet("/{entityId:guid}/editor-preferences/{profileId:guid}", async (
            Guid entityId,
            Guid profileId,
            HttpContext httpContext,
            ItemDisplayPreferenceService displayPreferences,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedProfile(httpContext, profileId))
            {
                return Results.Forbid();
            }

            return Results.Ok(await displayPreferences.GetEditorPreferencesAsync(entityId, profileId, ct));
        })
        .WithName("GetItemEditorPreferences")
        .WithSummary("Returns profile-owned editor preferences and their optimistic-concurrency revision.")
        .Produces<ItemEditorPreferencesResponse>(StatusCodes.Status200OK)
        .RequireProfileOperation(ApplicationPermissionIds.MetadataRead)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.MetadataRead, "Work", "entityId");

        group.MapPut("/{entityId:guid}/editor-preferences/{profileId:guid}", async (
            Guid entityId,
            Guid profileId,
            ItemEditorPreferencesRequest request,
            HttpContext httpContext,
            ItemDisplayPreferenceService displayPreferences,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedProfile(httpContext, profileId))
            {
                return Results.Forbid();
            }

            return (await displayPreferences.SaveEditorPreferencesAsync(entityId, profileId, request, ct)).ToResult();
        })
        .WithName("SaveItemEditorPreferences")
        .WithSummary("Atomically saves presentation overrides and profile-owned library preferences.")
        .Produces<ItemEditorPreferencesResponse>(StatusCodes.Status200OK)
        .Produces<ItemEditorPreferencesResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireProfileOperation(ApplicationPermissionIds.MetadataWrite)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite, "Work", "entityId");

        return app;
    }

    private static bool IsAuthorizedProfile(HttpContext context, Guid requestedProfileId) =>
        context.Items.TryGetValue(ProfileOperationAccessFilter.ActiveProfileItemKey, out var value)
        && value is Guid activeProfileId
        && activeProfileId == requestedProfileId;
}
