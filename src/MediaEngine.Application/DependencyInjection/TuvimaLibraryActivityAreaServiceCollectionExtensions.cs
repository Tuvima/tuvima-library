using MediaEngine.Application.LibraryActivity;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaLibraryActivityAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaLibraryActivityArea(this IServiceCollection services)
    {
        services.AddSingleton<ActivityRetentionPruner>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IActivityRunRecorder, ActivityRunRecorder>();
        return services;
    }
}
