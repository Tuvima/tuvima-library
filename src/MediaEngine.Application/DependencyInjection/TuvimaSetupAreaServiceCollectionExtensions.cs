using MediaEngine.Application.Setup;
using MediaEngine.Identity.Contracts;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaSetupAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaSetupArea(this IServiceCollection services)
    {
        services.AddSingleton<IFirstRunSetupState, MediaEngine.Application.Setup.FirstRunSetupState>();
        services.AddSingleton<SetupSessionService>();
        services.AddSingleton<SetupPreflightService>();
        return services;
    }
}
