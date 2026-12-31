using MediaEngine.Application.ReadServices;
using MediaEngine.Application.Services;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaReadServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaReadServices(this IServiceCollection services)
    {
        services.AddSingleton<IActivityLogReadService, ActivityLogReadService>();
        services.AddSingleton<LibraryActivityReadService>();
        services.AddSingleton<AreaReadinessReadService>();
        services.AddSingleton<ActivityRunReadService>();
        services.AddSingleton<IVisibilityAfterMoveReadService, VisibilityAfterMoveReadService>();
        services.AddSingleton<IIngestionPresentationReadService, IngestionPresentationReadService>();
        services.AddSingleton<JourneyReadService>();
        services.AddSingleton<IJourneyReadService>(sp => sp.GetRequiredService<JourneyReadService>());
        services.AddSingleton<IPersonAliasReadService, PersonAliasReadService>();
        services.AddSingleton<IPersonPresenceReadService, PersonPresenceReadService>();
        services.AddSingleton<IPersonWorksReadService, PersonWorksReadService>();
        services.AddSingleton<IPersonAssetScopeReadService, PersonAssetScopeReadService>();
        services.AddSingleton<IProfileOverviewReadService, ProfileOverviewReadService>();
        services.AddSingleton<IWorkDetailReadService, WorkDetailReadService>();
        services.AddSingleton<ILibraryOverviewReadService, LibraryOverviewReadService>();
        services.AddSingleton<ILibraryWorkFeedReadService, LibraryWorkFeedReadService>();
        services.AddSingleton<ILibraryCurationReadService, LibraryCurationReadService>();
        services.AddSingleton<IMetadataClaimHistoryReadService, MetadataClaimHistoryReadService>();
        services.AddSingleton<ICollectionBrowseReadService, CollectionBrowseReadService>();
        services.AddSingleton<ICollectionSearchReadService, CollectionSearchReadService>();
        services.AddSingleton<ICollectionMediaLookupReadService, CollectionMediaLookupReadService>();
        services.AddSingleton<UniverseLinkCache>();
        services.AddSingleton<IReviewQueueReadService, ReviewQueueReadService>();
        services.AddSingleton<INeedsReviewRowContextReadService, NeedsReviewRowContextReadService>();
        services.AddSingleton<INeedsReviewListReadService, NeedsReviewListReadService>();
        services.AddSingleton<EditorSuggestionReadService>();
        services.AddSingleton<PersonEditorReadService>();
        services.AddSingleton<MediaEditorNavigationReadService>();
        services.AddSingleton<IMediaEditorNavigationReadService>(sp => sp.GetRequiredService<MediaEditorNavigationReadService>());
        services.AddSingleton<IMediaEditorMembershipReadService>(sp => sp.GetRequiredService<MediaEditorNavigationReadService>());
        services.AddSingleton<IMediaEditorOwnedChildReadService, MediaEditorOwnedChildReadService>();
        services.AddSingleton<MediaEditorSelectionHistoryReadService>();
        services.AddSingleton<HierarchyAlignmentService>();
        services.AddSingleton<IHierarchyAlignmentService>(sp => sp.GetRequiredService<HierarchyAlignmentService>());
        services.AddSingleton<CollectionCatalogReadService>();
        services.AddSingleton<CollectionLaneReadService>();
        services.AddScoped<CharacterFirstSeenReader>();
        services.AddScoped<CharacterSpoilerService>();
        services.AddScoped<UniverseConnectionsReadService>();
        services.AddScoped<UniverseClientReadService>();
        services.AddScoped<MediaEngine.Storage.CharacterMediaRepository>();
        services.AddScoped<CharacterMediaReader>();
        services.AddScoped<UniverseContentsReadService>();
        services.AddScoped<UniversePageReadService>();
        services.AddScoped<CompanionContextReadService>();
        services.AddSingleton<ArtworkLibraryReadService>();
        services.AddScoped<ProfileStateAccessService>();
        services.AddScoped<EntityAppearanceReadService>();
        return services;
    }
}
