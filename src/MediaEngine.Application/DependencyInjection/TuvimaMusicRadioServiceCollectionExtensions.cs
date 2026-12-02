using MediaEngine.Application.Collections;
using MediaEngine.Application.Music;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

/// <summary>
/// Similar songs and radio (spec music-similar-songs-and-radio): the song fingerprints and their background job, similar songs, radio, CUE
/// sheet reading and the optional internet radio directory. The host registers the data store repositories and the directory's HTTP client.
/// </summary>
public static class TuvimaMusicRadioServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaMusicRadioServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<MusicRadioConfigurationProvider>();

        // No sound analyser ships yet: a model or library needs its licence checked first (AGPLv3-compatible only). A real analyser replaces this line.
        services.TryAddSingleton<ISongSoundAnalyser, NoSongSoundAnalyser>();
        services.AddSingleton<SongFingerprintIndex>();
        services.AddSingleton<SongAnalysisService>();
        services.AddHostedService<SongAnalysisHostedService>();

        services.AddSingleton<SimilarSongsService>();
        services.AddSingleton<RunningRadios>();
        services.AddSingleton<RadioService>();
        services.AddSingleton<CueSheetService>();
        services.AddSingleton<PlaylistSongLookup>();

        services.TryAddSingleton<IInternetRadioDirectory, RadioBrowserDirectory>();
        services.AddSingleton<InternetRadioService>();
        return services;
    }
}
