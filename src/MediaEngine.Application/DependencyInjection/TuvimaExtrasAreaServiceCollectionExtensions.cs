using MediaEngine.Application.Extras;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaExtrasAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaExtrasArea(this IServiceCollection services)
    {
        services.AddSingleton<ISupportingFileTitleResolver, SupportingFileTitleResolver>();
        services.AddSingleton<SupportingFileListService>();
        services.AddSingleton<SupportingFileDiskService>();
        services.AddSingleton<SupportingFileSearchService>();
        services.AddSingleton<SupportingFileBulkService>();
        return services;
    }
}
