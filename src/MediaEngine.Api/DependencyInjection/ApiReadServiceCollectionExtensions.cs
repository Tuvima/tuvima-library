using MediaEngine.Api.Services;
using MediaEngine.Api.Services.BatchEdit;
using MediaEngine.Api.Services.Collections;
using MediaEngine.Api.Services.EditSession;
using MediaEngine.Api.Services.Matching;
using MediaEngine.Api.Services.ReadServices;
using MediaEngine.Application.Artwork;
using MediaEngine.Application.BatchEdit;
using MediaEngine.Application.Collections;
using MediaEngine.Application.Collections.Packs;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.EditSession;
using MediaEngine.Application.ItemCanonical;
using MediaEngine.Application.Matching;
using MediaEngine.Application.Metadata;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Storage;

namespace MediaEngine.Api.DependencyInjection;

public static class ApiReadServiceCollectionExtensions
{
    public static IServiceCollection AddApiReadServices(this IServiceCollection services)
    {
        services.AddTuvimaReadServices();
        services.AddSingleton(sp => new MediaEngine.Application.Display.SharedListCache(
            sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger<MediaEngine.Application.Display.SharedListCache>()));
        services.AddSingleton<IPersonCreditReadService, PersonCreditReadService>();
        services.AddTuvimaBatchEditArea();
        services.AddScoped<LibraryBatchEditAccessService>();
        services.AddScoped<EditSessionAccessService>();
        services.AddTuvimaEditSessionArea();
        services.AddSingleton<IEditSessionChangeHandler, DetailsEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, ThingAddEditSessionChangeHandler>();
        services.AddScoped<RetailShowVerification>();
        services.AddScoped<RetailMatchWriter>();
        services.AddScoped<IRetailMatchWriter>(sp => sp.GetRequiredService<RetailMatchWriter>());
        services.AddSingleton<IEditSessionChangeHandler, IdentityEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, MatchRemovalEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, WikidataLinkEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, WikidataRemovalEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, ExtraMoveEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, SupportingFilesEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, BookmarksEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, VideoSeriesEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, VideoOrderEditSessionChangeHandler>();
        services.AddSingleton<IEditSessionChangeHandler, VideoRenameEditSessionChangeHandler>();
        services.AddScoped<IEpisodeSiblingMatcher, EpisodeSiblingMatcher>();
        services.AddScoped<IShowChildRematcher, ShowChildRematcher>();
        services.AddSingleton<IEditSessionChangeHandler, SiblingMatchEditSessionChangeHandler>();
        services.AddScoped<IUniversalSearchReadService, UniversalSearchReadService>();
        services.AddScoped<CharacterCreditSpoilerFilter>();
        services.AddSingleton<ICompanionChapterSource, CompanionChapterSource>();
        services.AddTuvimaCollectionsArea();
        services.AddScoped<CollectionCatalogService>();
        services.AddScoped<CollectionItemService>();
        services.AddScoped<CollectionArtworkService>();
        services.AddScoped<CollectionAuthoringService>();
        services.AddScoped<CollectionManagementService>();
        services.AddTuvimaArtworkArea();
        services.AddSingleton<ArtworkCanonicalSync>();
        services.AddSingleton<IEditSessionChangeHandler, ArtworkEditSessionChangeHandler>();
        services.AddSingleton<MediaEditorWorkVersionReadRepository>();
        services.AddSingleton<ItemQuickFactsRepository>();
        services.AddTuvimaMatchingArea();
        services.AddScoped<MediaEngine.Application.Extras.SupportingFileEditorReadService>();
        services.AddSingleton<MediaEditorFileCoverageRepository>();
        return services;
    }
}
