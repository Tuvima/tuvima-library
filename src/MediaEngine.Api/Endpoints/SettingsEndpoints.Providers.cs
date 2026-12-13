using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Application.ProviderStatus;
using MediaEngine.Application.Settings;
using MediaEngine.Domain.Authorization;
using Microsoft.AspNetCore.Mvc;
using ProviderConfigUpdateRequest = MediaEngine.Contracts.Settings.ProviderConfigUpdateDto;
using ProviderCredentialOperationResultDto = MediaEngine.Contracts.Settings.ProviderCredentialOperationResultDto;
using ProviderCredentialWriteRequest = MediaEngine.Contracts.Settings.ProviderCredentialWriteRequest;
using ProviderHealthStatusResponse = MediaEngine.Contracts.Settings.ProviderHealthStatusResponse;
using ProviderIconPathResponse = MediaEngine.Contracts.Settings.ProviderIconPathResponse;
using ProviderSampleRequest = MediaEngine.Contracts.Settings.ProviderSampleRequest;
using ProviderSampleResponse = MediaEngine.Contracts.Settings.ProviderSampleResultDto;
using ProviderStatusResponse = MediaEngine.Contracts.Settings.ProviderStatusDto;
using ProviderTestResponse = MediaEngine.Contracts.Settings.ProviderTestResultDto;
using UpdateProviderRequest = MediaEngine.Contracts.Settings.UpdateProviderRequest;

namespace MediaEngine.Api.Endpoints;

