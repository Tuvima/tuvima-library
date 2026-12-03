using MediaEngine.Application.Enrichment;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaEnrichmentAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaEnrichmentArea(this IServiceCollection services)
    {
        services.AddSingleton<VibeBatchRunner>();
        services.AddSingleton<SeriesAlignmentRunner>();
        services.AddSingleton<DescriptionIntelligenceRunner>();
        return services;
    }
}
