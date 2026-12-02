using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Extras;
using MediaEngine.Application.Extras;
using MediaEngine.Application.SmallExtras;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.SmallExtras;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The small extras (spec small-extras): a message from an administrator to the household, theme music on a title's page, and the weekly
/// digest. Every read and change takes the profile from the caller's own claim, never from the request, except a person's switches, which
/// the person or an administrator of their household may change. Sending a message is for an effective administrator only.
/// </summary>
public static class SmallExtrasEndpoints
{
    private const int MaxFilesToCheck = 12;

    public static IEndpointRouteBuilder MapSmallExtrasEndpoints(this IEndpointRouteBuilder app)
    {
        MapHouseholdMessages(app);
        MapProfileSwitches(app);
        MapThemeMusic(app);
        MapWeeklyDigests(app);
        return app;
    }

    private static void MapHouseholdMessages(IEndpointRouteBuilder app)
    {
        app.MapPost("/notifications/household-message", async (
            SendHouseholdMessageRequest request,
            ClaimsPrincipal user,
            [FromServices] HouseholdMessageService service,
            CancellationToken ct) =>
        {
            var problem = await service.SendAsync(request, ProfileId(user), ct).ConfigureAwait(false);
            return problem is null ? Results.NoContent() : ApiErrors.BadRequest(problem);
        })
        .WithTags("Notifications")
        .WithName("SendHouseholdMessage")
        .WithSummary("Sends a short message to everyone in the household, or to the profiles chosen. It is kept for 30 days.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        var group = app.MapGroup("/api/v1/household-messages").WithTags("Household messages");

        group.MapGet("", async (ClaimsPrincipal user, [FromServices] HouseholdMessageService service, CancellationToken ct) =>
            ProfileId(user) is { } profileId
                ? Results.Ok(await service.ListAsync(profileId, ct).ConfigureAwait(false))
                : Unauthenticated())
        .WithName("ListHouseholdMessages")
        .WithSummary("Returns the household messages the active profile has not closed, newest first.")
        .Produces<HouseholdMessageListResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPost("/{id:guid}/dismiss", async (Guid id, ClaimsPrincipal user, [FromServices] HouseholdMessageService service, CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            return await service.DismissAsync(id, profileId, ct).ConfigureAwait(false)
                ? Results.NoContent()
                : ApiErrors.NotFound("That message was not found.");
        })
        .WithName("DismissHouseholdMessage")
        .WithSummary("Closes one household message for the active profile only.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);
    }

    private static void MapProfileSwitches(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/profiles").WithTags("Profiles");

        group.MapGet("/{id:guid}/settings/extras", async (
            Guid id,
            HttpContext http,
            [FromServices] ProfileExtrasService service,
            [FromServices] IRequestAuthorityResolver resolver,
            CancellationToken ct) =>
        {
            var caller = (await resolver.ResolveAsync(http, ct).ConfigureAwait(false)).ActiveProfileId;
            return await service.GetAsync(id, caller, ct).ConfigureAwait(false) is { } settings
                ? Results.Ok(settings)
                : ApiErrors.NotFound($"Profile '{id}' not found.");
        })
        .WithName("GetProfileExtrasSettings")
        .WithSummary("Returns a person's theme music and weekly digest switches (the person themselves, or an administrator of their household).")
        .Produces<ProfileExtrasSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireProfileSettingsResource();

        group.MapPut("/{id:guid}/settings/extras", async (
            Guid id,
            SaveProfileExtrasSettingsRequest request,
            HttpContext http,
            [FromServices] ProfileExtrasService service,
            [FromServices] IRequestAuthorityResolver resolver,
            CancellationToken ct) =>
        {
            var caller = (await resolver.ResolveAsync(http, ct).ConfigureAwait(false)).ActiveProfileId;
            var result = await service.SaveAsync(id, caller, request, ct).ConfigureAwait(false);
            return result switch
            {
                { Settings: { } settings } => Results.Ok(settings),
                { NotFound: true } => ApiErrors.NotFound(result.Problem ?? "Profile not found."),
                _ => ApiErrors.BadRequest(result.Problem ?? "The switches could not be saved."),
            };
        })
        .WithName("UpdateProfileExtrasSettings")
        .WithSummary("Saves a person's theme music and weekly digest switches (the person themselves, or an administrator of their household). A Kids digest's parent can only be chosen by an administrator.")
        .Produces<ProfileExtrasSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireProfileSettingsResource();
    }

    private static void MapThemeMusic(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/theme-music").WithTags("Theme music");

        group.MapGet("/{titleId:guid}", async (
            Guid titleId,
            HttpContext context,
            ClaimsPrincipal user,
            [FromServices] IProfileExtrasRepository extras,
            [FromServices] ThemeMusicService themes,
            [FromServices] SmallExtrasConfigurationProvider configuration,
            [FromServices] IMediaAssetRepository assets,
            [FromServices] CatalogueResourceAuthorizationService authorization,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            var enabled = (await extras.GetAsync(profileId, ct).ConfigureAwait(false)).ThemeMusicEnabled;
            var available = enabled
                && await themes.FindThemeFileAsync(titleId, ct).ConfigureAwait(false) is { } file
                && await MayOpenAsync(context, Path.GetDirectoryName(file), assets, authorization, ApplicationPermissionIds.PlaybackRead, ct).ConfigureAwait(false);
            return Results.Ok(new ThemeMusicDto { Enabled = enabled, Available = available, Volume = configuration.Current.ThemeMusic.Volume });
        })
        .WithName("GetThemeMusic")
        .WithSummary("Says whether the active profile has theme music on and the title has a theme file next to it that the profile may open.")
        .Produces<ThemeMusicDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapMethods("/{titleId:guid}/file", [HttpMethods.Get, HttpMethods.Head], async (
            Guid titleId,
            HttpContext context,
            ClaimsPrincipal user,
            [FromServices] IProfileExtrasRepository extras,
            [FromServices] ThemeMusicService themes,
            [FromServices] IMediaAssetRepository assets,
            [FromServices] CatalogueResourceAuthorizationService authorization,
            CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            // Nothing is read from disk for a profile that has theme music off.
            if (!(await extras.GetAsync(profileId, ct).ConfigureAwait(false)).ThemeMusicEnabled
                || await themes.FindThemeFileAsync(titleId, ct).ConfigureAwait(false) is not { } file)
            {
                return ApiErrors.NotFound("This title has no theme music.");
            }

            var access = await MayOpenAsync(context, Path.GetDirectoryName(file), assets, authorization, ApplicationPermissionIds.PlaybackRead, ct).ConfigureAwait(false);
            if (!access)
            {
                return ApiErrors.NotFound("This title has no theme music.");
            }

            // Read in place: the original is only ever read, never moved or changed.
            return Results.File(file, ExtraCardBuilder.MimeTypeOf(file), enableRangeProcessing: true);
        })
        .WithName("GetThemeMusicFile")
        .WithSummary("Streams the theme file next to a title, with HTTP byte-range support.")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status206PartialContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.PlaybackRead)
        .RequireRateLimiting("streaming");
    }

    private static void MapWeeklyDigests(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/weekly-digests").WithTags("Weekly digest");

        group.MapGet("", async (ClaimsPrincipal user, [FromServices] WeeklyDigestService service, CancellationToken ct) =>
            ProfileId(user) is { } profileId
                ? Results.Ok(await service.ListAsync(profileId, ct).ConfigureAwait(false))
                : Unauthenticated())
        .WithName("ListWeeklyDigests")
        .WithSummary("Returns the weekly digests the active profile may show on Home: their own, and a Kids profile's when a parent chose to receive it.")
        .Produces<WeeklyDigestListResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .RequireClientScope(ClientApiScopes.LibraryRead);

        group.MapPost("/{id:guid}/dismiss", async (Guid id, ClaimsPrincipal user, [FromServices] WeeklyDigestService service, CancellationToken ct) =>
        {
            if (ProfileId(user) is not { } profileId)
            {
                return Unauthenticated();
            }

            return await service.DismissAsync(id, profileId, ct).ConfigureAwait(false)
                ? Results.NoContent()
                : ApiErrors.NotFound("That digest was not found.");
        })
        .WithName("DismissWeeklyDigest")
        .WithSummary("Closes one weekly digest card for the active profile only.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.ProgressWrite);
    }

    /// <summary>True when the viewer may open at least one of the title's own files.</summary>
    private static async Task<bool> MayOpenAsync(
        HttpContext context,
        string? folder,
        IMediaAssetRepository assets,
        CatalogueResourceAuthorizationService authorization,
        ApplicationPermissionId permission,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return false;
        }

        foreach (var file in (await assets.ListFilesUnderAsync(folder, ct).ConfigureAwait(false)).Take(MaxFilesToCheck))
        {
            if (await authorization.EvaluateAssetAsync(context, file.AssetId, permission, ct).ConfigureAwait(false) == CatalogueResourceAccess.Allowed)
            {
                return true;
            }
        }

        return false;
    }

    private static RouteHandlerBuilder RequireProfileSettingsResource(this RouteHandlerBuilder builder) =>
        builder.RequireHumanSelfService()
            .AddEndpointFilter(async (context, next) =>
            {
                if (!Guid.TryParse(context.HttpContext.Request.RouteValues["id"]?.ToString(), out var profileId))
                {
                    return ApiErrors.NotFound("Profile not found.");
                }

                return await ProfileEndpoints.AuthorizeProfileSettingsAsync(context.HttpContext, profileId).ConfigureAwait(false)
                    ?? await next(context).ConfigureAwait(false);
            })
            .WithMetadata(new AuthorityRequirementMetadata("profile_settings_resource"));

    private static Guid? ProfileId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(TuvimaClaimTypes.ActiveProfileId), out var value) && value != Guid.Empty ? value : null;

    private static IResult Unauthenticated() =>
        ApiErrors.Problem(401, "Authentication required.", "A trusted profile is required.");
}
