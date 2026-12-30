using MediaEngine.Api.Security;
using MediaEngine.Api.Services.Display;
using MediaEngine.Application.Canonical;
using MediaEngine.Application.Collections;
using MediaEngine.Application.DependencyInjection;
using MediaEngine.Application.Display;
using MediaEngine.Application.Extras;
using MediaEngine.Application.ItemCanonical;
using MediaEngine.Application.Metadata;
using MediaEngine.Application.Notifications;
using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;
using MediaEngine.Domain.Contracts;
using MediaEngine.Processors;
using MediaEngine.Processors.Contracts;
using MediaEngine.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaDisplayServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaDisplay(this IServiceCollection services)
    {
        services.AddSingleton<IByteStreamer, ByteStreamer>();
        services.AddSingleton<CollectionPresentationRepository>();
        services.AddTuvimaDisplayArea();
        services.AddApiReadServices();
        services.AddSingleton<ILibraryItemCurationRepository, LibraryItemCurationRepository>();
        services.AddSingleton<ILibraryItemDeletionRepository, LibraryItemDeletionRepository>();
        services.AddSingleton<IMetadataEditorRepository, MetadataEditorRepository>();
        services.AddSingleton<IItemCanonicalRepository, ItemCanonicalRepository>();
        services.AddSingleton<AlbumTrackManifestService>();
        services.AddTuvimaMetadataArea();
        services.AddTuvimaCanonicalArea();
        services.AddTuvimaItemCanonicalArea();

        // Raw projections remain shared and cacheable. The authorization projection
        // and composers are request scoped so every response uses current authority.
        services.AddScoped<AuthorizedDisplayProjectionReadService>();
        services.AddScoped<IDisplayProjectionReadService>(services =>
            services.GetRequiredService<AuthorizedDisplayProjectionReadService>());
        // The one access service every viewer read goes through (Vault sections spec D32): people, counts and anything that is not a list of works
        // start from its catalogue, built from the same authorized projection.
        services.AddScoped<IViewerAccessService, ViewerAccessService>();
        services.TryAddSingleton<IHeroPluginSlides, HeroPluginSlides>();
        services.AddScoped<RecentCatalogueReadService>();
        services.AddScoped<PersonalReviewService>();
        services.AddScoped<ReleaseFeedService>();
        services.AddScoped<DisplayRecentComposerService>();
        services.AddTuvimaDetailsArea();
        services.AddSingleton<MediaEngine.Storage.YourCopyReadRepository>();
        services.AddTuvimaExtrasArea();
        return services;
    }
}
