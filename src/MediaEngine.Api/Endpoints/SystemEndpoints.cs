using MediaEngine.Api.DependencyInjection;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Application.Backups;
using MediaEngine.Application.Diagnostics;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.ScheduledTasks;
using MediaEngine.Application.Setup;
using MediaEngine.Application.Upkeep;
using MediaEngine.Contracts.Operations;
using MediaEngine.Contracts.System;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Backup;
using MediaEngine.Storage.Contracts;
using Microsoft.AspNetCore.Mvc;
using SystemStatusResponse = MediaEngine.Contracts.System.SystemStatusResponse;

namespace MediaEngine.Api.Endpoints;

public static class SystemEndpoints
{
    // Version sourced from the assembly at startup (see LibraryVersion) — no hard-coded string to forget to bump.
    private static readonly string AppVersion = LibraryVersion.Current;

    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        // No auth required — allows external apps to verify the URL is reachable.
        app.MapGet("/system/status", ([FromServices] IConfigurationLoader configLoader) =>
        {
            var core = configLoader.LoadCore();
            return Results.Ok(new SystemStatusResponse
            {
                Status = "ok",
                Version = AppVersion,
                Language = core?.Language.Metadata ?? "en",
            });
        })
        .WithTags("System")
        .WithName("GetSystemStatus")
        .WithSummary("Returns service health and version. Used by external apps to test connectivity.")
        .Produces<SystemStatusResponse>(StatusCodes.Status200OK)
        .AllowAnonymous();

        // Unlike /system/status this is administrator-only: it tells the Dashboard whether to offer the development-only
        // Settings pages. The action exists in every build; a release Engine answers false for both.
        app.MapGet("/system/development-tools", (IHostEnvironment environment) =>
        {
            var offered = environment.OffersDevelopmentEndpoints();
            return Results.Ok(new DevelopmentToolsResponse(EnrichmentTester: offered, DevelopmentData: offered));
        })
        .WithTags("System")
        .WithName("GetDevelopmentTools")
        .WithSummary("Reports whether this Engine offers the development-only actions behind the Enrichment Tester and Development data pages.")
        .Produces<DevelopmentToolsResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator(surfaceUnlock: false);

