using MediaEngine.Application.Collections;
using MediaEngine.Application.Music;
using MediaEngine.Domain.Contracts;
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

        // Spectral analysis is opt-in and uses only the existing local FFmpeg installation.
        services.TryAddSingleton<ISongSoundAnalyser, LocalSongSoundAnalyser>();
        services.AddSingleton<SongFingerprintIndex>();
        services.AddSingleton<SongAnalysisService>();
        services.AddHostedService<SongAnalysisHostedService>();

        services.AddSingleton<SimilarSongsService>();
        services.AddSingleton<ISongRanking>(provider => provider.GetRequiredService<SimilarSongsService>());
        services.AddSingleton<RunningRadios>();
        services.AddSingleton<RadioService>();
        services.AddSingleton<CueSheetService>();
        services.AddSingleton<PlaylistSongLookup>();

        services.TryAddSingleton<IInternetRadioDirectory, RadioBrowserDirectory>();
        services.AddSingleton<InternetRadioService>();
        return services;
    }
}
