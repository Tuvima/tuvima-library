using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Music;
using MediaEngine.Storage.Music;

namespace MediaEngine.Api.DependencyInjection;

/// <summary>Similar songs and radio (spec music-similar-songs-and-radio): the services live in the Application project; this adds the data store reads and the directory's HTTP client.</summary>
public static class TuvimaMusicRadioServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaMusicRadio(this IServiceCollection services)
    {
        services.AddSingleton<SongFingerprintRepository>();
        services.AddSingleton<SongFactsReadRepository>();
        services.AddSingleton<RadioSettingsRepository>();
        services.AddSingleton<InternetRadioRepository>();

        // Contacted only while an administrator has internet radio switched on, and only for a station search a person types.
        services.AddTuvimaHttpClient(RadioBrowserDirectory.HttpClientName, TimeSpan.FromSeconds(10));

        services.AddTuvimaMusicRadioServices();
        return services;
    }
}
