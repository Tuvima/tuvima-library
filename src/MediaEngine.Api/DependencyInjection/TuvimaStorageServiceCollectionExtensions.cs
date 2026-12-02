using MediaEngine.Api.Security;
using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Libraries;
using MediaEngine.Api.Services.LocalAssets;
using MediaEngine.Api.Services.LocalAssets.Filing;
using MediaEngine.Api.Services.LocalAssets.Intake;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Api.Services.Settings;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.Services;
using MediaEngine.Domain.Capabilities;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Entities;
using MediaEngine.Domain.Services;
using MediaEngine.Identity;
using MediaEngine.Identity.Contracts;
using MediaEngine.Providers.Contracts;
using MediaEngine.Providers.Helpers;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Contracts;
using MediaEngine.Storage.Playback;
using MediaEngine.Storage.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaStorageServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaStorage(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<CollectionDisplayOverrideRepository>();
        services.AddSingleton<ITransactionJournal, TransactionJournal>();
        services.AddSingleton<IMediaAssetRepository, MediaAssetRepository>();
        services.AddSingleton<ILocalAssetRepository, LocalAssetRepository>();
        services.AddSingleton<IViewIntakeRepository, ViewIntakeRepository>();
        services.AddSingleton<IViewTrashRepository, ViewTrashRepository>();
        services.AddSingleton<IViewTrashPurgeRepository, ViewTrashPurgeRepository>();
        services.AddSingleton<IViewMissingFileRepository, ViewMissingFileRepository>();
        services.AddSingleton<IViewCatalogueRepository, ViewCatalogueRepository>();
        services.AddSingleton<IDocumentFilingRepository, DocumentFilingRepository>();
        services.AddSingleton<IDocumentBulkRepository, DocumentBulkRepository>();
        services.AddSingleton<IDocumentRuleRepository, DocumentRuleRepository>();
        services.AddSingleton<DocumentRulesQueue>();
        services.AddSingleton<IViewProfileRepository, ViewProfileRepository>();
        services.AddSingleton<IViewFaceRepository, ViewFaceRepository>();
        services.AddSingleton<IViewPersonalSpaceRepository, ViewPersonalSpaceRepository>();
        services.AddSingleton<IViewSharedLibraryRepository, ViewSharedLibraryRepository>();
        services.AddSingleton<IProfilePersonalMediaRepository, ProfilePersonalMediaRepository>();
        services.AddSingleton<ViewStorageService>();
        services.AddSingleton<ViewSharedSourceService>();
        services.AddSingleton<IViewGalleryRepository, ViewGalleryRepository>();
        services.AddSingleton<IViewDiscoveryRepository, ViewDiscoveryRepository>();
        services.AddSingleton<ICollectionViewSourceRepository, CollectionViewSourceRepository>();
        services.AddSingleton<PersonalMediaActivityRecorder>();
        services.AddHostedService(sp => sp.GetRequiredService<PersonalMediaActivityRecorder>());
        services.AddSingleton<ViewLibraryService>();
        services.AddSingleton<ViewMissingFileService>();
        services.AddSingleton<IViewMissingFileSweeper>(sp => sp.GetRequiredService<ViewMissingFileService>());
        services.AddSingleton<ViewIntakeAreas>();
        services.AddSingleton<ViewIntakeActivity>();
        services.AddSingleton<ViewIntakeFiler>();
        services.AddSingleton<ViewIntakeAdminService>();
        services.AddSingleton<ViewDuplicatesService>();
        services.AddSingleton<IViewTidyRepository, ViewTidyRepository>();
        services.AddSingleton<ViewTidyService>();
        services.AddSingleton<ViewThumbnailService>();
        services.AddSingleton<IViewPathIndexer>(sp => sp.GetRequiredService<ViewLibraryService>());
        services.AddScoped<IViewRequestProfileContext, HttpViewRequestProfileContext>();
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
        services.AddScoped<ViewTrashDeletionPlanner>();
        services.AddScoped<ViewTrashDeletionService>();
        services.AddSingleton<ViewTrashRecoveryService>();
        services.AddSingleton<ViewSharedTransferService>();
        services.AddSingleton<IProfilePhotoDisposer, ProfilePhotoDisposer>();
        services.AddSingleton<IViewSharedContributionQueue, ViewSharedContributionQueue>();
        services.AddScoped<ViewSharedContributionService>();
        services.AddHostedService<ViewSharedContributionHostedService>();
        services.AddSingleton<LibraryItemDeletionService>();
        services.AddSingleton(sp => new MediaEngine.Api.Services.Libraries.RecycleBinService(
            sp.GetRequiredService<AssetPathService>().DataRoot,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("MediaEngine.Api.Services.Libraries.RecycleBinService")));
        services.AddSingleton<ExcludedFileService>();
        services.AddSingleton<FolderJobService>();
        services.AddSingleton<IEntityRescorer, ClaimRescorer>();
        // Removes the files Tuvima wrote for a title that a library move or a change of kind merged away. Registered here only, so every composition has it.
        services.AddSingleton<MediaEngine.Api.Services.Libraries.Moves.MoveOwnedFileCleaner>();
        services.AddSingleton<FolderKindChangeRunner>();
        services.AddSingleton<FolderKindChangeService>();
        services.AddSingleton<ServerFolderBrowserService>();
        services.AddSingleton<MediaEngine.Api.Services.Libraries.LibraryAddFilesService>();
        services.AddSingleton<ImportFolderApplier>();
        // What the /settings connection point calls: one service per area, scoped because the sign-in policy takes the scoped secure-account check.
        services.AddScoped<AuthSettingsService>();
        services.AddScoped<LibrarySettingsReadService>();
        services.AddScoped<LibrarySettingsWriteService>();
        services.AddScoped<WriteBackSettingsService>();
        services.AddScoped<PathProbeService>();
        services.AddScoped<ProviderSettingsService>();
        services.AddScoped<ProviderSampleService>();
        services.AddScoped<ProviderIconService>();
        services.AddScoped<OrganizationTemplateService>();
        services.AddScoped<PipelineSettingsService>();
        services.AddScoped<MediaTypeSettingsService>();
        services.AddScoped<ServerGeneralSettingsService>();
        services.AddSingleton<SetupMediaLocationValidationService>();
        services.AddSingleton<IFileHashCacheRepository, FileHashCacheRepository>();
        services.AddSingleton(_ => new TuvimaDataPaths(configuredPath: null));
        services.AddSingleton(sp =>
        {
            var core = sp.GetRequiredService<IConfigurationLoader>().LoadCore();
            return new AssetPathService(core.LibraryRoot, core.StoragePolicy, core.DataRoot);
        });
        services.AddSingleton<IAssetExportService, AssetExportService>();
        services.AddSingleton<ITextTrackExportService, TextTrackExportService>();
        services.AddSingleton<ICollectionRepository, CollectionRepository>();
        services.AddSingleton<IPlaylistRepository, PlaylistRepository>();
        services.AddSingleton<ICollectionPlacementRepository, CollectionPlacementRepository>();
        services.AddSingleton<ICollectionListRepository, CollectionListRepository>();
        services.AddSingleton<IListImportCandidateRepository, ListImportCandidateRepository>();
        services.AddSingleton<IProviderConfigurationRepository, ProviderConfigurationRepository>();
        services.AddSingleton<IProfileRepository, ProfileRepository>();
        services.AddSingleton<DataStoreVersionRepository>();
        services.AddSingleton<AccountRepository>();
        services.AddSingleton<IAccountRepository>(sp => sp.GetRequiredService<AccountRepository>());
        services.AddSingleton<IAccessRepository>(sp => sp.GetRequiredService<AccountRepository>());
        services.AddSingleton<IAccountAccessMutationRepository>(sp => sp.GetRequiredService<AccountRepository>());
        services.AddSingleton<IHouseholdRepository, HouseholdRepository>();
        services.AddSingleton<IProfileAccessRepository, ProfileAccessRepository>();
        services.AddSingleton<IHouseholdLibraryAccessRepository, HouseholdLibraryAccessRepository>();
        services.AddSingleton<IHouseholdKidSettingsRepository, HouseholdKidSettingsRepository>();
        services.AddSingleton<IApplicationRepository, ApplicationRepository>();
        services.AddSingleton<IIdentityRepository, IdentityRepository>();
        // The Vault (Videos spec WP9): the list of Vault libraries, per-profile Vault access and device-session unlocks (Vault mode uses the profile PIN),
        // and the Vault's own name and artwork records. VaultAccessResolver is what every catalogue check asks first.
        services.AddSingleton<IVaultLibraryRepository, VaultLibraryRepository>();
        services.AddSingleton<INsfwAccessRepository, NsfwAccessRepository>();
        services.AddSingleton<IVaultSectionGrantRepository, VaultSectionGrantRepository>();
        services.AddSingleton<IVaultMoveRepository, VaultMoveRepository>();
        services.AddSingleton<IMovedItemStateCarry, MovedItemStateCarry>();
        services.AddSingleton<IVaultNameRepository, VaultNameRepository>();
        services.AddSingleton<IVaultArtworkRepository, VaultArtworkRepository>();
        // How each Vault video was matched, where its fields came from, its fingerprints and the quiet Vault activity list (WP12).
        services.AddSingleton<IVaultMatchRepository, VaultMatchRepository>();
        services.AddSingleton<IVaultActivityRepository, VaultActivityRepository>();
        // The Vault's own lists for browsing: scenes, folders, performers, studios and tags (WP14).
        services.AddSingleton<IVaultBrowseRepository, VaultBrowseRepository>();
        // The Vault's images and galleries, built on View's photo system with the Vault scope on (WP16).
        services.AddSingleton<IVaultImageRepository, VaultImageRepository>();
        services.AddSingleton<IVaultGalleryRepository, VaultGalleryRepository>();
        services.AddSingleton<IVaultImageIndexer>(sp => sp.GetRequiredService<ViewLibraryService>());
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultImageService>();
        services.AddSingleton<VaultAccessResolver>();
        services.AddSingleton<IAccountSignInMethodRepository, AccountSignInMethodRepository>();
        services.AddSingleton<IClientAuthorizationRepository, ClientAuthorizationRepository>();
        services.AddSingleton<OnboardingRepository>();
        services.AddSingleton<SetupCodeRepository>();
        services.AddSingleton<OnboardingActivationGate>();
        services.AddSingleton<IPasswordHasher<ProfileCredential>, PasswordHasher<ProfileCredential>>();
        services.AddSingleton<IPasswordHasher<AccountCredential>, PasswordHasher<AccountCredential>>();
        services.AddIdentityCore<Account>().AddUserStore<AccountPasskeyStore>();
        // Passkey relying-party settings come from the public address, re-read for every scope so a
        // changed address applies without a restart. PasskeyHandler takes IOptions, which is cached for
        // the process, so hand it the per-scope snapshot instead.
        services.AddSingleton<IConfigureOptions<IdentityPasskeyOptions>, PublicAddressPasskeyOptions>();
        services.AddScoped<IOptions<IdentityPasskeyOptions>>(sp => sp.GetRequiredService<IOptionsSnapshot<IdentityPasskeyOptions>>());
        services.AddScoped<IPasskeyHandler<Account>, PasskeyHandler<Account>>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAuthenticationPolicyProvider, ConfigurationAuthenticationPolicyProvider>();
        services.AddSingleton<IOutsideAccessPolicy, ConfigurationOutsideAccessPolicy>();
        services.AddSingleton<AuthenticationProviderConfigurationService>();
        services.AddSingleton<AuthenticationPolicyMutationGate>();
        services.AddSingleton<ExternalIdentityTransactionService>();
        services.AddSingleton<IFirstRunSetupState, MediaEngine.Api.Services.FirstRunSetupState>();
        services.AddSingleton<IFirstPartyIdentityService, FirstPartyIdentityService>();
        services.AddSingleton<IProfilePinVerifier>(sp => (FirstPartyIdentityService)sp.GetRequiredService<IFirstPartyIdentityService>());
        services.AddSingleton<IOutsideSessionEnder>(sp => (FirstPartyIdentityService)sp.GetRequiredService<IFirstPartyIdentityService>());
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultAdministrationService>();
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultOperationGate>();
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultFolderAttachmentService>();
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultSiblingLibraryService>();
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultMoveSignal>();
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultMoveService>();
        services.AddSingleton<MediaEngine.Api.Services.Vault.VaultMoveRunner>();
        services.AddTuvimaSecurity();
        services.AddSingleton<SetupSessionService>();
        services.AddSingleton<SetupPreflightService>();
        services.AddSingleton<IProfileWorkPreferencesRepository, ProfileWorkPreferencesRepository>();
        services.AddSingleton<IProfileSequencePreferencesRepository, ProfileSequencePreferencesRepository>();
        services.AddSingleton<IUniverseEnrichmentStatusRepository, UniverseEnrichmentStatusRepository>();
        services.AddSingleton<IViewerProgressRepository, ViewerProgressRepository>();
        services.AddSingleton<ITasteProfileRepository, TasteProfileRepository>();
        services.AddSingleton<IProfileService, ProfileService>();
        services.AddSingleton<IAccountExternalLoginRepository, AccountExternalLoginRepository>();
        services.AddSingleton<IAccountExternalLoginService, AccountExternalLoginService>();

        services.AddSingleton<IMetadataClaimRepository, MetadataClaimRepository>();
        services.AddSingleton<ICanonicalValueRepository, CanonicalValueRepository>();
        services.AddSingleton<IAiFeaturePersistenceRepository>(sp =>
            (IAiFeaturePersistenceRepository)sp.GetRequiredService<ICanonicalValueRepository>());
        services.AddSingleton<IPersonRepository, PersonRepository>();
        services.AddSingleton<IWorkRepository, WorkRepository>();
        services.AddSingleton<IVideoOrderRepository, VideoOrderRepository>();
        services.AddSingleton<IVideoSeriesRepository, VideoSeriesRepository>();
        services.AddSingleton<ISeriesManifestRepository, SeriesManifestRepository>();
        services.AddSingleton<ISeriesPlacementRepository, SeriesPlacementRepository>();
        services.AddSingleton<IBookFormatSiblingFinder, BookFormatSiblingFinder>();
        services.AddSingleton<IMovieEditionSiblingFinder, MovieEditionSiblingFinder>();
        services.AddSingleton<HierarchyResolver>();
        services.AddSingleton<WorkHierarchyMaintenanceService>();
        services.AddSingleton<IWorkIdentityReconciliationService, WorkIdentityReconciliationService>();
        services.AddSingleton<WorkClaimRouter>();
        services.AddSingleton<CatalogUpsertService>();
        services.AddSingleton<IMediaEntityChainFactory, MediaEntityChainFactory>();
        services.AddSingleton<ITvReassignmentRepository, TvReassignmentRepository>();
        services.AddSingleton<IQidLabelRepository, QidLabelRepository>();
        services.AddSingleton<ICanonicalValueArrayRepository, CanonicalValueArrayRepository>();

        services.AddSingleton<IFictionalEntityRepository, FictionalEntityRepository>();
        services.AddSingleton<IEntityRelationshipRepository, EntityRelationshipRepository>();
        services.AddSingleton<INarrativeRootRepository, NarrativeRootRepository>();
        services.AddSingleton<IPluginLoreRepository, PluginLoreRepository>();
        services.AddSingleton<ICharacterPortraitRepository, CharacterPortraitRepository>();
        services.AddSingleton<IEntityAssetRepository, EntityAssetRepository>();
        services.AddSingleton<ITextTrackRepository, TextTrackRepository>();
        services.AddSingleton<ISubtitleIndexRepository, SubtitleIndexRepository>();
        services.AddSingleton<IBridgeIdRepository, BridgeIdRepository>();
        services.AddSingleton<IEntityTimelineRepository, EntityTimelineRepository>();
        services.AddSingleton<IReviewQueueRepository, ReviewQueueRepository>();
        // Wakes the background workers when work arrives, so they do not look on a short timer (health pass WP21).
        services.AddSingleton<WorkSignal>();
        services.AddSingleton<IMediaOperationRepository, MediaOperationRepository>();
        services.TryAddSingleton<IMediaInspectionHoldRepository, MediaInspectionHoldRepository>();
        services.AddSingleton<IScheduledTaskRunRepository, ScheduledTaskRunRepository>();
        services.AddSingleton<IApprovalRecordRepository, ApprovalRecordRepository>();
        services.AddSingleton<IAiUsageRecordRepository, AiUsageRecordRepository>();
        services.AddSingleton<IPluginRecordRepository, PluginRecordRepository>();
        services.AddSingleton<IPluginActivityRepository, PluginActivityRepository>();
        services.AddSingleton<IPluginLibraryLimitRepository, PluginLibraryLimitRepository>();
        services.AddSingleton<IPluginDataRepository, PluginDataRepository>();
        services.AddSingleton<IPluginProfileConnectionRepository, PluginProfileConnectionRepository>();
        services.AddSingleton<IPluginOutboxRepository, PluginOutboxRepository>();
        services.AddSingleton<IPluginDisplayRepository, PluginDisplayRepository>();
        services.AddSingleton<INotificationRepository, NotificationRepository>();
        services.AddSingleton<IBackupDestinationRepository, BackupDestinationRepository>();
        services.AddSingleton<IPluginEventCursorRepository, PluginEventCursorRepository>();
        services.AddSingleton<IAccountNoticeDismissalRepository, AccountNoticeDismissalRepository>();
        services.AddSingleton<IProfileNoticeDismissalRepository, ProfileNoticeDismissalRepository>();
        services.AddSingleton<IPersonalActivityRepository, PersonalActivityRepository>();
        services.AddSingleton<IProfileGridPreferenceRepository, ProfileGridPreferenceRepository>();
        services.AddSingleton<IProfileHeroSettingsRepository, ProfileHeroSettingsRepository>();
        services.AddSingleton<ITasteOverrideRepository, TasteOverrideRepository>();
        services.TryAddSingleton<IIngestionQueueProgressRepository, IngestionQueueProgressRepository>();
        services.AddSingleton<IFolderOrganiseLogRepository, FolderOrganiseLogRepository>();
        services.AddSingleton<IFolderKindChangeRepository, FolderKindChangeRepository>();
        services.AddSingleton<IExcludedSourceFileRepository, ExcludedSourceFileRepository>();
        services.AddSingleton<IItemExtraRepository, ItemExtraRepository>();
        services.AddSingleton<IImportUploadRepository, ImportUploadRepository>();
        services.AddSingleton<IUnmatchedAssetRepository, UnmatchedAssetRepository>();
        services.AddSingleton<ILibraryFolderTitleCountRepository, LibraryFolderTitleCountRepository>();
        services.AddSingleton<ILibraryFolderWorkRepository, LibraryFolderWorkRepository>();
        // The first check of a newly added folder (Library setup D35, D61). The hold is registered here, before the ingestion modules,
        // so their "nothing is ever held" default does not apply.
        services.AddSingleton<FolderFirstCheckSignal>();
        services.AddSingleton<IFolderFirstCheckRepository, FolderFirstCheckRepository>();
        // Files per library for a folder or a list of files: the one grouped read behind "who would lose sight" (simpler access D13).
        services.AddSingleton<IMediaAssetLibraryCountRepository, MediaAssetLibraryCountRepository>();
        // One library's events, read from the tables that already hold them (Library pages D16).
        services.AddSingleton<ILibraryActivityReadRepository, LibraryActivityReadRepository>();
        services.AddSingleton<IAreaReadinessReadRepository, AreaReadinessReadRepository>();
        // The runs History reads (spec library-activity WP1): one entry per scan, refresh, fix or removal.
        services.AddSingleton<IActivityRunStore, ActivityRunRepository>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IFilingHold, FolderFirstCheckFilingHold>();
        services.AddSingleton<MediaEngine.Ingestion.Services.UnmatchedFileMarker>();
        services.AddSingleton<MediaEditorCommitRepository>();
        services.AddSingleton<MediaFileWriteIntentRepository>();
        services.AddSingleton<ViewItemFileWriteRepository>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IFileMoveInProgress>(sp => sp.GetRequiredService<MediaFileWriteIntentRepository>());
        services.AddSingleton<MediaEngine.Domain.Contracts.IFilingQueue>(sp => sp.GetRequiredService<MediaFileWriteIntentRepository>());
        services.AddSingleton<MediaEngine.Domain.Contracts.IFileWriteQueue, MediaEngine.Api.Services.FileWrites.FileWriteQueue>();
        services.AddSingleton<MediaEngine.Api.Services.FileWrites.RestoredFileWriteQueuer>();
        services.AddSingleton<MusicPairingCommitRepository>();
        services.AddSingleton<MediaEditorEditionArtworkRepository>();
        services.AddSingleton<IMediaOperationEventRepository, MediaOperationEventRepository>();
        services.AddSingleton<IEntityCapabilityStateRepository, EntityCapabilityStateRepository>();
        services.AddSingleton<IMediaOperationTracker, MediaOperationTracker>();
        services.AddSingleton<CapabilityRegistry>();
        services.AddSingleton<CapabilityPlanner>();
        services.AddSingleton<ILibraryItemRepository, LibraryItemRepository>();
        services.AddSingleton<ISearchIndexRepository, SearchIndexRepository>();
        services.AddSingleton<IPlaybackSegmentRepository, PlaybackSegmentRepository>();
        services.AddSingleton<IMediaAssetCoverageRepository, MediaAssetCoverageRepository>();
        services.AddSingleton<SearchService>();
        services.AddSingleton<ISearchService>(sp => sp.GetRequiredService<SearchService>());
        services.AddSingleton<RetailMatchPreviewService>();
        services.AddSingleton<IImageCacheRepository, ImageCacheRepository>();
        services.AddSingleton<IProviderResponseCacheRepository, ProviderResponseCacheRepository>();
        services.AddSingleton<ISearchResultsCacheRepository, SearchResultsCacheRepository>();
        services.AddSingleton<IProviderHealthRepository, ProviderHealthRepository>();
        services.AddSingleton<IProviderConnectionCheckRepository, ProviderConnectionCheckRepository>();
        services.AddSingleton<IIdentityJobRepository, IdentityJobRepository>();
        services.AddSingleton<IWorkReadinessRepository, WorkReadinessRepository>();
        services.AddSingleton<IRetailCandidateRepository, RetailCandidateRepository>();
        services.AddSingleton<IWikidataCandidateRepository, WikidataCandidateRepository>();

        services.AddSingleton<IReaderBookmarkRepository, ReaderBookmarkRepository>();
        services.AddSingleton<IPageBookmarkRepository, PageBookmarkRepository>();
        services.AddSingleton<IReaderHighlightRepository, ReaderHighlightRepository>();
        services.AddSingleton<IReaderStatisticsRepository, ReaderStatisticsRepository>();
        services.AddSingleton<SystemActivityRepository>();
        services.AddSingleton<ISystemActivityRepository>(sp => sp.GetRequiredService<SystemActivityRepository>());
        services.AddSingleton<ISystemActivityRetention>(sp => sp.GetRequiredService<SystemActivityRepository>());
        services.AddSingleton<ISystemActivityRangeReader>(sp => sp.GetRequiredService<SystemActivityRepository>());
        services.AddSingleton<IIngestionLogRepository, IngestionLogRepository>();
        services.AddSingleton<UserStateRepository>();
        services.AddSingleton<IUserStateStore>(sp => sp.GetRequiredService<UserStateRepository>());
        services.AddSingleton<IPersonalStatusRepository, PersonalStatusRepository>();
        services.AddSingleton<IProfileStateRepository, ProfileStateRepository>();
        services.AddSingleton<ITvEpisodeCreditRepository, TvEpisodeCreditRepository>();

        services.AddSingleton<CollectionBackfillService>();
        services.AddSingleton<LibraryReconciliationService>();
        services.AddSingleton<IReconciliationService>(sp =>
            sp.GetRequiredService<LibraryReconciliationService>());
        services.AddSingleton<UISettingsCascadeResolver>();
        services.AddSingleton<UISettingsCacheRepository>();
        services.AddSingleton<IStorageMaintenanceService, StorageMaintenanceService>();
        return services;
    }
}
