using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Application.Backups;
using MediaEngine.Contracts.Backups;
using MediaEngine.Contracts.System;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

/// <summary>
/// Backup destinations (Developer tools spec WP25): the schedule and "keep the last N", where backups are copied, a backup run on
/// demand, and restoring from a destination. Backups are plain files and are never encrypted (Backup and restore spec D15).
/// </summary>
public static class BackupDestinationEndpoints
{
    internal static IEndpointRouteBuilder MapBackupDestinationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/backup").WithTags("System");

        group.MapGet("/settings", async ([FromServices] BackupSettingsManager manager, CancellationToken ct) =>
            Results.Ok(await manager.GetAsync(ct).ConfigureAwait(false)))
        .WithName("GetBackupSettings")
        .WithSummary("The backup schedule, how many backups are kept, and each destination with its state and last checked copy.")
        .Produces<BackupSettingsResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        group.MapPut("/settings", async (UpdateBackupSettingsRequest request, [FromServices] BackupSettingsManager manager, CancellationToken ct) =>
        {
            var problem = await manager.UpdateAsync(request, ct).ConfigureAwait(false);
            return problem is null
                ? Results.Ok(await manager.GetAsync(ct).ConfigureAwait(false))
                : ApiErrors.BadRequest(problem);
        })
        .WithName("UpdateBackupSettings")
        .WithSummary("Changes the backup schedule, retention or which destinations receive each backup. Parts left out keep their value.")
        .Produces<BackupSettingsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        group.MapPost("/destinations", async (SaveBackupDestinationRequest request, [FromServices] BackupSettingsManager manager, CancellationToken ct) =>
        {
            var problem = await manager.SaveDestinationAsync(request, ct).ConfigureAwait(false);
            return problem is null
                ? Results.Ok(await manager.GetAsync(ct).ConfigureAwait(false))
                : ApiErrors.BadRequest(problem);
        })
        .WithName("SaveBackupDestination")
        .WithSummary("Adds a backup destination (another folder, a network share, S3-compatible storage or WebDAV), or changes one when an id is given. A web destination needs the host to be confirmed; its login is stored encrypted and never returned.")
        .Produces<BackupSettingsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministratorInPerson();

        group.MapDelete("/destinations/{destinationId}", async (string destinationId, [FromServices] BackupSettingsManager manager, CancellationToken ct) =>
            await manager.RemoveDestinationAsync(destinationId, ct).ConfigureAwait(false)
                ? Results.Ok(await manager.GetAsync(ct).ConfigureAwait(false))
                : ApiErrors.NotFound("That destination was not found."))
        .WithName("RemoveBackupDestination")
        .WithSummary("Stops using a destination that was added and forgets its login. Copies already there are left alone.")
        .Produces<BackupSettingsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministratorInPerson();

