using MediaEngine.Application.Settings;
using MediaEngine.Domain.Contracts;
using MediaTypeConfigurationDto = MediaEngine.Contracts.Settings.MediaTypeConfigurationDto;
using MediaTypeDefinitionDto = MediaEngine.Contracts.Settings.MediaTypeDefinitionDto;
using SettingsSavedResponse = MediaEngine.Contracts.Settings.SettingsSavedResponse;

namespace MediaEngine.Api.Services.Settings;

/// <summary>The media type definitions (built in and custom): reading them, saving the list, adding a custom type and removing one.</summary>
internal sealed class MediaTypeSettingsService(IConfigurationLoader configLoader)
{
    public MediaTypeConfigurationDto Get() => SettingsContractMapper.ToContract(configLoader.LoadMediaTypes());

    public SettingsOutcome<SettingsSavedResponse> Save(MediaTypeConfigurationDto config)
    {
        if (config?.Types is null || config.Types.Count == 0)
        {
            return SettingsOutcome.BadRequest("At least one media type is required.");
        }

        var dupKeys = config.Types
            .GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1)?.Key;
        if (dupKeys is not null)
        {
            return SettingsOutcome.BadRequest($"Duplicate media type key: '{dupKeys}'.");
        }

        var dupNames = config.Types
            .GroupBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(g => g.Count() > 1)?.Key;
        if (dupNames is not null)
        {
            return SettingsOutcome.BadRequest($"Duplicate media type display name: '{dupNames}'.");
        }

        configLoader.SaveMediaTypes(SettingsContractMapper.ToStorage(config));
        return new SettingsSavedResponse(true);
    }

    public SettingsOutcome<MediaTypeConfigurationDto> Add(MediaTypeDefinitionDto newType)
    {
        if (string.IsNullOrWhiteSpace(newType.Key) || string.IsNullOrWhiteSpace(newType.DisplayName))
        {
            return SettingsOutcome.BadRequest("Key and display name are required.");
        }

        var config = configLoader.LoadMediaTypes();

        if (config.Types.Any(t => string.Equals(t.Key, newType.Key, StringComparison.OrdinalIgnoreCase)))
        {
            return SettingsOutcome.BadRequest($"Media type key '{newType.Key}' already exists.");
        }

        if (config.Types.Any(t => string.Equals(t.DisplayName, newType.DisplayName, StringComparison.OrdinalIgnoreCase)))
        {
            return SettingsOutcome.BadRequest($"Media type '{newType.DisplayName}' already exists.");
        }

        newType.BuiltIn = false;
        config.Types.Add(SettingsContractMapper.ToStorage(newType));
        configLoader.SaveMediaTypes(config);

        return SettingsContractMapper.ToContract(config);
    }

    public SettingsOutcome<SettingsDone> Remove(string key)
    {
        var config = configLoader.LoadMediaTypes();
        var existing = config.Types.FirstOrDefault(
            t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            return SettingsOutcome.NotFound($"Media type '{key}' not found.");
        }

        if (existing.BuiltIn)
        {
            return SettingsOutcome.BadRequest("Built-in media types cannot be deleted.");
        }

        config.Types.Remove(existing);
        configLoader.SaveMediaTypes(config);

        return new SettingsDone();
    }
}
