using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.LiveTv;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Paging;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Recording Live TV (spec live-tv-and-dvr WP4, WP5): book a showing or a series rule, "record this" while watching, the lists of upcoming,
/// recording now, recorded and problem recordings, the rules, where recordings are saved, and who may record. A person manages their own; an
/// administrator manages anyone's and sets the folder and the permissions. The Engine records with no screen open. The logic is in
/// <c>MediaEngine.Application.LiveTv</c>; these only map requests and answers.
/// </summary>
public static class LiveTvRecordingEndpoints
{
    private const int DefaultPage = 100;
    private const int MaxPage = 500;

    internal static IEndpointRouteBuilder MapLiveTvRecordingEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/livetv").WithTags("Live TV");

        group.MapPost("/recordings", async (
            ScheduleLiveTvRecordingRequest request,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            LiveTvCaller? caller = null;
            try
            {
                caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                var outcome = await recordings.ScheduleAsync(caller, request, ct).ConfigureAwait(false);
                var names = await recordings.ProfileNamesAsync(ct).ConfigureAwait(false);
                return Results.Ok(new ScheduleLiveTvRecordingResponse
                {
                    Recording = outcome.Recording is null ? null : LiveTvRecordingWire.ToDto(outcome.Recording, names, caller),
                    Rule = outcome.Rule is null ? null : LiveTvRecordingWire.ToDto(outcome.Rule, names, caller),
                    Booked = outcome.Booked,
                    Conflicts = outcome.Conflicts,
                    Note = outcome.Note,
                });
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal, caller);
            }
        })
        .WithName("ScheduleLiveTvRecording")
        .WithSummary("Books one showing, or makes a series rule (new episodes or all, keep last N, start early, end late). A showing the tuners cannot take is listed as a conflict, never dropped. Needs the recording permission.")
        .Produces<ScheduleLiveTvRecordingResponse>(StatusCodes.Status200OK)
        .Produces<LiveTvBusyResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapPost("/recordings/now", async (
            RecordLiveTvNowRequest request,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            LiveTvCaller? caller = null;
            try
            {
                caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                var recording = await recordings.RecordNowAsync(caller, request, ct).ConfigureAwait(false);
                var names = await recordings.ProfileNamesAsync(ct).ConfigureAwait(false);
                return Results.Ok(LiveTvRecordingWire.ToDto(recording, names, caller));
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal, caller);
            }
        })
        .WithName("RecordLiveTvNow")
        .WithSummary("Records a channel from now until its program ends (\"Record this\" while watching). Uses a second stream of the source, so it is refused with the tuners-busy sentence when there is none.")
        .Produces<LiveTvRecordingDto>(StatusCodes.Status200OK)
        .Produces<LiveTvBusyResponse>(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/recordings", async (
            string? state,
            string? show,
            bool? mine,
            int? limit,
            int? offset,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var statuses = LiveTvRecordingService.StatusesFor(state);
                if (statuses is { Count: 0 })
                {
                    return ApiErrors.BadRequest("State must be upcoming, now, recorded, problems or all.");
                }

                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                var paging = PagedRequest.From(offset, limit, DefaultPage, MaxPage);
                var newestFirst = state is not ("upcoming" or "now");
                var page = await recordings.ListAsync(caller, statuses, string.IsNullOrWhiteSpace(show) ? null : show, mine == true, paging.Limit, paging.Offset, newestFirst, ct).ConfigureAwait(false);
                var names = await recordings.ProfileNamesAsync(ct).ConfigureAwait(false);
                return Results.Ok(new LiveTvRecordingsResponse
                {
                    Total = page.Total,
                    Items = [.. page.Items.Select(item => LiveTvRecordingWire.ToDto(item, names, caller))],
                });
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("ListLiveTvRecordings")
        .WithSummary("Recordings by state: upcoming (booked and conflicts, soonest first), now, recorded (kept, newest first), problems (conflict, ended early, failed, missed) or all. A show key narrows to one show; a profile with a content limit never sees a program above it.")
        .Produces<LiveTvRecordingsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/recordings/shows", async (
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                var shows = await recordings.ShowsAsync(caller, ct).ConfigureAwait(false);
                return Results.Ok(new LiveTvRecordedShowsResponse { Items = [.. shows.Select(LiveTvRecordingWire.ToDto)] });
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("ListLiveTvRecordedShows")
        .WithSummary("The recorded programs grouped by show, for the Recorded list.")
        .Produces<LiveTvRecordedShowsResponse>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/recordings/summary", async (
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                return Results.Ok(await recordings.SummaryAsync(caller, ct).ConfigureAwait(false));
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("GetLiveTvRecordingSummary")
        .WithSummary("The Recordings page's numbers: whether the caller may record, whether recording is set up, counts, space used and free, and the plain low-space warning when new recordings are paused.")
        .Produces<LiveTvRecordingSummaryDto>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapDelete("/recordings/{recordingId:guid}", async (
            Guid recordingId,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                return await recordings.RemoveAsync(caller, recordingId, ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("That recording was not found.");
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("RemoveLiveTvRecording")
        .WithSummary("Cancels a booked recording, stops one that is running (what was recorded is kept) or clears a finished row from the list. A recording already filed in the library is removed there.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/recording-rules", async (
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                var rules = await recordings.ListRulesAsync(caller, ct).ConfigureAwait(false);
                var names = await recordings.ProfileNamesAsync(ct).ConfigureAwait(false);
                return Results.Ok(new LiveTvRecordingRulesResponse { Items = [.. rules.Select(rule => LiveTvRecordingWire.ToDto(rule, names, caller))] });
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("ListLiveTvRecordingRules")
        .WithSummary("The series rules: one list, no separate priority screen. A person sees their own; an administrator sees everyone's.")
        .Produces<LiveTvRecordingRulesResponse>(StatusCodes.Status200OK)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapPut("/recording-rules/{ruleId:guid}", async (
            Guid ruleId,
            UpdateLiveTvRecordingRuleRequest request,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                if (await recordings.UpdateRuleAsync(caller, ruleId, request, ct).ConfigureAwait(false) is not { } rule)
                {
                    return ApiErrors.NotFound("That rule was not found.");
                }

                var names = await recordings.ProfileNamesAsync(ct).ConfigureAwait(false);
                return Results.Ok(LiveTvRecordingWire.ToDto(rule, names, caller));
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("UpdateLiveTvRecordingRule")
        .WithSummary("Changes a rule's scope, keep last N, start early, end late or whether it is paused. Parts left out keep their value.")
        .Produces<LiveTvRecordingRuleDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapDelete("/recording-rules/{ruleId:guid}", async (
            Guid ruleId,
            HttpContext http,
            [FromServices] LiveTvCallerResolver callers,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            try
            {
                var caller = await callers.ResolveAsync(http, ct).ConfigureAwait(false);
                return await recordings.DeleteRuleAsync(caller, ruleId, ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("That rule was not found.");
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("DeleteLiveTvRecordingRule")
        .WithSummary("Deletes a rule and cancels the showings it booked that have not started. What was already recorded stays.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAuthorization(AuthPolicies.Authenticated);

        group.MapGet("/recording-settings", async (
            [FromServices] LiveTvRecordingSettingsService settings,
            CancellationToken ct) =>
            Results.Ok(ToDto(await settings.GetAsync(ct).ConfigureAwait(false))))
        .WithName("GetLiveTvRecordingSettings")
        .WithSummary("Where recordings are saved and which TV library they are filed into. Empty until an administrator chooses a folder.")
        .Produces<LiveTvRecordingSettingsDto>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPut("/recording-settings", async (
            SetLiveTvRecordingSettingsRequest request,
            [FromServices] LiveTvRecordingSettingsService settings,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(ToDto(await settings.SetFolderAsync(request.RecordingsFolder, ct).ConfigureAwait(false)));
            }
            catch (LiveTvRefusedException refusal)
            {
                return LiveTvEndpointResults.Refused(refusal);
            }
        })
        .WithName("SetLiveTvRecordingSettings")
        .WithSummary("Chooses the folder recordings are saved into. It must be inside a Managed folder of a TV library, so the Engine files each recording as TV by itself.")
        .Produces<LiveTvRecordingSettingsDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapGet("/recording-permissions", async (
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
        {
            var items = await recordings.ListPermissionsAsync(ct).ConfigureAwait(false);
            return Results.Ok(new LiveTvRecordingPermissionsResponse
            {
                Items =
                [
                    .. items.Select(item => new LiveTvRecordingPermissionDto
                    {
                        ProfileId = item.ProfileId,
                        Name = item.Name,
                        IsKids = item.IsKids,
                        IsAdministrator = item.IsAdministrator,
                        CanRecord = item.CanRecord,
                        IsDefault = item.IsDefault,
                    }),
                ],
            });
        })
        .WithName("ListLiveTvRecordingPermissions")
        .WithSummary("Every profile and whether it may record. A Kids profile may not unless the administrator allows it.")
        .Produces<LiveTvRecordingPermissionsResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        group.MapPut("/recording-permissions/{profileId:guid}", async (
            Guid profileId,
            SetLiveTvRecordingPermissionRequest request,
            [FromServices] LiveTvRecordingService recordings,
            CancellationToken ct) =>
            await recordings.SetPermissionAsync(profileId, request.CanRecord, ct).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("That profile was not found."))
        .WithName("SetLiveTvRecordingPermission")
        .WithSummary("Allows or stops one profile from recording. Sending no value goes back to the default (allowed, except for a Kids profile).")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        return routes;
    }

    private static LiveTvRecordingSettingsDto ToDto(RecordingDestination? destination) => new()
    {
        RecordingsFolder = destination?.Folder,
        DestinationLibraryId = destination?.LibraryId,
        DestinationLibraryName = destination?.LibraryName,
    };
}