// The provider routes of /settings: status, switching one on or off, credentials, the sample claims, its configuration, removal and its icon.
public static partial class SettingsEndpoints
{
    private static ValueTask<object?> RequireEditableProvider(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.HttpContext.Request.RouteValues["name"] is string name && MediaEngine.Domain.Configuration.BundledProviderPlugins.IsManaged(name)
            ? ValueTask.FromResult<object?>(ApiErrors.BadRequest("This source is managed by the Engine. Use Connections for account changes."))
            : next(context);

    // ── GET /settings/providers/health ────────────────────────────────────────
    // Must be mapped BEFORE /providers/{name} so the literal "health" segment
    // is matched before the route parameter catches it.
    private static void MapProviderStatusRoutes(RouteGroupBuilder grp)
    {
        grp.MapGet("/providers/health", async (
            ProviderSettingsService providers,
            CancellationToken ct) =>
            Results.Ok(await providers.GetHealthAsync(ct)))
        .WithName("GetProviderHealth")
        .WithSummary("Returns health status for all tracked providers.")
        .Produces<IEnumerable<ProviderHealthStatusResponse>>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersStatusRead);

        // ── PUT /settings/providers/{name} ───────────────────────────────────────

        grp.MapPut("/providers/{name}", (
            string name,
            UpdateProviderRequest request,
            ProviderSettingsService providers) => providers.SetEnabled(name, request).ToResult())
        .AddEndpointFilter(RequireEditableProvider)
        .WithName("UpdateProvider")
        .WithSummary("Toggles a provider's enabled state and saves to the manifest.")
        .Produces<ProviderStatusResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        // ── GET /settings/providers ─────────────────────────────────────────────

        grp.MapGet("/providers", async (
            ProviderSettingsService providers,
            CancellationToken ct) =>
            Results.Ok(await providers.GetStatusesAsync(ct)))
        .WithName("GetProviderStatus")
        .WithSummary("Returns enabled/reachability status for all registered metadata providers.")
        .Produces<ProviderStatusResponse[]>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigRead);
    }

    private static void MapProviderEditRoutes(RouteGroupBuilder grp)
    {
        // ── Provider credential onboarding ────────────────────────────────────

        grp.MapPost("/providers/{name}/credentials/test", async (
            string name,
            ProviderCredentialWriteRequest request,
            ProviderCredentialService credentials,
            CancellationToken ct) =>
        {
            return Results.Ok(await credentials.TestAsync(name, request.Credentials, ct));
        })
        .WithName("TestProviderCredentials")
        .WithSummary("Validates provider credential format and performs a non-mutating authentication check.")
        .Produces<ProviderCredentialOperationResultDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        grp.MapPut("/providers/{name}/credentials", async (
            string name,
            ProviderCredentialWriteRequest request,
            ProviderCredentialService credentials,
            CancellationToken ct) =>
        {
            return Results.Ok(await credentials.SaveAsync(name, request.Credentials, ct));
        })
        .WithName("SaveProviderCredentials")
        .WithSummary("Verifies and atomically saves or rotates a provider credential set.")
        .Produces<ProviderCredentialOperationResultDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        grp.MapDelete("/providers/{name}/credentials", (
            string name,
            ProviderCredentialService credentials) =>
        {
            return Results.Ok(credentials.Remove(name));
        })
        .WithName("RemoveProviderCredentials")
        .WithSummary("Removes every stored credential for a provider.")
        .Produces<ProviderCredentialOperationResultDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        // ── POST /settings/providers/{name}/test ────────────────────────────────
        // Uses the same read-only connection probe as setup and credential save.

        grp.MapPost("/providers/{name}/test", async (
            string name,
            ProviderCredentialService credentials,
            CancellationToken ct) =>
        {
            var result = await credentials.TestConfiguredAsync(name, ct).ConfigureAwait(false);
            return Results.Ok(new ProviderTestResponse(
                result.Success,
                result.ResponseTimeMs,
                [],
                result.Message)
            {
                Status = result.Status,
            });
        })
        .WithName("TestProvider")
        .WithSummary("Tests the configured provider connection without relying on a sample title match.")
        .Produces<ProviderTestResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        // ── POST /settings/providers/{name}/sample ──────────────────────────────
        // Fetches sample claims from a provider for a given title.
        // Returns the full claim list for property picker UI.

        grp.MapPost("/providers/{name}/sample", async (
            string name,
            ProviderSampleRequest request,
            ProviderSampleService samples,
            CancellationToken ct) =>
            (await samples.SampleAsync(name, request, ct)).ToResult())
        .WithName("SampleProvider")
        .WithSummary("Fetches sample claims from a provider for a given title, for the property picker UI.")
        .Produces<ProviderSampleResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        // ── PUT /settings/providers/{name}/config ───────────────────────────────
        // Saves the full provider configuration (endpoints, weights, throttle, etc.)

        grp.MapPut("/providers/{name}/config", (
            string name,
            ProviderConfigUpdateRequest request,
            ProviderSettingsService providers) => providers.SaveConfig(name, request).ToResult())
        .AddEndpointFilter(RequireEditableProvider)
        .WithName("UpdateProviderConfig")
        .WithSummary("Saves full provider configuration including endpoints, weights, throttle, and capabilities.")
        .Produces<ProviderStatusResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        // ── DELETE /settings/providers/{name} ───────────────────────────────────
        // Deletes a provider config file. Wikidata and local_filesystem cannot be deleted.

        grp.MapDelete("/providers/{name}", (
            string name,
            ProviderSettingsService providers) => providers.Remove(name).ToNoContentResult())
        .AddEndpointFilter(RequireEditableProvider)
        .WithName("DeleteProvider")
        .WithSummary("Removes a metadata provider (disables its configuration).")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);
    }

    // ── Provider Icon Upload ──────────────────────────────────────────────

    private static void MapProviderIconRoutes(RouteGroupBuilder grp)
    {
        grp.MapPost("/providers/{name}/icon", async (
            string name,
            HttpRequest request,
            ProviderIconService icons) =>
        {
            if (!request.HasFormContentType)
            {
                return ApiErrors.BadRequest("Expected multipart form data.");
            }

            var form = await request.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            var upload = file is null ? null : new ProviderIconUpload(file.FileName, file.Length, stream => file.CopyToAsync(stream));
            return (await icons.SaveAsync(name, upload)).ToResult();
        })
        .AddEndpointFilter(RequireEditableProvider)
        .WithName("UploadProviderIcon")
        .WithSummary("Upload an icon (SVG/PNG/JPG, max 256KB) for a provider.")
        .Accepts<IFormFile>("multipart/form-data")
        .Produces<ProviderIconPathResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .DisableAntiforgery()
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersConfigWrite);

        grp.MapGet("/providers/{name}/icon", (
            string name,
            ProviderIconService icons) =>
        {
            var icon = icons.Find(name);
            return icon.Kind == SettingsOutcomeKind.Ok ? Results.File(icon.Value!.Path, icon.Value.ContentType) : icon.ToResult();
        })
        .WithName("GetProviderIcon")
        .WithSummary("Serve the uploaded icon for a provider.")
        .Produces(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.ProvidersStatusRead);
    }
}
