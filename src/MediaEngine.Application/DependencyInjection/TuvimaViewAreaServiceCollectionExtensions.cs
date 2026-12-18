using MediaEngine.Application.View;

namespace MediaEngine.Application.DependencyInjection;

public static class TuvimaViewAreaServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaViewArea(this IServiceCollection services)
    {
        services.AddSingleton<ViewThumbnailService>();
        services.AddSingleton<IViewScopeStore, ViewScopePersistenceService>();
        services.AddSingleton<IViewScopeResolver, ViewScopeResolver>();
        services.AddSingleton<IViewResourceStore, ViewResourcePersistenceService>();
        services.AddSingleton<ViewOtherPeopleService>();
        services.AddSingleton<IViewOtherPeopleAuditor>(sp => sp.GetRequiredService<ViewOtherPeopleService>());
        services.AddSingleton<IViewOtherPeopleService>(sp => sp.GetRequiredService<ViewOtherPeopleService>());
        services.AddScoped<IViewResourceAuthorizationService, ViewResourceAuthorizationService>();
        services.AddSingleton<IViewAssetQueryBackend, ViewAssetQueryService>();
        services.AddSingleton<IViewSmartGalleryQueryService, ViewSmartGalleryQueryService>();
        services.AddScoped<IViewQueryOrchestrator, ViewQueryOrchestrator>();
        services.AddScoped<ViewDiscoveryService>();
        services.AddSingleton<ViewDocumentRuleService>();
        services.AddScoped<ViewDocumentBulkService>();
        services.AddScoped<ViewItemsEditService>();
        services.AddScoped<ViewPhotoGroupService>();
        services.AddScoped<ViewLibraryCapacityService>();
        services.AddScoped<ViewScopeService>();
        services.AddScoped<ViewAssetListingService>();
        services.AddScoped<ViewUploadRequestService>();
        services.AddSingleton<ViewTransferStagingService>();
        services.AddScoped<ViewTransferService>();
        services.AddScoped<ViewItemReadService>();
        services.AddScoped<ViewItemStateService>();
        services.AddScoped<ViewGalleryService>();
        services.AddScoped<ViewSourceAdminService>();
        services.AddScoped<ViewTrashDeletionPlanner>();
        services.AddScoped<ViewTrashDeletionService>();
        services.AddSingleton<ViewTrashRecoveryService>();
        services.AddSingleton<ViewSharedTransferService>();
        services.AddSingleton<IProfilePhotoDisposer, ProfilePhotoDisposer>();
        services.AddSingleton<IViewSharedContributionQueue, ViewSharedContributionQueue>();
        services.AddScoped<ViewSharedContributionService>();
        return services;
    }
}
