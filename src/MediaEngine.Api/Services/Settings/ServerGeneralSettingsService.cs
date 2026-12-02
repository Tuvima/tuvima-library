using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using ServerGeneralRequest = MediaEngine.Contracts.Settings.ServerGeneralSettingsDto;
using ServerGeneralResponse = MediaEngine.Contracts.Settings.ServerGeneralSettingsDto;

namespace MediaEngine.Api.Services.Settings;

/// <summary>The Library's name and regional settings (language, country, date and time format).</summary>
internal sealed class ServerGeneralSettingsService(IConfigurationLoader configLoader)
{
    public ServerGeneralResponse Get()
    {
        var core = configLoader.LoadCore();
        return new ServerGeneralResponse
        {
            ServerName = core.ServerName,
            Language = core.Language.Metadata,
            DisplayLanguage = core.Language.Display,
            MetadataLanguage = core.Language.Metadata,
            AdditionalLanguages = core.Language.Additional,
            AcceptAnyLanguage = core.Language.AcceptAny,
            Country = core.Country,
            DateFormat = core.DateFormat,
            TimeFormat = core.TimeFormat,
        };
    }

    public SettingsOutcome<SettingsDone> Save(ServerGeneralRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ServerName))
        {
            return SettingsOutcome.BadRequest("server_name cannot be empty");
        }

        var core = configLoader.LoadCore();
        core.ServerName = request.ServerName.Trim();
        core.Language = new LanguagePreferences
        {
            Display = !string.IsNullOrWhiteSpace(request.DisplayLanguage) ? request.DisplayLanguage : request.Language,
            Metadata = !string.IsNullOrWhiteSpace(request.MetadataLanguage) ? request.MetadataLanguage : request.Language,
            Additional = request.AdditionalLanguages ?? [],
            AcceptAny = request.AcceptAnyLanguage,
        };
        core.Country = request.Country;
        core.DateFormat = request.DateFormat;
        core.TimeFormat = request.TimeFormat;
        configLoader.SaveCore(core);
        return new SettingsDone();
    }
}
