using MediaEngine.Application.SmallExtras;
using Microsoft.Extensions.DependencyInjection;

namespace MediaEngine.Application.DependencyInjection;

/// <summary>
/// The small extras' own services (spec small-extras): household messages, theme music and the weekly digest. The host supplies the two
/// seams that reach into the Engine's web side (<see cref="IThemeFolderSource"/> and the recent additions list).
/// </summary>
public static class TuvimaSmallExtrasServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaSmallExtrasServices(this IServiceCollection services)
    {
        services.AddSingleton<SmallExtrasConfigurationProvider>();
        services.AddSingleton<HouseholdMessageService>();
        services.AddSingleton<ThemeMusicService>();
        services.AddSingleton<ProfileExtrasService>();
        services.AddScoped<WeeklyDigestService>();
        services.AddHostedService<WeeklyDigestHostedService>();
        return services;
    }
}
