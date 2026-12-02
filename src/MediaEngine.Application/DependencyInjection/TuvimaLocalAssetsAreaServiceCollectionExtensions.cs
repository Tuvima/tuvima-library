using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.LocalAssets.Filing;
using MediaEngine.Application.LocalAssets.Intake;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaLocalAssetsAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaLocalAssetsArea(this IServiceCollection services)
    {
        services.AddSingleton<DocumentRulesQueue>();
        services.AddSingleton<ViewStorageService>();
        services.AddSingleton<ViewSharedSourceService>();
        services.AddSingleton<ViewLibraryService>();
        services.AddSingleton<ViewMissingFileService>();
        services.AddSingleton<IViewMissingFileSweeper>(sp => sp.GetRequiredService<ViewMissingFileService>());
        services.AddSingleton<ViewIntakeAreas>();
        services.AddSingleton<ViewIntakeActivity>();
        services.AddSingleton<ViewIntakeFiler>();
        services.AddSingleton<ViewIntakeAdminService>();
        services.AddSingleton<ViewDuplicatesService>();
        services.AddSingleton<ViewTidyService>();
        services.AddSingleton<IViewPathIndexer>(sp => sp.GetRequiredService<ViewLibraryService>());
        return services;
    }
}
