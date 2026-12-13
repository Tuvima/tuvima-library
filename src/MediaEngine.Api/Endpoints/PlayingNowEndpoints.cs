using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Playback;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// What is being watched and prepared right now, across every account and profile, and the two ways to stop it (playing-now spec D3,
/// D5, D7). Administrators only. Stopping never touches source media: at most it discards a half-built streaming copy, which is a cache.
/// </summary>
internal static class PlayingNowEndpoints
{
    internal static void MapPlayingNow(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/playback/playing-now").WithTags("Playback");

        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context).ConfigureAwait(false);
        });

        group.MapGet("/history", (int days, string kind, string? date, [FromServices] DeliveryDiagnostics diagnostics, CancellationToken ct) =>
        {
            DateOnly? end = null;
            if (!string.IsNullOrEmpty(date))
            {
                if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var parsed) || parsed.Year is < 2000 or > 9998)
                {
                    return ApiErrors.BadRequest("Use a calendar date in yyyy-MM-dd format.");
                }

                end = parsed;
            }
            if (days is < 1 or > 30 || kind is not ("watch" or "listen"))
            {
                return ApiErrors.BadRequest("Choose watch or listen and a period of 1 to 30 days.");
            }

            return Results.Ok(diagnostics.Report(days, kind, end, ct));
        }).WithName("DeliveryHistory").WithSummary("Summarizes confirmed playback in server calendar days.")
          .Produces<DeliveryReportDto>().RequireAdmin();

        group.MapGet("/performance", ([FromServices] DeliveryDiagnostics diagnostics) => Results.Ok(diagnostics.Performance()))
            .WithName("PlaybackPerformance").WithSummary("Returns the last fifteen minutes of Engine and conversion load.")
            .Produces<ServerLoadDto[]>().RequireAdmin();

        group.MapPost("/retention", async (int days, [FromServices] DeliveryDiagnostics diagnostics, CancellationToken ct) =>
        {
            if (days is not (0 or 1 or 7 or 30))
            {
                return ApiErrors.BadRequest("Choose 0, 1, 7 or 30 days of history.");
            }

            await diagnostics.SetRetentionAsync(days, ct).ConfigureAwait(false);
            return Results.NoContent();
        }).WithName("SetDeliveryRetention").WithSummary("Changes local delivery history retention and removes expired intervals.")
          .Produces(StatusCodes.Status204NoContent).RequireAdmin();

        group.MapGet("", async (
            [FromServices] PlayingNowReadService read,
            CancellationToken ct) => Results.Ok(await read.GetAsync(ct).ConfigureAwait(false)))
            .WithName("GetPlayingNow").WithSummary("Returns everything being watched or prepared right now.")
            .Produces<PlayingNowDto>().RequireAdmin();

        group.MapPost("/{id:guid}/stop", async (
            Guid id,
            string? token,
            IConfigurationLoader configuration,
            [FromServices] PlaybackActivityRegistry registry) =>
            await registry.StopCheckedAsync(id, token, TimeSpan.FromMinutes(Math.Max(1,
                configuration.LoadTranscoding().PausedCountsAsWatchingMinutes))).ConfigureAwait(false) ? Results.NoContent() : ApiErrors.NotFound("Not found."))
            .WithName("StopPlayingNowEncode").WithSummary("Stops one encode at once and frees the processor.")
            .Produces(StatusCodes.Status204NoContent)
            .RequireAdmin();

        group.MapPost("/stop-unwatched", async (
            [FromServices] PlaybackActivityRegistry registry,
            IConfigurationLoader configuration) =>
        {
            var pausedFor = TimeSpan.FromMinutes(Math.Max(1, configuration.LoadTranscoding().PausedCountsAsWatchingMinutes));
            return Results.Ok(new StopUnwatchedResultDto { Stopped = await registry.StopUnwatchedAsync(pausedFor).ConfigureAwait(false) });
        }).WithName("StopUnwatchedPlayingNow").WithSummary("Stops every playback encode nobody is watching.")
          .Produces<StopUnwatchedResultDto>().RequireAdmin();
    }
}
