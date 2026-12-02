using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Approvals;
using MediaEngine.Api.Services.Events;
using MediaEngine.Application.WatchTogether;
using MediaEngine.Contracts.Approvals;
using MediaEngine.Contracts.WatchTogether;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// The administrator's Watch Together announcement choices (watch-together spec v2 WP8): the one "turn all off" switch (D20) and whether
/// announcements may name the title (D15, behind the same plain-words approval webhooks use). Where each event goes is the ordinary
/// Notifications routing and webhook list. A parent's choice for a Kid's profile is on the profile's own Watch Together settings (D18).
/// Server administrators only: a signed-in person who is an effective administrator.
/// </summary>
internal static class WatchTogetherAnnouncementEndpoints
{
    private const string Path = WatchTogetherRoutes.Base + "/announcements";

    internal static IEndpointRouteBuilder MapWatchTogetherAnnouncementEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(Path).WithTags("Watch Together").RequireEffectiveAdministrator();

        group.MapGet("", async (
                IWatchTogetherAnnouncementSettingsSource store,
                WatchTogetherAnnouncementReach reach,
                CancellationToken ct) =>
            Results.Ok(await ReadAsync(store, reach, ct).ConfigureAwait(false)))
            .WithName("GetWatchTogetherAnnouncementSettings")
            .WithSummary("The administrator's Watch Together announcement choices: the turn-all-off switch, whether titles are allowed, the events and how many webhooks receive them.")
            .Produces<WatchTogetherAnnouncementSettingsDto>(StatusCodes.Status200OK);

        group.MapPut("", async (
                WatchTogetherAnnouncementSettingsUpdateDto update,
                HttpContext http,
                IRequestAuthorityResolver authorities,
                IWatchTogetherAnnouncementSettingsSource store,
                ApprovalService approvals,
                WatchTogetherAnnouncementReach reach,
                CancellationToken ct) =>
            {
                var settings = await store.LoadAsync(ct).ConfigureAwait(false);
                if (update.AllowTitles == true && !settings.AllowTitles)
                {
                    // Putting a title in front of the outside is asked about in plain words first, the way a webhook is; one recorded approval of the same words covers it again.
                    var preview = approvals.PreviewWatchTogetherTitles();
                    var covered = await approvals.IsCoveredAsync(ApprovalKinds.WatchTogetherTitles, preview.ItemId, preview.StatementHash, ct).ConfigureAwait(false);
                    if (!covered)
                    {
                        if (!ApprovalService.HashMatches(update.ApprovalHash, preview.StatementHash))
                        {
                            return ApiErrors.ApprovalRequired([preview]);
                        }

                        var actor = await approvals.ResolveActorAsync(await authorities.ResolveAsync(http, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                        await approvals.RecordAsync(preview, ApprovalKinds.WatchTogetherTitles, preview.ItemId, actor, ct).ConfigureAwait(false);
                    }
                }

                if (update.AllOff is { } allOff)
                {
                    settings.AllOff = allOff;
                }

                if (update.AllowTitles is { } allowTitles)
                {
                    settings.AllowTitles = allowTitles;
                }

                await store.SaveAsync(settings, ct).ConfigureAwait(false);
                return Results.Ok(await ReadAsync(store, reach, ct).ConfigureAwait(false));
            })
            .WithName("UpdateWatchTogetherAnnouncementSettings")
            .WithSummary("Turn every outside connection for Watch Together off or on, or allow titles in announcements (asks for the plain-words approval first).")
            .Produces<WatchTogetherAnnouncementSettingsDto>(StatusCodes.Status200OK)
            .Produces<ApprovalRequiredResponse>(StatusCodes.Status409Conflict);

        return routes;
    }

    private static async Task<WatchTogetherAnnouncementSettingsDto> ReadAsync(
        IWatchTogetherAnnouncementSettingsSource store, WatchTogetherAnnouncementReach reach, CancellationToken ct)
    {
        var settings = await store.LoadAsync(ct).ConfigureAwait(false);
        var receiving = await reach.CountReceivingWebhooksAsync(ct).ConfigureAwait(false);

        return new WatchTogetherAnnouncementSettingsDto
        {
            AllOff = settings.AllOff,
            AllowTitles = settings.AllowTitles,
            WebhookCount = receiving,
            Events =
            [
                .. LibraryEvents.All
                    .Where(entry => ApplicationEventRegistry.IsWatchTogether(entry.EventType) && entry.Notification is not null)
                    .Select(entry => new WatchTogetherAnnouncementEventDto
                    {
                        Id = entry.EventType,
                        Title = entry.Notification!.Title,
                        Description = entry.Notification.Description,
                    }),
            ],
        };
    }
}
