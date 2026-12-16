using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Display;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.Display;
using MediaEngine.Application.Plugins;
using MediaEngine.Application.ReadServices;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Collections;
using MediaEngine.Contracts.Display;
using MediaEngine.Contracts.Paging;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static class DisplayEndpoints
{
    public static IEndpointRouteBuilder MapDisplayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/display")
            .WithTags("Display");

        // One place applies the New tag rule (Library activity D14) to every page of cards the Engine returns.
        group.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            if (result is not IValueHttpResult { Value: { } value })
            {
                return result;
            }

            var rule = context.HttpContext.RequestServices.GetRequiredService<NewTagRule>();
            var ct = context.HttpContext.RequestAborted;
            return value switch
            {
                DisplayPageDto page => Results.Ok(await rule.MarkAsync(page, ct)),
                DisplayShelfPageDto shelf => Results.Ok(await rule.MarkAsync(shelf, ct)),
                DisplayGridPageDto grid => Results.Ok(await rule.MarkAsync(grid, ct)),
                _ => result,
            };
        });

        group.MapGet("/home", async (
            bool? includeCatalog,
            int? limit,
            HttpContext http,
            ClaimsPrincipal user,
            DisplayComposerService display,
            [FromServices] IRequestAuthorityResolver authorityResolver,
            CancellationToken ct) =>
            // limit is the optional smaller page of cards per row (a TV asks for a few and reads the rest from /shelves/{key}); absent keeps full rows.
            Results.Ok(await display.BuildHomeAsync(
                includeCatalog ?? true, ProfileId(user), ct,
                requester: PluginAccessGate.RequesterOf(await authorityResolver.ResolveAsync(http, ct)),
                rowLimit: limit is null ? null : PagedRequest.From(null, limit, defaultLimit: 20, maxLimit: 100).Limit)))
            .WithName("GetDisplayHome")
            .WithSummary("Returns the cross-platform consumer Home display model; limit (1 to 100) sends smaller rows with hasMore set, the rest is read from the shelf route.")
            .Produces<DisplayPageDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/browse", async (
            string? lane,
            string? mediaType,
            string? grouping,
            string? search,
            string? genres,
            string? creator,
            string? status,
            string? year,
            string? sort,
            int? offset,
            int? limit,
            bool? includeCatalog,
            string? vibes,
            string? themes,
            Guid? libraryId,
            bool? unmatched,
            string? folder,
            ClaimsPrincipal user,
            DisplayComposerService display,
            CancellationToken ct) =>
        {
            var paged = PagedRequest.From(offset, limit, defaultLimit: 48);
            return Results.Ok(await display.BuildBrowseAsync(
                lane,
                mediaType,
                grouping,
                search,
                paged.Offset,
                paged.Limit,
                includeCatalog ?? true,
                ProfileId(user),
                ct,
                genres,
                creator,
                status,
                year,
                sort,
                vibes,
                themes,
                libraryId,
                unmatched == true,
                folder));
        })
            .WithName("GetDisplayBrowse")
            .WithSummary("Returns cross-platform display cards for a media lane or browse query; libraryId narrows it to one library, folder to one folder (source id) of it, unmatched=true to files the Engine could not match.")
            .Produces<DisplayPageDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/browse/libraries", async (BrowseLibraryListService libraries, CancellationToken ct) =>
            Results.Ok(await libraries.ListAsync(ct)))
            .WithName("GetDisplayBrowseLibraries")
            .WithSummary("Returns the libraries the signed-in profile may browse (one browse tab each), never the Vault or View.")
            .Produces<IReadOnlyList<BrowseLibraryDto>>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/continue", async (
            ClaimsPrincipal user,
            string? lane,
            string? mediaType,
            int? limit,
            bool? includeCatalog,
            DisplayComposerService display,
            CancellationToken ct) =>
        {
            var paged = PagedRequest.From(null, limit, defaultLimit: 24);
            return Results.Ok(await display.BuildContinueAsync(lane, paged.Limit, includeCatalog ?? true, ct, mediaType, ProfileId(user)));
        })
            .WithName("GetDisplayContinue")
            .WithSummary("Returns cross-platform continue cards with progress.")
            .Produces<DisplayPageDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.ProgressRead);

        group.MapPost("/items", async (
            DisplayItemsRequest request,
            ClaimsPrincipal user,
            DisplayComposerService display,
            CancellationToken ct) =>
        {
            if (request.Ids is null)
            {
                return ApiErrors.BadRequest("Send the ids to look up.");
            }
            try { return Results.Ok(await display.BuildItemsAsync(request.Ids, ProfileId(user), ct)); }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
        })
            .WithName("GetDisplayItems")
            .WithSummary("Returns lane-style display cards for a list of item ids; an id the viewer cannot see is simply absent.")
            .Produces<DisplayPageDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/recent", async (string? type, string? cursor, int? limit, ClaimsPrincipal user, DisplayRecentComposerService recent, CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Results.Unauthorized();
            }
            var paged = PagedRequest.From(null, limit, defaultLimit: 18);
            try { return Results.Ok(await recent.LoadAsync(type, cursor, paged.Limit, profileId, ct)); }
            catch (ArgumentException exception) { return ApiErrors.BadRequest(exception.Message); }
        })
            .WithName("GetDisplayRecent")
            .WithSummary("Returns permitted catalogue and Mine View additions with a stable recent cursor.")
            .Produces<DisplayRecentPageDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/contributor-shelves", async (ContributorShelfReadService shelves, CancellationToken ct) =>
            Results.Ok(await shelves.LoadAsync(ct)))
            .WithName("GetDisplayContributorShelves")
            .WithSummary("Returns multi-work Collections shelves grouped by canonical primary contributors.")
            .Produces<IReadOnlyList<ContributorShelfDto>>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/search", async (
            string? q,
            int? limit,
            IUniversalSearchReadService search,
            CancellationToken ct) =>
        {
            var paged = PagedRequest.From(null, limit, defaultLimit: 48);
            return Results.Ok(await search.SearchAsync(q, paged.Limit, ct));
        })
            .WithName("GetDisplaySearch")
            .WithSummary("Returns ranked local media, people, series, collections, and playlists for universal search.")
            .Produces<UniversalSearchResponseDto>(StatusCodes.Status200OK)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        // The artwork workspace routes (everything under /artwork except media-assets/{id}/effective-cover) browse raw
        // artwork over every Work and Collection with no profile or content-limit filter, so they are the Dashboard's
        // artwork-management reads: an administrator, or a service Application with artwork.read. A paired app's
        // artwork.read scope is not enough, and the app door never forwards them.
        group.MapGet("/artwork", async (
            string? entityKind,
            string? artworkType,
            string? search,
            string? browseAs,
            string? mediaType,
            string? artworkState,
            string? sort,
            int? offset,
            int? limit,
            ArtworkLibraryReadService artwork,
            CancellationToken ct) =>
        {
            var paged = PagedRequest.From(offset, limit, defaultLimit: 48);
            return Results.Ok(await artwork.BrowseAsync(
                entityKind,
                artworkType,
                search,
                browseAs,
                mediaType,
                artworkState,
                sort,
                paged.Offset,
                paged.Limit,
                ct));
        })
            .WithName("GetArtworkLibrary")
            .WithSummary("Returns the pageable virtual artwork galleries for owned media and library people.")
            .Produces<ArtworkBrowsePageDto>(StatusCodes.Status200OK)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/artwork/assets", async (
            string? search,
            string[]? role,
            string[]? aspect,
            string[]? mediaType,
            string[]? source,
            string[]? year,
            string[]? entityType,
            string? relatedEntityType,
            Guid? relatedEntityId,
            string? targetEntityType,
            Guid? targetEntityId,
            string? targetRole,
            string? targetSourceAssetType,
            ArtworkPickerScope? pickerScope,
            ArtworkUsageFilter? usage,
            ArtworkAssetSort? sort,
            int? minimumWidth,
            int? minimumHeight,
            int? offset,
            int? limit,
            ArtworkAssetService assets,
            CancellationToken ct) =>
        {
            var paged = PagedRequest.From(offset, limit, defaultLimit: 48);
            return Results.Ok(await assets.BrowseAsync(new ArtworkAssetQuery(
                Search: search,
                Roles: role,
                Aspects: aspect,
                MediaTypes: mediaType,
                SourceProviders: source,
                Years: year,
                EntityTypes: entityType,
                RelatedEntityType: relatedEntityType,
                RelatedEntityId: relatedEntityId,
                TargetEntityType: targetEntityType,
                TargetEntityId: targetEntityId,
                TargetRole: targetRole,
                TargetSourceAssetType: targetSourceAssetType,
                PickerScope: pickerScope ?? ArtworkPickerScope.All,
                Usage: usage ?? ArtworkUsageFilter.All,
                Sort: sort ?? ArtworkAssetSort.Relevance,
                MinimumWidth: minimumWidth,
                MinimumHeight: minimumHeight,
                Offset: paged.Offset,
                Limit: paged.Limit), ct));
        })
            .WithName("GetArtworkAssets")
            .WithSummary("Searches the bounded canonical artwork asset library for galleries and pickers.")
            .Produces<ArtworkAssetPageDto>(StatusCodes.Status200OK)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/artwork/universes/{collectionId:guid}/entities", (
            Guid collectionId,
            ArtworkLibraryReadService artwork,
            CancellationToken ct) =>
            Results.Ok(artwork.LoadUniverseHierarchy(collectionId, ct)))
            .WithName("GetUniverseArtworkHierarchy")
            .WithSummary("Returns the canonical characters, places, organizations, events, and objects for one Universe artwork workspace.")
            .Produces<IReadOnlyList<ArtworkLibraryItemDto>>(StatusCodes.Status200OK)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/artwork/entities/{entityType}/{entityId:guid}", async (
            string entityType,
            Guid entityId,
            string? mediaType,
            string? groupKind,
            string[]? assetType,
            ArtworkAssetService assets,
            CancellationToken ct) =>
            Results.Ok(await assets.GetEntityAsync(entityType, entityId, mediaType, groupKind, assetType, ct)))
            .WithName("GetEntityArtworkWorkspace")
            .WithSummary("Returns lazy-loaded artwork variants for one entity workspace.")
            .Produces<ArtworkEntityWorkspaceDto>(StatusCodes.Status200OK)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.ArtworkRead)
            .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.ArtworkRead);

        group.MapGet("/artwork/works/{workId:guid}/effective", async (
            Guid workId,
            string role,
            string? sourceAssetType,
            ArtworkAssetService assets,
            CancellationToken ct) =>
        {
            var selection = await assets.GetEffectiveWorkArtworkAsync(workId, role, sourceAssetType, ct);
            return selection is null ? ApiErrors.NotFound("Work not found.") : Results.Ok(selection);
        })
            .WithName("GetEffectiveWorkArtwork")
            .WithSummary("Returns preferred artwork and its verified owner through a work's canonical parent chain.")
            .Produces<EffectiveArtworkSelection>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.ArtworkRead)
            .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.ArtworkRead, "workId");

        group.MapGet("/artwork/media-assets/{assetId:guid}/effective-cover", async (
            Guid assetId,
            HttpContext http,
            CatalogueResourceAuthorizationService resources,
            MediaEditorEditionArtworkRepository artwork,
            CancellationToken ct) =>
        {
            if (await resources.EvaluateAssetAsync(http, assetId,
                    ApplicationPermissionIds.ArtworkRead, ct) != CatalogueResourceAccess.Allowed)
            {
                return ApiErrors.NotFound("Owned file not found.");
            }
            var selection = await artwork.GetEffectiveAssetCoverAsync(assetId, ct);
            return selection is null
                ? ApiErrors.NotFound("Owned file cover not found.")
                : Results.Ok(selection);
        })
            .WithName("GetEffectiveOwnedAssetCover")
            .WithSummary("Returns the preferred Edition cover for an authorized owned file, falling back through its Work ancestry.")
            .Produces<EffectiveArtworkSelection>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.ArtworkRead);

        group.MapGet("/artwork/assets/{assetId:guid}/content", (
            Guid assetId,
            string? size,
            ArtworkAssetService assets) =>
        {
            var path = assets.ResolveContentPath(assetId, size);
            if (path is null)
            {
                return ApiErrors.NotFound("Artwork image not found.");
            }

            return ArtworkFileResults.Local(path) ?? ApiErrors.NotFound("Artwork image not found.");
        })
            .WithName("GetArtworkAssetContent")
            .WithSummary("Streams one canonical artwork asset rendition.")
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg")
            .RequireAdministratorOrApplication(ApplicationPermissionIds.ArtworkRead);

        group.MapPut("/artwork/entities/{entityId:guid}/logo", async (
            Guid entityId, bool visible, ArtworkAssetService assets, CancellationToken ct) =>
        {
            await assets.SetLogoVisibleAsync(entityId, visible, ct);
            return Results.NoContent();
        })
            .WithName("SetArtworkLogoVisibility")
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary("Shows or hides the logo overlay without changing artwork choices.")
            .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
            .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapPost("/artwork/entities/{entityType}/{entityId:guid}/links", async (
            string entityType,
            Guid entityId,
            ArtworkLinkRequest request,
            ArtworkAssetService assets,
            CancellationToken ct) =>
        {
            await assets.LinkAsync(entityType, entityId, request, ct);
            return Results.Ok(await assets.GetEntityAsync(entityType, entityId, ct));
        })
            .WithName("LinkArtworkAsset")
            .WithSummary("Links an existing canonical image without copying bytes or renditions.")
            .Produces<ArtworkEntityWorkspaceDto>(StatusCodes.Status200OK)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
            .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapPost("/artwork/entities/{entityType}/{entityId:guid}/from-url", async (
            string entityType,
            Guid entityId,
            ArtworkFromUrlRequest request,
            ArtworkAssetService assets,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await assets.AddFromUrlAsync(entityType, entityId, request, ct));
            }
            catch (InvalidOperationException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
            .WithName("AddArtworkFromUrl")
            .WithSummary("Imports or reuses a canonical image from an explicit URL and links it to the entity.")
            .Produces<ArtworkAssetDto>(StatusCodes.Status200OK)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
            .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapPost("/artwork/entities/{entityType}/{entityId:guid}/upload", async (
            string entityType,
            Guid entityId,
            HttpRequest httpRequest,
            ArtworkAssetService assets,
            CancellationToken ct) =>
        {
            if (!httpRequest.HasFormContentType)
            {
                return ApiErrors.BadRequest("Expected multipart form data.");
            }
            var form = await httpRequest.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            var role = form["role"].FirstOrDefault() ?? "Primary";
            if (file is null || file.Length == 0)
            {
                return ApiErrors.BadRequest("No image was uploaded.");
            }
            if (file.Length > 10 * 1024 * 1024)
            {
                return ApiErrors.BadRequest("Artwork must be 10 MB or smaller.");
            }
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (extension is not (".jpg" or ".jpeg" or ".png"))
            {
                return ApiErrors.BadRequest("Artwork must be a JPEG or PNG image.");
            }
            try
            {
                await using var stream = file.OpenReadStream();
                var linked = await assets.UploadAsync(stream, extension, entityType, entityId,
                    new ArtworkLinkRequest(
                        Guid.Empty,
                        role,
                        form["context"].FirstOrDefault(),
                        // A staged edit session uploads the picture unchosen and chooses it on Save; everything else chooses it at once.
                        !string.Equals(form["preferred"].FirstOrDefault(), "false", StringComparison.OrdinalIgnoreCase),
                        form["entityLabel"].FirstOrDefault(),
                        form["mediaType"].FirstOrDefault(),
                        form["year"].FirstOrDefault(),
                        form["sourceAssetType"].FirstOrDefault()),
                    "user_upload", null, ct);
                return Results.Ok(linked);
            }
            catch (InvalidOperationException ex)
            {
                return ApiErrors.BadRequest(ex.Message);
            }
        })
            .WithName("UploadCanonicalArtwork")
            .WithSummary("Adds a user upload to the canonical image store and links it to the entity.")
            .Produces<ArtworkAssetDto>(StatusCodes.Status200OK)
            .DisableAntiforgery()
            .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
            .RequireAnyCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapDelete("/artwork/links/{linkId:guid}", async (
            Guid linkId,
            ArtworkAssetService assets,
            CancellationToken ct) =>
        {
            await assets.RemoveLinkAsync(linkId, ct);
            return Results.NoContent();
        })
            .WithName("RemoveArtworkLink")
            .WithSummary("Removes one entity usage without deleting the shared image.")
            .Produces(StatusCodes.Status204NoContent)
            .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
            .RequireArtworkLinkAccess(ApplicationPermissionIds.MetadataWrite);

        group.MapGet("/shelves/{shelfKey}", async (
            string shelfKey,
            string? lane,
            string? mediaType,
            string? grouping,
            string? search,
            string? cursor,
            int? offset,
            int? limit,
            ClaimsPrincipal user,
            DisplayComposerService display,
            CancellationToken ct) =>
        {
            var paged = PagedRequest.From(offset, limit, defaultLimit: 24);
            var page = await display.BuildShelfPageAsync(
                shelfKey,
                lane,
                mediaType,
                grouping,
                search,
                cursor,
                paged.Offset,
                paged.Limit,
                ProfileId(user),
                ct);
            return page is null ? ApiErrors.NotFound($"No shelf found for key '{shelfKey}'.") : Results.Ok(page);
        })
            .WithName("GetDisplayShelf")
            .WithSummary("Returns one paged display shelf for native and TV clients.")
            .Produces<DisplayShelfPageDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/grids/{lane}/{shelfKey}", async (
            string lane,
            string shelfKey,
            string? sort,
            string? type,
            string? genre,
            string? format,
            string? status,
            string? cursor,
            int? offset,
            int? limit,
            ClaimsPrincipal user,
            DisplayComposerService display,
            [FromServices] IProfileGridPreferenceRepository preferences,
            CancellationToken ct) =>
        {
            var profileId = ProfileId(user);
            sort = await DisplayGridSortResolver.ResolveAsync(lane, shelfKey, sort, profileId, preferences, ct);

            var paged = PagedRequest.From(
                int.TryParse(cursor, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var cursorOffset) ? cursorOffset : offset,
                limit,
                defaultLimit: DisplayGridValues.DefaultPageSize,
                maxLimit: DisplayGridValues.MaxPageSize);
            try
            {
                var page = await display.BuildGridAsync(
                    lane,
                    shelfKey,
                    new DisplayGridQuery(sort, type, genre, format, status, paged.Offset, paged.Limit),
                    profileId,
                    ct);
                return page is null ? ApiErrors.NotFound($"No grid found for '{lane}/{shelfKey}'.") : Results.Ok(page);
            }
            catch (DisplayGridQueryException exception)
            {
                return ApiErrors.BadRequest(exception.Message);
            }
        })
            .WithName("GetDisplayGrid")
            .WithSummary("Returns one page of a shelf's full item list for the View all grid, with sort, filters and paging.")
            .Produces<DisplayGridPageDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapGet("/groups/{groupId:guid}", async (
            Guid groupId,
            bool? includeCatalog,
            ClaimsPrincipal user,
            DisplayComposerService display,
            CancellationToken ct) =>
        {
            var page = await display.BuildGroupAsync(groupId, includeCatalog ?? true, ProfileId(user), ct);
            return page is null ? ApiErrors.NotFound($"No display group found for '{groupId}'.") : Results.Ok(page);
        })
            .WithName("GetDisplayGroup")
            .WithSummary("Returns display cards for a consumer group or collection.")
            .Produces<DisplayPageDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireClientScope(ClientApiScopes.LibraryRead);

        return app;
    }

    private static Guid? ProfileId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var value) ? value : null;
}
