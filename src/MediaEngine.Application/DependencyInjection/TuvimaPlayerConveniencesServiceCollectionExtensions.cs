using MediaEngine.Application.PlayerConveniences;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Application.DependencyInjection;

/// <summary>The player conveniences' own service (spec player-conveniences). The host supplies <see cref="ISubtitleCueSource"/>, which reads the subtitle files the Engine keeps.</summary>
public static class TuvimaPlayerConveniencesServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaPlayerConveniencesServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISubtitleSpeechAnalysis, SubtitleSpeechAnalysis>();
        services.AddScoped<IPlaybackShowResolver, PlaybackShowResolver>();
        services.AddScoped<PlayerConvenienceService>();
        return services;
    }
}
