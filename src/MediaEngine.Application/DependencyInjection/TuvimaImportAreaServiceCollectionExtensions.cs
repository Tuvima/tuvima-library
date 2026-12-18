using MediaEngine.Application.Import;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaImportAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaImportArea(this IServiceCollection services)
    {
        services.AddSingleton<IImportKindHandler, PackFileImportKindHandler>();
        services.AddSingleton<IImportKindHandler, MigrationPreviewHandler>();
        services.AddSingleton<IImportKindHandler, CollectionListImportKindHandler>();
        services.AddSingleton<ImportRecogniser>();
        return services;
    }
}
