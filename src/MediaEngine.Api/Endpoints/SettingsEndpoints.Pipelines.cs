using MediaEngine.Api.Http;
using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Application.Settings;
using MediaEngine.Domain.Authorization;
using ContractPipelineConfiguration = MediaEngine.Contracts.Settings.PipelineConfiguration;
using HydrationSettingsDto = MediaEngine.Contracts.Settings.HydrationSettingsDto;
using MediaTypeConfigurationDto = MediaEngine.Contracts.Settings.MediaTypeConfigurationDto;
using MediaTypeDefinitionDto = MediaEngine.Contracts.Settings.MediaTypeDefinitionDto;
using SettingsSavedResponse = MediaEngine.Contracts.Settings.SettingsSavedResponse;

namespace MediaEngine.Api.Endpoints;

// The hydration, provider-pipeline and media-type routes of /settings.
public static partial class SettingsEndpoints
{
    private static void MapPipelineRoutes(RouteGroupBuilder grp)
    {
        // ── GET /settings/hydration ──────────────────────────────────────────
        grp.MapGet("/hydration", (PipelineSettingsService pipelines) => Results.Ok(pipelines.GetHydration()))
        .WithName("GetHydrationSettings")
        .WithSummary("Load hydration pipeline configuration.")
        .Produces<HydrationSettingsDto>(StatusCodes.Status200OK)
        .RequireAdministratorOrApplication(ApplicationPermissionIds.MetadataEnrichmentRead);

        // ── PUT /settings/hydration ──────────────────────────────────────────
        grp.MapPut("/hydration", (
            HydrationSettingsDto settings,
            PipelineSettingsService pipelines) => Results.Ok(pipelines.SaveHydration(settings)))
        .WithName("SaveHydrationSettings")
        .WithSummary("Save hydration pipeline configuration.")
        .Produces<SettingsSavedResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        // ── GET /settings/pipelines ──────────────────────────────────────
        grp.MapGet("/pipelines", (PipelineSettingsService pipelines) => Results.Ok(pipelines.GetPipelines()))
        .WithName("GetPipelines")
        .WithDescription("Current pipeline configuration per media type")
        .Produces<ContractPipelineConfiguration>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        grp.MapGet("/pipelines/defaults", (PipelineSettingsService pipelines) => Results.Ok(pipelines.GetDefaultPipelines()))
        .WithName("GetDefaultPipelines")
        .WithSummary("Returns shipped provider-order defaults for each media type.")
        .Produces<ContractPipelineConfiguration>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        // ── PUT /settings/pipelines ──────────────────────────────────────
        grp.MapPut("/pipelines", (
            ContractPipelineConfiguration pipelines,
            PipelineSettingsService settings) => Results.Ok(settings.SavePipelines(pipelines)))
        .AddEndpointFilter((_, _) => ValueTask.FromResult<object?>(ApiErrors.BadRequest("The Engine manages provider order.")))
        .WithName("SavePipelines")
        .WithDescription("Save pipeline configuration")
        .Produces<SettingsSavedResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();

        // ── PUT /settings/pipelines/flow ─────────────────────────────────
        grp.MapPut("/pipelines/flow", (
            MediaEngine.Contracts.Settings.PipelineFlowSaveRequest request,
            PipelineFlowEditor editor) =>
        {
            var result = editor.Save(request);
            return result.Saved
                ? Results.Ok(result)
                : Results.Problem(
                    title: "The flow was not saved",
                    detail: result.Problems[0].Message,
                    statusCode: StatusCodes.Status400BadRequest,
                    extensions: new Dictionary<string, object?> { ["problems"] = result.Problems });
        })
        .AddEndpointFilter((_, _) => ValueTask.FromResult<object?>(ApiErrors.BadRequest("The Engine manages provider order.")))
        .WithName("SavePipelineFlow")
        .WithSummary("Save the order, role and on/off of providers per media type. Applies to new ingestion only.")
        .Produces<MediaEngine.Contracts.Settings.PipelineFlowSaveResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        // ── GET /settings/pipelines/options ──────────────────────────────
        grp.MapGet("/pipelines/options", (PipelineFlowEditor editor) =>
            Results.Ok(editor.Options()))
        .WithName("GetPipelineFlowOptions")
        .WithSummary("Installed providers that can be added to a media type's ingestion flow.")
        .Produces<MediaEngine.Contracts.Settings.PipelineFlowOptionsResponse>(StatusCodes.Status200OK)
        .RequireEffectiveAdministrator();
    }

    private static void MapMediaTypeRoutes(RouteGroupBuilder grp)
    {
        // ── GET /settings/media-types ──────────────────────────────────────────
        grp.MapGet("/media-types", (MediaTypeSettingsService mediaTypes) => Results.Ok(mediaTypes.Get()))
        .WithName("GetMediaTypes")
        .WithSummary("Load media type definitions including icons, extensions, and category folders.")
        .Produces<MediaTypeConfigurationDto>(StatusCodes.Status200OK)
        .RequireHumanSelfService();

        // ── PUT /settings/media-types ──────────────────────────────────────────
        grp.MapPut("/media-types", (
            MediaTypeConfigurationDto config,
            MediaTypeSettingsService mediaTypes) => mediaTypes.Save(config).ToResult())
        .WithName("SaveMediaTypes")
        .WithSummary("Save media type definitions including custom types.")
        .Produces<SettingsSavedResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        // ── POST /settings/media-types/add ────────────────────────────────────
        grp.MapPost("/media-types/add", (
            MediaTypeDefinitionDto newType,
            MediaTypeSettingsService mediaTypes) => mediaTypes.Add(newType).ToResult())
        .WithName("AddMediaType")
        .WithSummary("Add a custom media type definition.")
        .Produces<MediaTypeConfigurationDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .RequireEffectiveAdministrator();

        // ── DELETE /settings/media-types/{key} ────────────────────────────────
        grp.MapDelete("/media-types/{key}", (
            string key,
            MediaTypeSettingsService mediaTypes) => mediaTypes.Remove(key).ToNoContentResult())
        .WithName("DeleteMediaType")
        .WithSummary("Remove a custom media type definition.")
        .Produces(StatusCodes.Status204NoContent)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .RequireEffectiveAdministrator();
    }
}
