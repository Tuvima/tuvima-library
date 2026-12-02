using MediaEngine.Application.Canonical;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaCanonicalAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaCanonicalArea(this IServiceCollection services)
    {
        services.AddSingleton<CanonicalCandidateBuilder>();
        return services;
    }
}
