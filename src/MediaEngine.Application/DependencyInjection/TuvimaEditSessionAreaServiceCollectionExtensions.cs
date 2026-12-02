using MediaEngine.Application.EditSession;
using MediaEngine.Application.Services;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaEditSessionAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaEditSessionArea(this IServiceCollection services)
    {
        services.AddSingleton<IEditSubject, PersonEditSubject>();
        services.AddSingleton<IEditSubject, SeriesEditSubject>();
        services.AddSingleton<IEditSubject, UniverseEditSubject>();
        services.AddSingleton<IEditSubject, CuratedCollectionEditSubject>();
        services.AddSingleton<IEditSubject, FictionalEntityEditSubject>();
        services.AddSingleton<EditSubjectDirectory>();
        services.AddSingleton<EditorSeriesGuard>();
        services.AddSingleton<EditorSeriesReadService>();
        services.AddScoped<EditorUniverseThingsService>();
        services.AddSingleton<EditSessionCallerAccessor>();
        services.AddSingleton<VideoOrderWriter>();
        services.AddSingleton<IEditSessionFileWrites, EditSessionFileWrites>();
        services.AddSingleton<IEditSessionService, EditSessionService>();
        services.AddSingleton<ItemQuickFactsService>();
        // The universal editor's v5 header, current match, document details and folder tree, and the numbers they read (config/editor.json).
        services.AddSingleton<EditorConfigurationProvider>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IEditorConfigurationSource>(sp => sp.GetRequiredService<EditorConfigurationProvider>());
        services.AddSingleton(sp => new EditorProviderNames(sp.GetRequiredService<MediaEngine.Domain.Contracts.IConfigurationLoader>()));
        services.AddScoped<EditorHeaderReadService>();
        services.AddScoped<IEditorFamilySource>(sp => sp.GetRequiredService<EditorHeaderReadService>());
        services.AddScoped<EditorCurrentMatchService>();
        services.AddScoped<EditorSuggestDetailsService>();
        services.AddScoped<EditorFolderTreeService>();
        return services;
    }
}
