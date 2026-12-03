using MediaEngine.Application.Pipeline;
using MediaEngine.Application.Services;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaPipelineAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaPipelineArea(this IServiceCollection services)
    {
        services.AddSingleton<EnrichmentPipelineExecutionGate>();
        services.AddSingleton<IngestionQueueProgressService>();
        services.AddSingleton<IIngestionQueueProgressService>(sp => sp.GetRequiredService<IngestionQueueProgressService>());
        services.AddSingleton<IIdentityBypassLibraries, ConfiguredIdentityBypassLibraries>();
        return services;
    }
}