        group.MapPost("/run", async ([FromServices] BackupOrchestrator orchestrator, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await orchestrator.RunAsync(ct).ConfigureAwait(false));
            }
            catch (InvalidOperationException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
        })
        .WithName("RunBackupNow")
        .WithSummary("Makes a backup now and copies it to every switched-on destination, checking each copy.")
        .Produces<BackupRunResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRun);

        group.MapPost("/destinations/{destinationId}/test", async (string destinationId, [FromServices] BackupOrchestrator orchestrator, CancellationToken ct) =>
            orchestrator.Find(destinationId) is { } destination
                ? Results.Ok(await orchestrator.TestAsync(destination, ct).ConfigureAwait(false))
                : ApiErrors.NotFound("That destination was not found."))
        .WithName("TestBackupDestination")
        .WithSummary("Checks that a destination can be reached and written to.")
        .Produces<BackupDestinationTestResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRun);

        group.MapGet("/destinations/{destinationId}/backups", async (string destinationId, [FromServices] BackupOrchestrator orchestrator, CancellationToken ct) =>
        {
            if (orchestrator.Find(destinationId) is not { } destination)
            {
                return ApiErrors.NotFound("That destination was not found.");
            }

            try
            {
                var held = await destination.ListAsync(ct).ConfigureAwait(false);
                return Results.Ok(new DestinationBackupsResponse
                {
                    Items = [.. held
                        .Where(item => item.Name.StartsWith("tuvima-backup-", StringComparison.Ordinal)
                            && item.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(item => item.ModifiedAt)
                        .Select(item => new DestinationBackupDto
                        {
                            Name = item.Name,
                            SizeBytes = item.SizeBytes,
                            ModifiedAt = item.ModifiedAt,
                        })],
                });
            }
            catch (BackupDestinationException ex)
            {
                return ApiErrors.Problem(StatusCodes.Status502BadGateway, "Destination unavailable", ex.Message);
            }
        })
        .WithName("ListBackupDestinationBackups")
        .WithSummary("The backups a destination holds, newest first.")
        .Produces<DestinationBackupsResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status502BadGateway)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        group.MapPost("/restore-from-destination", async (RestoreFromDestinationRequest request, [FromServices] BackupOrchestrator orchestrator, CancellationToken ct) =>
        {
            if (orchestrator.Find(request.DestinationId) is not { } destination)
            {
                return ApiErrors.NotFound("That destination was not found.");
            }

            try
            {
                return Results.Ok(await orchestrator.RestoreFromDestinationAsync(destination, request.Name, ct, request.KeysPin).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or BackupDestinationException or FileNotFoundException or ArgumentException)
            {
                return ApiErrors.BadRequest(ex is FileNotFoundException ? "That backup was not found at the destination." : ex.Message);
            }
        })
        .WithName("RestoreBackupFromDestination")
        .WithSummary("Fetches a backup from a destination and stages it for restore at the next start, with the same safety checks as an uploaded backup. A copy made by an older version (sealed) is refused with a clear message.")
        .Produces<ScheduleRestoreResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();

        MapTuvimaCloud(group);
        return routes;
    }

    /// <summary>The Tuvima Cloud backup card (spec tuvima-cloud-backup): status, on/off, the passphrase, and Back up now. The passphrase is never returned or logged.</summary>
    private static void MapTuvimaCloud(RouteGroupBuilder group)
    {
        var cloud = group.MapGroup("/cloud");

        cloud.MapGet("/", async ([FromServices] TuvimaCloudBackupManager manager, CancellationToken ct) =>
            Results.Ok(await manager.GetStatusAsync(ct).ConfigureAwait(false)))
        .WithName("GetTuvimaCloudBackup")
        .WithSummary("The Tuvima Cloud backup card: on or off, whether the plan includes it, whether a passphrase is set, the last backup and what Tuvima Cloud holds (dates and sizes only).")
        .Produces<TuvimaCloudBackupStatusResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        cloud.MapPut("/enabled", async (SetTuvimaCloudBackupEnabledRequest request, [FromServices] TuvimaCloudBackupManager manager, CancellationToken ct) =>
        {
            var problem = await manager.SetEnabledAsync(request.Enabled, ct).ConfigureAwait(false);
            return problem is null ? Results.Ok(await manager.GetStatusAsync(ct).ConfigureAwait(false)) : ApiErrors.BadRequest(problem);
        })
        .WithName("SetTuvimaCloudBackupEnabled")
        .WithSummary("Switches Tuvima Cloud backup on or off. Turning it on needs a plan that includes it and a passphrase. Like adding a destination, it needs the administrator in person.")
        .Produces<TuvimaCloudBackupStatusResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministratorInPerson();

        cloud.MapPut("/passphrase", async (SetTuvimaCloudPassphraseRequest request, [FromServices] TuvimaCloudBackupManager manager, CancellationToken ct) =>
        {
            var problem = await manager.SetPassphraseAsync(request, ct).ConfigureAwait(false);
            return problem is null ? Results.Ok(await manager.GetStatusAsync(ct).ConfigureAwait(false)) : ApiErrors.BadRequest(problem);
        })
        .WithName("SetTuvimaCloudBackupPassphrase")
        .WithSummary("Sets the passphrase that seals Tuvima Cloud backups. Only a key made from it is kept on this computer; the passphrase is not stored and cannot be recovered. The owner must confirm that.")
        .Produces<TuvimaCloudBackupStatusResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministratorInPerson();

        cloud.MapPost("/passphrase-strength", ([FromBody] TuvimaCloudPassphraseStrengthRequest request) =>
            Results.Ok(TuvimaCloudBackupManager.Strength(request.Passphrase)))
        .WithName("CheckTuvimaCloudBackupPassphrase")
        .WithSummary("A plain-words hint on how hard a passphrase is to guess. Nothing is stored.")
        .Produces<TuvimaCloudPassphraseStrengthResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        cloud.MapPost("/run", async ([FromServices] TuvimaCloudBackupManager manager, CancellationToken ct) =>
        {
            try
            {
                var (problem, run) = await manager.RunNowAsync(ct).ConfigureAwait(false);
                return problem is null ? Results.Ok(run) : ApiErrors.BadRequest(problem);
            }
            catch (InvalidOperationException ex)
            {
                return ApiErrors.Conflict(ex.Message);
            }
        })
        .WithName("RunTuvimaCloudBackupNow")
        .WithSummary("Backs up to Tuvima Cloud now, sealed with the passphrase's key. Other destinations are not touched.")
        .Produces<BackupRunResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRun);
    }
}
