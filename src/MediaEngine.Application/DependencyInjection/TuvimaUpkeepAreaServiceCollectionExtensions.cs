using MediaEngine.Application.Upkeep;
using MediaEngine.Domain.Contracts;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaUpkeepAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaUpkeepArea(this IServiceCollection services)
    {
        services.AddSingleton<IAssetExportService, AssetExportService>();
        services.AddSingleton<IStorageMaintenanceService, StorageMaintenanceService>();
        return services;
    }
}
