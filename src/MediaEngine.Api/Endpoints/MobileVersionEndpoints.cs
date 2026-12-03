using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Playback.MobileVersions;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Automatic mobile versions of films (spec mobile-versions-of-films sections 6, 6b, 6c). The settings, status, pause, resume and measure
/// actions are for administrators; a film's versions are read by anyone who may see the film and changed by whoever may edit it. The actions
/// record intent for the conversion work that makes the copies; Remove (and Cancel, where a copy file exists) also deletes the copy and its subtitle
/// files, but only a copy Library made beside its film in a Managed folder. The logic lives in
/// <see cref="MobileVersionStatusService"/>.
/// </summary>
public static class MobileVersionEndpoints
{
    public static IEndpointRouteBuilder MapMobileVersionEndpoints(this IEndpointRouteBuilder app)
    {
        MapSettings(app.MapGroup("/settings/mobile-versions").WithTags("Mobile versions"));
        MapFilmVersions(app.MapGroup("/films/{workId:guid}/versions").WithTags("Mobile versions"));
        return app;
    }

    private static void MapSettings(RouteGroupBuilder group)
    {
        group.MapGet("/", async ([FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            Results.Ok(await service.GetSettingsAsync(ct).ConfigureAwait(false)))
        .WithName("GetMobileVersionSettings")
        .WithSummary("Returns the Mobile versions settings: on or off, active hours, also when idle, High rules and clean-up.")
        .Produces<MobileVersionSettingsDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPut("/", async (MobileVersionSettingsDto request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.SaveSettingsAsync(request, ct).ConfigureAwait(false)).ToResult())
        .WithName("UpdateMobileVersionSettings")
        .WithSummary("Saves the Mobile versions settings. A pause is changed only by pause and resume.")
        .Produces<MobileVersionSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapGet("/status", async ([FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            Results.Ok(await service.GetStatusAsync(ct).ConfigureAwait(false)))
        .WithName("GetMobileVersionStatus")
        .WithSummary("Returns where Mobile versions stands: state, films done and waiting, estimate, storage, measured speed and clean-up warning.")
        .Produces<MobileVersionStatusDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPost("/pause", async (MobileVersionPauseRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.PauseAsync(request, ct).ConfigureAwait(false)).ToResult())
        .WithName("PauseMobileVersions")
        .WithSummary("Pauses all conversions for some hours, or until they are resumed.")
        .Produces<MobileVersionStatusDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapPost("/resume", async ([FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            Results.Ok(await service.ResumeAsync(ct).ConfigureAwait(false)))
        .WithName("ResumeMobileVersions")
        .WithSummary("Ends a pause of all conversions.")
        .Produces<MobileVersionStatusDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPost("/run-now", async ([FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.RunNowAsync(ct).ConfigureAwait(false)).ToResult())
        .WithName("RunMobileVersionsNow")
        .WithSummary("Starts the waiting automatic work now, outside the active hours, until a pause is set or the work is done.")
        .Produces<MobileVersionStatusDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireEffectiveAdministrator();

        group.MapPost("/estimate", async (MobileVersionEstimateRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.EstimateAsync(request, ct).ConfigureAwait(false)).ToResult())
        .WithName("EstimateMobileVersionRule")
        .WithSummary("Says what a High rule would make before it is saved: matching films, room needed and time at the measured speed.")
        .Produces<MobileVersionEstimateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapPost("/keep-all", async ([FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            Results.Ok(await service.KeepAllAsync(ct).ConfigureAwait(false)))
        .WithName("KeepAllPlannedMobileVersions")
        .WithSummary("Keeps every extra version that clean-up has planned to remove, as if each had been used today.")
        .Produces<MobileVersionStatusDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPost("/measure", async ([FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            Results.Accepted(uri: null, value: await service.RequestMeasurementAsync(ct).ConfigureAwait(false)))
        .WithName("MeasureMobileVersionSpeed")
        .WithSummary("Asks for the conversion speed of this computer to be measured again. The measurement runs in the background.")
        .Produces<MobileVersionStatusDto>(StatusCodes.Status202Accepted)
        .RequireEffectiveAdministrator();
    }

    private static void MapFilmVersions(RouteGroupBuilder group)
    {
        group.MapGet("/", async (Guid workId, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.GetFilmVersionsAsync(workId, ct).ConfigureAwait(false)).ToResult())
        .WithName("GetFilmVersions")
        .WithSummary("Returns the smaller copies of a film (Mobile, High) with state, size, what each holds and when it was last used.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireClientScope(ClientApiScopes.LibraryRead)
        .RequireCatalogueEntityAccess(ApplicationPermissionIds.LibraryRead, "Work", "workId");

        group.MapPost("/make-now", async (Guid workId, MakeMobileVersionNowRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.MakeNowAsync(workId, request, ct).ConfigureAwait(false)).ToResult())
        .WithName("MakeFilmVersionNow")
        .WithSummary("Puts a film's mobile version at the front of the queue.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireEditAccess();

        group.MapPost("/add-version", async (Guid workId, AddFilmVersionRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.AddVersionAsync(workId, request, ct).ConfigureAwait(false)).ToResult())
        .WithName("AddFilmVersion")
        .WithSummary("Adds an extra version (High) for a film, made on demand.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireEditAccess();

        group.MapPost("/remove", async (Guid workId, RemoveFilmVersionRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.RemoveAsync(workId, request, ct).ConfigureAwait(false)).ToResult())
        .WithName("RemoveFilmVersion")
        .WithSummary("Removes one version of a film; rules do not make it again.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEditAccess();

        group.MapPost("/cancel", async (Guid workId, CancelFilmVersionRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.CancelAsync(workId, request, ct).ConfigureAwait(false)).ToResult())
        .WithName("CancelFilmVersion")
        .WithSummary("Stops the copy being made for one film (or takes it off the queue); it is not made again until a person asks.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireEditAccess();

        group.MapPost("/keep-for-now", async (Guid workId, KeepFilmVersionForNowRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.KeepForNowAsync(workId, request, ct).ConfigureAwait(false)).ToResult())
        .WithName("KeepFilmVersionForNow")
        .WithSummary("The clean-up warning's Keep: the version counts as used today, so it is left for the whole unused period again.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEditAccess();

        group.MapPost("/keep", async (Guid workId, KeepFilmVersionRequest request, [FromServices] MobileVersionStatusService service, CancellationToken ct) =>
            (await service.KeepAsync(workId, request, ct).ConfigureAwait(false)).ToResult())
        .WithName("KeepFilmVersion")
        .WithSummary("Keeps one version of a film for good (or stops keeping it), so clean-up never removes it.")
        .Produces<FilmVersionsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEditAccess();
    }

    // Who may change a film's versions: the same people who may edit the film's details (administrators and applications granted
    // metadata write), and only for a film they may see.
    private static RouteHandlerBuilder RequireEditAccess(this RouteHandlerBuilder builder) =>
        builder
            .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataWrite)
            .RequireClientScope(ApplicationPermissionIds.MetadataWrite.Value)
            .RequireCatalogueEntityAccess(ApplicationPermissionIds.MetadataWrite, "Work", "workId");

    private static IResult ToResult<T>(this MobileVersionResult<T> result) =>
        result.Failure switch
        {
            null => Results.Ok(result.Value),
            MobileVersionFailure.NotFound => ApiErrors.NotFound(result.Message ?? "Not found."),
            MobileVersionFailure.Conflict => ApiErrors.Conflict(result.Message ?? "That cannot be done now."),
            _ => ApiErrors.BadRequest(result.Message ?? "That request is not valid."),
        };
}
