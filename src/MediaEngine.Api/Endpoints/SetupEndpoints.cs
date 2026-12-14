using System.Security.Claims;
using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Networking;
using MediaEngine.Api.Services.Security;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Application.Backups;
using MediaEngine.Application.Networking;
using MediaEngine.Application.Playback;
using MediaEngine.Application.ProviderStatus;
using MediaEngine.Application.Settings;
using MediaEngine.Application.Setup;
using MediaEngine.Application.Tools;
using MediaEngine.Contracts.Playback;
using MediaEngine.Contracts.Settings;
using MediaEngine.Contracts.Setup;
using MediaEngine.Contracts.System;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Identity.Contracts;
using MediaEngine.Storage;
using MediaEngine.Storage.Configuration;
using Microsoft.AspNetCore.Mvc;

namespace MediaEngine.Api.Endpoints;

public static class SetupEndpoints
{
    public static IEndpointRouteBuilder MapSetupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/setup/v1").WithTags("Setup")
            .RequireAuthorization(AuthPolicies.DashboardService);

        group.MapGet("/status", async (SetupSessionService sessions, CancellationToken ct) =>
            Results.Ok(await sessions.GetStatusAsync(ct).ConfigureAwait(false)))
            .Produces<SetupStatusDto>();

        group.MapGet("/locale", async (HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, IConfigurationLoader configuration, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct))
            {
                return Results.Unauthorized();
            }
            var core = configuration.LoadCore();
            return Results.Ok(new SetupLocaleDto(core.Language.Display, core.Language.Metadata, core.Country));
        }).Produces<SetupLocaleDto>();
        group.MapPut("/locale", async (SetupLocaleDto request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, IConfigurationLoader configuration, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct))
            {
                return Results.Unauthorized();
            }
            try
            {
                var display = System.Globalization.CultureInfo.GetCultureInfo(request.DisplayLanguage);
                var metadata = System.Globalization.CultureInfo.GetCultureInfo(request.MetadataLanguage);
                var region = new System.Globalization.RegionInfo(request.Country);
                if (string.IsNullOrEmpty(display.Name) || string.IsNullOrEmpty(metadata.Name))
                {
                    return ApiErrors.BadRequest("Choose a language and country.");
                }
                var normalized = new SetupLocaleDto(display.Name, metadata.Name, region.TwoLetterISORegionName);
#if DEBUG
                var protection = context.RequestServices.GetService<MediaEngine.Api.DevSupport.RealMediaProtectionService>();
                if (protection is not null)
                {
                    await protection.SaveLocaleAsync(normalized, configuration, ct);
                }
                else
#endif
                {
                    var core = configuration.LoadCore();
                    core.Language.Display = normalized.DisplayLanguage;
                    core.Language.Metadata = normalized.MetadataLanguage;
                    core.Country = normalized.Country;
                    configuration.SaveCore(core);
                }
                return Results.Ok(normalized);
            }
            catch (ArgumentException) { return ApiErrors.BadRequest("The language or country is not recognized."); }
        }).Produces<SetupLocaleDto>();

        group.MapGet("/server-identity", async (HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, IConfigurationLoader configuration, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct))
            {
                return Results.Unauthorized();
            }
            return Results.Ok(ServerIdentityService.Read(configuration));
        }).Produces<SetupServerIdentityDto>();

        group.MapPut("/server-identity", async (SetupServerIdentityDto request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, IConfigurationLoader configuration, OnboardingRepository onboarding,
            CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct))
            {
                return Results.Unauthorized();
            }
            var (saved, error) = ServerIdentityService.Save(configuration, request);
            if (saved is null)
            {
                return ApiErrors.BadRequest(error!);
            }
            await onboarding.SetStepAsync("welcome", "passed", $"This server is called \"{saved.ServerName}\" and shows up on your home network as {saved.HostName}.local.", null, null, ct).ConfigureAwait(false);
            return Results.Ok(saved);
        }).Produces<SetupServerIdentityDto>();

        group.MapPost("/begin", async (SetupBeginRequest? request, SetupSessionService sessions, CancellationToken ct) =>
        {
            // The Dashboard (service credential) classifies the visitor; a missing value counts as remote.
            var result = await sessions.BeginAsync(request?.OriginalClientIngress, ct).ConfigureAwait(false);
            if (result.Started is not null)
            {
                return Results.Ok(result.Started);
            }

            return result.Refusal is not null
                ? Results.Json(result.Refusal, statusCode: StatusCodes.Status403Forbidden)
                : ApiErrors.Conflict("Setup has already been secured by an administrator account.");
        }).Produces<SetupStartResponse>()
            .Produces<SetupBeginRefusalDto>(StatusCodes.Status403Forbidden)
            .RequireRateLimiting("authentication");

        group.MapPost("/preflight", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            SetupPreflightService preflight, OnboardingRepository onboarding, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            var result = await preflight.RunAsync(ct).ConfigureAwait(false);
            // The check passing leaves the Tools step open (in progress) so the person sees it; Continue on that step passes it.
            var existing = onboarding.Get().Steps.FirstOrDefault(step => step.Key == "tools");
            await onboarding.SetStepAsync(
                "tools", result.Passed ? (existing?.Status == "passed" ? "passed" : "in_progress") : "blocked",
                result.Passed ? "Required storage and configuration checks passed." : "One or more required paths are blocked.",
                result.Passed ? null : "/setup?step=tools", null, ct).ConfigureAwait(false);
            return Results.Ok(result);
        }).Produces<SetupPreflightDto>();

        // The server check's tools list on its own, so setup can follow a download's progress without repeating the path checks.
        group.MapGet("/tools", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] IToolRequirementsService tools, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await tools.GetAsync(ct).ConfigureAwait(false));
        }).Produces<ToolRequirementsDto>();

        // The Graphics hardware row on the Tools step (playback-path spec D11): tests the graphics encoders once FFmpeg is ready and returns
        // what was found. It never blocks the step and changes nothing.
        group.MapPost("/tools/graphics-hardware", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] IFFmpegService ffmpeg, [FromServices] IConfigurationLoader configuration, [FromServices] TimeProvider clock, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            var mode = configuration.LoadTranscoding().HardwareAcceleration;
            return Results.Ok(await Task.Run(() => GraphicsHardwareReport.Test(ffmpeg, mode, clock), ct).ConfigureAwait(false));
        }).Produces<GraphicsHardwareDto>();

        // The first "Checking your system" screen: measures how many videos this computer can convert at once and keeps the answer as the
        // default for "Maximum active encodes". Never blocks setup: a failed test keeps the safe default of 1.
        group.MapPost("/system-check", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] PlaybackCapacityBenchmark benchmark, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await benchmark.RunAsync(apply: true, ct).ConfigureAwait(false));
        }).Produces<PlaybackCapacityDto>();

        group.MapPost("/administrator", async (
            SetupAdministratorRequest request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, IFirstPartyIdentityService identity,
            IContainerProbe container, OnboardingRepository onboarding, DashboardAuthorityProjector projector, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            // The first administrator is never created for a visitor with clear evidence of being outside the home network.
            if (MediaEngine.Domain.Authorization.ClientIngress.IsClearlyOutside(request.OriginalClientIngress))
            {
                return Results.Json(
                    new SetupBeginRefusalDto(SetupBeginRefusalReasons.RemoteRefused, "Setup has to be finished from your home network."),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (await identity.IsAdministratorConfiguredAsync(ct).ConfigureAwait(false))
            {
                await onboarding.SetStepAsync("profile", "passed", "Administrator account is configured.", null, null, ct).ConfigureAwait(false);
                return Results.Ok(new SetupAdministratorResponse(false, []));
            }
            try
            {
                var signIn = string.IsNullOrWhiteSpace(request.SignIn)
                    ? SetupSignInModes.Password
                    : request.SignIn.Trim().ToLowerInvariant();
                if (signIn is not (SetupSignInModes.Password or SetupSignInModes.ThisComputer))
                {
                    return ApiErrors.BadRequest("Choose how this administrator will sign in.");
                }

                SessionIssueResult issued;
                if (signIn == SetupSignInModes.ThisComputer)
                {
                    // Only on the computer that runs Tuvima: begin with a name, add a password later.
                    // Both where setup began and where this request comes from must be this computer.
                    if (!sessions.BeganOnThisComputer(context.Request.Headers[SetupSessionService.SessionHeader].ToString())
                        || !ThisComputerAccess.IsAvailable(request.OriginalClientIngress))
                    {
                        return ApiErrors.Conflict(
                            SetupAdministratorRefusalCodes.NotAvailableHere,
                            "Starting without a password is only offered on the computer that runs Library. Choose a password instead.");
                    }

                    if (!string.IsNullOrEmpty(request.Password))
                    {
                        return ApiErrors.BadRequest("Leave the password empty to start without one.");
                    }

                    // Only a name: it is the profile's name and the sign-in name. A password is added later, when the account is secured.
                    if (string.IsNullOrWhiteSpace(request.DisplayName))
                    {
                        return ApiErrors.BadRequest("Enter a name.");
                    }

                    issued = await identity.BootstrapThisComputerAdministratorAsync(
                        request.DisplayName, request.DisplayName, request.DeviceId, request.DeviceName, "Library Setup", ct, request.Pin).ConfigureAwait(false);
                }
                else
                {
                    issued = await identity.BootstrapAdministratorAsync(
                        request.DisplayName, request.Password, request.DisplayName,
                        request.DeviceId, request.DeviceName, "Library Setup", ct, request.Pin).ConfigureAwait(false);
                }

                await onboarding.SetStepAsync(
                    "profile", "passed", "Administrator account and initial profile created.",
                    null, issued.Profile.Id, ct).ConfigureAwait(false);
                // The sign-in the Engine just issued goes back to the Dashboard so setup continues signed in on the same page.
                return Results.Ok(new SetupAdministratorResponse(true, issued.RecoveryCodes, await AuthenticationEndpoints.ToResponseAsync(issued, projector, ct).ConfigureAwait(false)));
            }
            catch (ArgumentException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.Conflict(ex.Message); }
        }).Produces<SetupAdministratorResponse>()
            .RequireRateLimiting("authentication");

        group.MapPost("/media-locations/validate", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            SetupMediaLocationValidationService mediaLocations,
            OnboardingRepository onboarding, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            var result = mediaLocations.Validate();
            await onboarding.SetStepAsync("libraries", result.Passed ? "passed" : "blocked", result.Detail,
                result.Passed ? null : "/setup?step=libraries", null, ct).ConfigureAwait(false);
            return Results.Ok(result);
        }).Produces<SetupMediaLocationsDto>();

        group.MapGet("/libraries", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            IConfigurationLoader configuration, [Microsoft.AspNetCore.Mvc.FromServices] IVaultLibraryRepository vaultLibraries, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            // The Vault is in no library list, including the one setup shows (Videos spec D45).
            return Results.Ok(SettingsContractMapper.ToContract(
                MediaEngine.Application.Vault.VaultLibrarySettings.WithoutVault(
                    configuration.LoadLibraries(), await vaultLibraries.GetIdsAsync(ct).ConfigureAwait(false)), configuration));
        }).Produces<LibrariesConfigurationDto>();

        group.MapGet("/library-kinds", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] LibraryKindListService kinds, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(kinds.GetDtos());
        }).Produces<IReadOnlyList<LibraryKindDto>>();

        group.MapPut("/libraries", async (
            UpdateLibrariesRequest request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, IConfigurationLoader configuration, [FromServices] LibraryKindListService libraryKinds, MediaEngine.Application.Settings.ServerFolderBrowserService folders, MediaEngine.Ingestion.Contracts.IFileOrganizer organizer,
            [Microsoft.AspNetCore.Mvc.FromServices] IVaultLibraryRepository vaultLibraries, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            var config = SettingsContractMapper.ToStorage(request);

            // Setup is for the ordinary libraries only. A Vault library is never made or changed here, and saving never drops one that exists:
            // a submitted Vault entry is refused with the same wording as any other unusable library, and the existing ones are kept as they are.
            var vaultIds = await vaultLibraries.GetIdsAsync(ct).ConfigureAwait(false);
            if (config.Libraries.Any(library => MediaEngine.Application.Vault.VaultLibrarySettings.IsVault(library, vaultIds)))
            {
                return ApiErrors.BadRequest("That can't be done.");
            }

            MediaEngine.Application.Vault.VaultLibrarySettings.KeepVault(configuration.LoadLibraries(), config, vaultIds);
            libraryKinds.NormaliseLookupFields(config);
            var error = LibraryConfigurationValidation.ValidateViewStorage(config)
                ?? LibraryConfigurationValidation.ValidateViewRootChange(configuration.LoadLibraries(), config)
                ?? ImportFolderValidation.Validate(config)
                ?? libraryKinds.ValidateLibraries(MediaEngine.Application.Vault.VaultLibrarySettings.WithoutVault(config, vaultIds))
                ?? LibraryConfigurationValidation.ValidateConfiguredPaths(config);
            if (error is not null)
            {
                return ApiErrors.BadRequest(error);
            }

            var validationErrors = JsonConfigValidator.Validate(config, "libraries.json", configuration.LoadLibraryKinds().Kinds);
            if (validationErrors.Count > 0)
            {
                return ApiErrors.BadRequest(string.Join(" ", validationErrors));
            }

            var sourceError = LibraryConfigurationValidation.ValidateLibrarySources(config, folders, organizer);
            if (sourceError is not null)
            {
                return ApiErrors.BadRequest(sourceError);
            }

            // Folders chosen in setup are new folders too: their first check starts before they are saved (setup has no Vault libraries).
            if (context.RequestServices.GetService<MediaEngine.Application.Libraries.FolderFirstCheckService>() is { } firstChecks)
            {
                await firstChecks.SaveLibrariesWithFirstChecksAsync(
                    configuration.SaveLibraries, configuration.LoadLibraries(), config, vaultIds, ct);
            }
            else
            {
                configuration.SaveLibraries(config);
            }

            // Setup only prepares the folders; the engine starts watching once first-run setup is complete.
            context.RequestServices.GetService<MediaEngine.Application.Settings.ImportFolderApplier>()?.CreateFolders();
            return Results.Ok(SettingsContractMapper.ToContract(MediaEngine.Application.Vault.VaultLibrarySettings.WithoutVault(config, vaultIds), configuration));
        }).Produces<LibrariesConfigurationDto>()
          .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/server-folders/roots", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            ServerFolderBrowserService service, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(service.GetStorageLocations());
        }).Produces<IReadOnlyList<ServerStorageLocationDto>>();

        group.MapPost("/server-folders/browse", async (
            BrowseServerFoldersRequest request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, ServerFolderBrowserService service, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            try { return Results.Ok(await service.BrowseAsync(request, await context.HiddenVaultFolderRootsAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false)); }
            catch (ServerFolderAccessException exception) { return ApiErrors.BadRequest(exception.Message); }
        }).Produces<BrowseServerFoldersResultDto>();

        group.MapPost("/server-folders/validate", async (
            ValidateServerFolderRequest request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, ServerFolderBrowserService service, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            try { return Results.Ok(await service.ValidateAsync(request, await context.HiddenVaultFolderRootsAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false)); }
            catch (ServerFolderAccessException exception) { return ApiErrors.BadRequest(exception.Message); }
        }).Produces<ServerFolderValidationResultDto>();

        group.MapPut("/providers/{name}/credentials", async (
            string name, ProviderCredentialWriteRequest request,
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            ProviderCredentialService credentials, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await credentials.SaveAsync(name, request.Credentials, ct).ConfigureAwait(false));
        }).Produces<ProviderCredentialOperationResultDto>();

        group.MapPost("/providers/{name}/credentials/test", async (
            string name, ProviderCredentialWriteRequest request,
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            ProviderCredentialService credentials, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await credentials.TestAsync(name, request.Credentials, ct).ConfigureAwait(false));
        }).Produces<ProviderCredentialOperationResultDto>();

        group.MapPost("/steps/{stepKey}", async (
            string stepKey, SetupStepDecisionRequest request, HttpContext context, ClaimsPrincipal user,
            SetupSessionService sessions, OnboardingRepository onboarding,
            CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            // Libraries can only be deferred here (passing it goes through the folder validator); Tools and Vault are
            // accepted by the person; Metadata may be passed or deferred. Tools cannot be deferred, only passed.
            var accepted = stepKey switch
            {
                "metadata" or "vault" => true,
                "libraries" => request.Status == "deferred",
                "tools" => request.Status == "passed",
                _ => false,
            };
            if (!accepted)
            {
                return ApiErrors.BadRequest("This setup step has a dedicated server-side validator.");
            }

            if (stepKey == "tools" && onboarding.Get().Steps.FirstOrDefault(step => step.Key == "tools")?.Status == "blocked")
            {
                return ApiErrors.BadRequest("The server check has to pass before this step can continue.");
            }

            if (request.Status is not ("passed" or "deferred"))
            {
                return ApiErrors.BadRequest("Optional setup steps may be passed or deferred.");
            }

            await onboarding.SetStepAsync(stepKey, request.Status,
                request.Detail ?? (request.Status == "deferred" ? "Deferred during first-run setup." : "Configured during first-run setup."),
                request.Status == "deferred" ? $"/setup?step={stepKey}" : null, null, ct).ConfigureAwait(false);
            return Results.Ok(await sessions.GetStatusAsync(ct).ConfigureAwait(false));
        }).Produces<SetupStatusDto>();

        group.MapPost("/restore/upload", async (
            HttpRequest request, HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            DatabaseBackupService backups, OnboardingRepository onboarding, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            if (!request.HasFormContentType)
            {
                return ApiErrors.BadRequest("Upload the backup as multipart form data.");
            }

            try
            {
                var form = await request.ReadFormAsync(ct).ConfigureAwait(false);
                var file = form.Files.GetFile("backup");
                if (file is null || file.Length == 0)
                {
                    return ApiErrors.BadRequest("Choose a Library backup ZIP file.");
                }

                await using var stream = file.OpenReadStream();
                return Results.Ok(await backups.UploadAndInspectAsync(stream, file.FileName, onboarding, ct).ConfigureAwait(false));
            }
            catch (InvalidDataException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (IOException ex) { return ApiErrors.BadRequest($"The backup could not be staged: {ex.Message}"); }
        }).Produces<SetupBackupInspectionDto>()
            .WithMetadata(
                new RequestSizeLimitAttribute(2L * 1024 * 1024 * 1024),
                new RequestFormLimitsAttribute { MultipartBodyLengthLimit = 2L * 1024 * 1024 * 1024 })
            .DisableAntiforgery();

        // Restore from Tuvima Cloud (spec tuvima-cloud-backup D7 to D9, CB-WP3): sign in with Tuvima ID, list the account's backups, open one with its
        // passphrase. An opened backup is staged exactly like an upload, so the confirm action below restores it.
        group.MapPost("/restore/cloud/sign-in", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] TuvimaCloudRestoreService restore, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            try
            {
                return Results.Ok(await restore.BeginSignInAsync(ct).ConfigureAwait(false));
            }
            catch (CloudBackupException ex)
            {
                return ApiErrors.Problem(StatusCodes.Status503ServiceUnavailable, "Tuvima Cloud is not available", ex.Message);
            }
        }).Produces<SetupCloudSignInDto>();

        group.MapGet("/restore/cloud/sign-in/{signInId}", async (
            string signInId, HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] TuvimaCloudRestoreService restore, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await restore.CheckSignInAsync(signInId, ct).ConfigureAwait(false));
        }).Produces<SetupCloudSignInStatusDto>();

        group.MapGet("/restore/cloud/{signInId}/backups", async (
            string signInId, HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] TuvimaCloudRestoreService restore, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await restore.ListBackupsAsync(signInId, ct).ConfigureAwait(false));
        }).Produces<SetupCloudBackupListDto>();

        group.MapPost("/restore/cloud/{signInId}/open", async (
            string signInId, SetupCloudOpenRequest request, HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            [FromServices] TuvimaCloudRestoreService restore, OnboardingRepository onboarding, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            // The passphrase is only ever read from this body: it is never logged, kept or put in an address.
            return Results.Ok(await restore.OpenAsync(
                signInId, request.Name, request.Passphrase, TuvimaCloudRestoreService.SetupClient, onboarding, ct).ConfigureAwait(false));
        }).Produces<SetupCloudOpenResultDto>();

        group.MapPost("/restore/{operationId:guid}/confirm", async (
            Guid operationId, HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            DatabaseBackupService backups, OnboardingRepository onboarding,
            IHostApplicationLifetime lifetime, CancellationToken ct, [FromBody] ConfirmSetupRestoreRequest? body = null) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            try
            {
                var result = backups.ConfirmUploadedRestore(operationId, onboarding, body?.KeysPin, body?.FolderMoves);
                if (ContainerEnvironment.IsContainer())
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                        lifetime.StopApplication();
                    });
                }
                return Results.Ok(new SetupRestoreConfirmationDto(result.Scheduled, result.RestartRequired, result.Message, result.FoldersToScan, result.FoldersOffline));
            }
            catch (FileNotFoundException ex) { return ApiErrors.NotFound(ex.Message); }
            catch (InvalidDataException ex) { return ApiErrors.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return ApiErrors.BadRequest(ex.Message); }
        }).Produces<SetupRestoreConfirmationDto>();

        group.MapGet("/readiness", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            OnboardingRepository onboarding, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(BuildReadiness(onboarding.Get()));
        }).Produces<SetupReadinessDto>();

        group.MapPost("/complete", async (
            HttpContext context, ClaimsPrincipal user, SetupSessionService sessions,
            OnboardingRepository onboarding, DatabaseBackupService backups, CancellationToken ct) =>
        {
            if (!await AuthorizedAsync(context, user, sessions, ct).ConfigureAwait(false))
            {
                return Results.Unauthorized();
            }

            if (!await onboarding.CompleteAsync(ct).ConfigureAwait(false))
            {
                return ApiErrors.Conflict("Required setup capabilities are still blocked.");
            }

            // Setup is over: a backup opened from Tuvima Cloud and never confirmed (plain, and possibly holding the server's key) is not kept.
            backups.DiscardCloudCopies();
            return Results.Ok(await sessions.GetStatusAsync(ct).ConfigureAwait(false));
        }).Produces<SetupStatusDto>();

        return app;
    }

    private static async Task<bool> AuthorizedAsync(
        HttpContext context, ClaimsPrincipal user, SetupSessionService sessions, CancellationToken ct)
    {
        _ = user;
        if (await sessions.ValidateSessionAsync(
                context.Request.Headers[SetupSessionService.SessionHeader].ToString(), ct)
                .ConfigureAwait(false))
        {
            return true;
        }

        var resolver = context.RequestServices.GetRequiredService<IRequestAuthorityResolver>();
        var decisions = context.RequestServices.GetRequiredService<IAccountAccessDecisionService>();
        var authority = await resolver.ResolveAsync(context, ct).ConfigureAwait(false);
        return (await decisions.EvaluateAdministratorAsync(authority, true, ct)
            .ConfigureAwait(false)).IsAllowed;
    }

    private static SetupReadinessDto BuildReadiness(OnboardingWorkflowRecord workflow)
    {
        var required = new HashSet<string>(["welcome", "profile", "tools"], StringComparer.Ordinal);
        // The Vault is optional and has no row of its own here: setup never lists a step the person was not offered.
        var capabilities = workflow.Steps.Where(step => step.Key != "vault").Select(step => new SetupCapabilityDto(
            step.Key,
            step.Key.Replace('-', ' '),
            step.Status,
            required.Contains(step.Key),
            step.Detail ?? "Not checked yet.",
            step.RepairTarget ?? (step.Status is "passed" ? null : $"/setup?step={step.Key}"))).ToList();
        var canComplete = capabilities
            .Where(capability => capability.Key != "done")
            .All(capability => capability.Required
                ? capability.Status == "passed"
                : capability.Status is "passed" or "deferred");
        return new SetupReadinessDto(canComplete, capabilities);
    }
}