        app.MapGet("/system/readiness", async (
            string? category,
            StartupReadinessService readiness,
            CancellationToken ct) => !string.IsNullOrWhiteSpace(category) && !StartupReadinessService.Categories.Contains(category.Trim())
                ? (IResult)ApiErrors.BadRequest($"Unknown readiness category '{category}'. Known: {string.Join(", ", StartupReadinessService.Categories.Order())}.")
                : Results.Ok(await readiness.GetAsync(category, ct).ConfigureAwait(false)))
        .WithTags("System")
        .WithName("GetStartupReadiness")
        .WithSummary("Reports database, configuration, storage, model, provider, and worker readiness; ?category=storage runs only the folder checks.")
        .Produces<StartupReadinessResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.SystemStatusRead);

        app.MapGet("/system/scheduled-tasks", async (
            IScheduledTaskRegistry registry,
            IScheduledTaskRunRepository runs,
            CancellationToken ct) => Results.Ok(await ScheduledTaskListBuilder.BuildAsync(registry, runs, DateTimeOffset.Now, ct).ConfigureAwait(false)))
        .WithTags("System")
        .WithName("GetScheduledTasks")
        .WithSummary("Lists every recurring task with its schedule, last run and next run.")
        .Produces<ScheduledTaskListResponse>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.SystemStatusRead);

        app.MapGet("/system/resources", (SystemResourcesService resources) =>
            Results.Ok(resources.Read(AppVersion)))
        .WithTags("System")
        .WithName("GetSystemResources")
        .WithSummary("Reads Engine version, uptime, processor and memory use, and disk space for the library and the data store. Local only.")
        .Produces<MediaEngine.Contracts.Settings.SystemResourcesDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.SystemStatusRead);

        app.MapGet("/system/activity-status", async (
            IMediaOperationRepository operations,
            CancellationToken ct) =>
        {
            var queue = await operations.GetQueueAsync(null, 200, ct);
            var active = queue
                .Where(operation => operation.Status.Equals(MediaOperationStatus.Leased, StringComparison.OrdinalIgnoreCase)
                                    || operation.Status.Equals(MediaOperationStatus.Running, StringComparison.OrdinalIgnoreCase))
                .OrderBy(operation => operation.Priority)
                .ThenByDescending(operation => operation.UpdatedAt)
                .Take(50)
                .Select(ToSystemActivityOperation)
                .ToList();

            return Results.Ok(active);
        })
        .WithTags("System")
        .WithName("GetSystemActivityStatus")
        .WithSummary("Returns sanitized active Engine operations for the Dashboard activity indicator.")
        .Produces<List<SystemActivityOperationDto>>(StatusCodes.Status200OK)
        .RequireHumanOrApplicationPermission(ApplicationPermissionIds.SystemActivityRead);

        app.MapGet("/system/backups", (DatabaseBackupService backups) =>
            Results.Ok(backups.List()))
        .WithTags("System")
        .WithName("ListBackups")
        .WithSummary("Lists server-side database and configuration backup archives.")
        .Produces<IReadOnlyList<BackupArchiveDto>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        app.MapGet("/system/backups/state", async (
            [FromServices] PersonalStateBackupRepository personalState,
            [FromServices] WaitingPersonalStateRepository waiting,
            [FromServices] IKeptFixRepository keptFixes,
            [FromServices] IConfigurationLoader configLoader,
            [FromServices] MediaEngine.Application.Services.IIngestionQueueProgressService ingestion,
            CancellationToken ct) =>
            Results.Ok(await BuildBackupStateAsync(personalState, waiting, keptFixes, configLoader, ingestion, ct)))
        .WithTags("System")
        .WithName("GetBackupState")
        .WithSummary("Counts for the Backup screen: titles a restore can match by exact file only, the waiting period, how many restored items still wait for their files, how many fixes the next backup will hold, and the latest restore with how its fixes went. Counts only; it names no title.")
        .Produces<BackupStateDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        app.MapPut("/system/backups/waiting-period", async (
            UpdateWaitingPeriodRequest request,
            [FromServices] PersonalStateBackupRepository personalState,
            [FromServices] WaitingPersonalStateRepository waiting,
            [FromServices] IKeptFixRepository keptFixes,
            [FromServices] IConfigurationLoader configLoader,
            [FromServices] MediaEngine.Application.Services.IIngestionQueueProgressService ingestion,
            CancellationToken ct) =>
        {
            if (request.Days is < MissingFileRetentionLimits.MinDays or > MissingFileRetentionLimits.MaxDays)
            {
                return ApiErrors.BadRequest(
                    $"Choose between {MissingFileRetentionLimits.MinDays} and {MissingFileRetentionLimits.MaxDays} days.");
            }

            var maintenance = configLoader.LoadMaintenance();
            maintenance.MissingFileRetentionDays = request.Days;
            configLoader.SaveMaintenance(maintenance);
            return Results.Ok(await BuildBackupStateAsync(personalState, waiting, keptFixes, configLoader, ingestion, ct));
        })
        .WithTags("System")
        .WithName("UpdateBackupWaitingPeriod")
        .WithSummary("Changes how many days restored progress waits for its files before it is cleared (7 to 3650).")
        .Produces<BackupStateDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        app.MapGet("/system/data-store-version", (DataStoreVersionRepository versions) =>
        {
            var current = versions.GetCurrent();
            return Results.Ok(current is null
                ? new DataStoreVersionDto(0, string.Empty, null)
                : new DataStoreVersionDto(current.Number, current.Name, current.AppliedAt));
        })
        .WithTags("System")
        .WithName("GetDataStoreVersion")
        .WithSummary("Reports the latest upgrade step applied to the data store and when it ran; step 0 means none is recorded yet.")
        .Produces<DataStoreVersionDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        app.MapPost("/system/backups", async (
            DatabaseBackupService backups,
            [Microsoft.AspNetCore.Mvc.FromServices] INotificationPublisher notifications,
            CancellationToken ct,
            [Microsoft.AspNetCore.Mvc.FromBody] CreateBackupRequest? request = null) =>
        {
            if (request?.KeysPin is { } pin && (pin.Length != 4 || !pin.All(char.IsAsciiDigit)))
            {
                return ApiErrors.BadRequest("The PIN for keys must be four digits.");
            }

            string path;
            try
            {
                path = await backups.CreateAsync(ct, request?.KeysPin).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                notifications.Publish(new NotificationRequest(
                    NotificationEventIds.BackupFailed,
                    "manual",
                    "A backup could not be written. Check that the backup folder exists and the drive has free space, then try again."));
                throw;
            }

            notifications.Publish(new NotificationRequest(NotificationEventIds.BackupCompleted, "manual", "A backup was written."));
            return Results.Ok(new BackupArchiveDto(
                Path.GetFileName(path),
                File.GetCreationTimeUtc(path),
                new FileInfo(path).Length));
        })
        .WithTags("System")
        .WithName("CreateBackup")
        .WithSummary("Creates a consistent SQLite and non-secret configuration backup.")
        .Produces<BackupArchiveDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRun);

        app.MapGet("/system/backups/{fileName}", (string fileName, DatabaseBackupService backups) =>
        {
            try
            {
                var path = backups.ResolveArchive(fileName);
                return (IResult)Results.File(path, "application/zip", Path.GetFileName(path));
            }
            catch (ArgumentException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
            catch (FileNotFoundException)
            {
                return (IResult)ApiErrors.NotFound("Backup archive was not found.");
            }
        })
        .WithTags("System")
        .WithName("DownloadBackup")
        .WithSummary("Downloads a previously created backup archive.")
        .Produces(StatusCodes.Status200OK, contentType: "application/zip")
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        app.MapPost("/system/backups/validate", (ScheduleRestoreRequest request, DatabaseBackupService backups) =>
        {
            try
            {
                return (IResult)Results.Ok(backups.ValidateRestore(request.FileName));
            }
            catch (ArgumentException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
            catch (FileNotFoundException)
            {
                return (IResult)ApiErrors.NotFound("Backup archive was not found.");
            }
            catch (InvalidDataException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithTags("System")
        .WithName("ValidateBackupRestore")
        .WithSummary("Runs a non-destructive restore drill against a backup archive.")
        .Produces<RestoreValidationResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRead);

        app.MapPost("/system/backups/restore/folders", (ScheduleRestoreRequest request, DatabaseBackupService backups) =>
        {
            try
            {
                return (IResult)Results.Ok(backups.FindMissingFolders(request.FileName));
            }
            catch (ArgumentException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
            catch (FileNotFoundException)
            {
                return (IResult)ApiErrors.NotFound("Backup archive was not found.");
            }
            catch (InvalidDataException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithTags("System")
        .WithName("ListBackupRestoreMissingFolders")
        .WithSummary("Lists the library folders of a backup that this computer cannot find, so a restore can ask where each one is now. Names folders only; nothing is staged.")
        .Produces<IReadOnlyList<RestoreFolderDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRestore);

        app.MapPost("/system/backups/restore", (ScheduleRestoreRequest request, DatabaseBackupService backups) =>
        {
            try
            {
                return (IResult)Results.Ok(backups.ScheduleRestore(request.FileName, request.KeysPin, request.FolderMoves));
            }
            catch (ArgumentException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
            catch (FileNotFoundException)
            {
                return (IResult)ApiErrors.NotFound("Backup archive was not found.");
            }
            catch (InvalidDataException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                return (IResult)ApiErrors.BadRequest(ex.Message);
            }
        })
        .WithTags("System")
        .WithName("ScheduleBackupRestore")
        .WithSummary("Validates and stages a backup for application on the next Engine restart.")
        .Produces<ScheduleRestoreResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.BackupRestore);

        return app;
    }

    private static async Task<BackupStateDto> BuildBackupStateAsync(
        PersonalStateBackupRepository personalState,
        WaitingPersonalStateRepository waiting,
        IKeptFixRepository keptFixes,
        IConfigurationLoader configLoader,
        MediaEngine.Application.Services.IIngestionQueueProgressService ingestion,
        CancellationToken ct)
    {
        var latest = waiting.GetLatestRestore();
        var rebuild = RestoreRebuildStatus.Describe(
            configLoader.LoadLibraries(),
            latest is not null,
            string.Equals(ingestion.Current.State, "working", StringComparison.OrdinalIgnoreCase),
            Directory.Exists);
        var fixes = latest is null ? new KeptFixCounts(0, 0, 0) : await keptFixes.GetCountsAsync(ct);
        return new BackupStateDto(
            personalState.CountTitlesRecognisedByFileOnly(ct),
            configLoader.LoadMaintenance().MissingFileRetentionDays,
            waiting.CountWaiting(includeWithheld: true),
            latest is null
                ? null
                : new LatestRestoreDto(
                    latest.RestoredAt, latest.BackupFileName, latest.AppliedRows, latest.AttachedRows, latest.YieldedRows, latest.PurgedRows,
                    rebuild.Rebuilding, rebuild.FoldersScanning, rebuild.FoldersOffline,
                    fixes.Applied, fixes.SentToReview, fixes.Waiting, fixes.BeingApplied, fixes.KeptCurrent),
            personalState.CountKeptFixes(ct));
    }

    private static SystemActivityOperationDto ToSystemActivityOperation(MediaOperation operation) => new()
    {
        Id = operation.Id,
        OperationType = operation.OperationType,
        OperationKind = operation.OperationKind,
        Status = operation.Status,
        Stage = operation.Stage,
        ProgressPercent = operation.ProgressPercent,
        ItemsTotal = operation.ItemsTotal,
        ItemsCompleted = operation.ItemsCompleted,
        UpdatedAt = operation.UpdatedAt,
    };
}
