using MediaEngine.Application.Details;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaDetailsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaDetailsArea(this IServiceCollection services)
    {
        services.AddSingleton<DetailComposerService>();
        services.AddSingleton<DetailUnmatchedStateService>();
        services.AddSingleton<DetailExtrasService>();
        services.AddSingleton<DetailYourCopyService>();
        services.AddSingleton<ContributorReadiness>();
        return services;
    }
}
