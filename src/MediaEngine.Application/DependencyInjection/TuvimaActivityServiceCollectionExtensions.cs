using MediaEngine.Application.Activity;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaActivityServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaActivity(this IServiceCollection services)
    {
        // Each person's own activity record (Settings > Personal > Activity) follows playback and My list.
        services.AddSingleton<PersonalActivityArtworkService>();
        services.AddSingleton<PersonalActivityRecorder>();
        services.AddScoped<PersonalActivityReadService>();
        return services;
    }
}
