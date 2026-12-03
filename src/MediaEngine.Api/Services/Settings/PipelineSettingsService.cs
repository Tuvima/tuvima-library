using MediaEngine.Application.Settings;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using ContractPipelineConfiguration = MediaEngine.Contracts.Settings.PipelineConfiguration;
using HydrationSettingsDto = MediaEngine.Contracts.Settings.HydrationSettingsDto;
using SettingsSavedResponse = MediaEngine.Contracts.Settings.SettingsSavedResponse;

namespace MediaEngine.Api.Services.Settings;

/// <summary>The hydration and provider-pipeline settings as Settings reads and saves them, including the shipped provider-order defaults.</summary>
internal sealed class PipelineSettingsService(IConfigurationLoader configLoader)
{
    public HydrationSettingsDto GetHydration() => SettingsContractMapper.ToContract(configLoader.LoadHydration());

    public SettingsSavedResponse SaveHydration(HydrationSettingsDto settings)
    {
        configLoader.SaveHydration(SettingsContractMapper.ToStorage(settings));
        return new SettingsSavedResponse(true);
    }

    public ContractPipelineConfiguration GetPipelines() => SettingsContractMapper.ToContract(configLoader.LoadPipelines());

    /// <summary>The provider order shipped for each media type.</summary>
    public ContractPipelineConfiguration GetDefaultPipelines()
    {
        var defaults = configLoader.LoadConfig<Dictionary<string, MediaTypePipeline>>(
            string.Empty,
            "pipeline-priority-defaults") ?? new(StringComparer.OrdinalIgnoreCase);
        var configuration = new MediaEngine.Domain.Configuration.PipelineConfiguration
        {
            Pipelines = new Dictionary<string, MediaTypePipeline>(
                defaults,
                StringComparer.OrdinalIgnoreCase),
        };
        return SettingsContractMapper.ToContract(configuration);
    }

    public SettingsSavedResponse SavePipelines(ContractPipelineConfiguration pipelines)
    {
        configLoader.SavePipelines(SettingsContractMapper.ToStorage(pipelines));
        return new SettingsSavedResponse(true);
    }
}
