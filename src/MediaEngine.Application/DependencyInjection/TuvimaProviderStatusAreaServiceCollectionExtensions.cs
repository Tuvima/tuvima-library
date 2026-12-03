using MediaEngine.Application.ProviderStatus;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaProviderStatusAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaProviderStatusArea(this IServiceCollection services)
    {
        services.AddSingleton<ProviderHealthMonitorService>();
        services.AddSingleton<IProviderHealthMonitor>(sp =>
            sp.GetRequiredService<ProviderHealthMonitorService>());
        // Shared by the Settings/Setup endpoints and the startup provider connection checks.
        services.AddSingleton<ProviderCredentialService>();
        return services;
    }
}
