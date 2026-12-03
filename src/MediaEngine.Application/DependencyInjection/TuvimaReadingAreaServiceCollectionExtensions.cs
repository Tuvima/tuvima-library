using MediaEngine.Application.Reading;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaReadingAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaReadingArea(this IServiceCollection services)
    {
        // Page reader (PDF and comic reader spec WP1): comic page lists and page pictures, limits from config/reader.json.
        services.AddSingleton<ReaderConfigurationProvider>();
        services.AddSingleton<IReaderTitleService, ReaderTitleService>();
        services.AddSingleton<IComicPageService, ComicPageService>();
        return services;
    }
}
