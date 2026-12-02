using MediaEngine.Api.Services;
using MediaEngine.Api.Services.Artwork;
using MediaEngine.Api.Services.EngineLogs;
using MediaEngine.Api.Services.FileWrites;
using MediaEngine.Api.Services.Libraries;
using MediaEngine.Api.Services.LocalAssets.Intake;
using MediaEngine.Api.Services.Playback;
using MediaEngine.Api.Services.Plugins;
using MediaEngine.Api.Services.ScheduledTasks;
using MediaEngine.Api.Services.Vault;
using MediaEngine.Api.Services.View;
using MediaEngine.Application.FileWrites;
using MediaEngine.Application.Libraries;
using MediaEngine.Application.LocalAssets;
using MediaEngine.Application.LocalAssets.Filing;
using MediaEngine.Application.LocalAssets.Intake;
using MediaEngine.Application.LocalAssets.Ocr;
using MediaEngine.Application.Services;
using MediaEngine.Providers.Services;
using MediaEngine.Storage;
using MediaEngine.Storage.Services;

namespace MediaEngine.Api.DependencyInjection;

public static class TuvimaHostedServiceCollectionExtensions
{
    public static IServiceCollection AddTuvimaHostedServices(this IServiceCollection services)
    {
        services.AddSingleton<EnrichmentPipelineExecutionGate>();

        // The Vault's folder list for the logging and activity writers (Videos spec D17). Started first so no line is written before it is known.
        services.AddSingleton<VaultLocationGuardRefreshService>();
        services.AddHostedService(sp => sp.GetRequiredService<VaultLocationGuardRefreshService>());
        services.AddHostedService<MediaEngine.Api.Services.Vault.VaultMoveWorker>();

        // Logs page and log/activity retention (recurring runs are recorded through the ScheduledTaskRunner).
        services.AddSingleton(EngineLogLocation.FromEnvironment());
        services.AddSingleton<ITechnicalLogService, TechnicalLogService>();
        services.AddSingleton<ILogExportService, LogExportService>();
        services.AddSingleton<ActivityRetentionPruner>();
        services.AddHostedService<LogFileRetentionService>();
        // Write queue measurements (health pass D18): a summary of waits and holds per caller, only when writes happened.
        services.AddHostedService<WriteQueueSummaryService>();

        // IHostedService.StartAsync methods are awaited sequentially before Kestrel
        // accepts requests. Keep the two startup data repairs first.
        services.AddHostedService<UISettingsCacheWarmupHostedService>();
        services.AddHostedService<OrphanReviewQueuePurgeHostedService>();
        services.AddHostedService<AiUnavailableQuarantineRecoveryHostedService>();
        services.AddHostedService<ScheduledTaskRunRecoveryHostedService>();

        services.AddSingleton<EncodeQueueService>();
        services.AddHostedService<PlaybackActivityService>();
        services.AddHostedService(sp => sp.GetRequiredService<EncodeQueueService>());
        // Scrub previews: the lowest-priority job, one file at a time, plus the gradual pass that queues them.
        services.AddHostedService<ScrubPreviewOperationWorker>();
        services.AddHostedService<ScrubPreviewBackfillService>();
        // Bookmark frames: the quick worker that takes each still, and the housekeeping pass behind it.
        services.AddHostedService<BookmarkFrameOperationWorker>();
        services.AddHostedService<BookmarkFrameMaintenanceService>();
        services.AddHostedService(provider => provider.GetRequiredService<AdaptiveHlsCleanupService>());
        services.AddHostedService<FolderHealthService>();
        services.AddHostedService(sp => sp.GetRequiredService<MetadataHarvestingService>());
        services.AddHostedService<NightlyEnrichmentSweepService>();
        services.AddHostedService<ProviderActivityBroadcastService>();
        services.AddHostedService(sp => sp.GetRequiredService<ProviderHealthMonitorService>());
        services.AddHostedService<ProviderStartupCheckService>();
        services.AddHostedService<ActivityPruningService>();
        services.AddHostedService<MediaOperationRecoveryHostedService>();
        services.AddHostedService<FolderOrganiseJobWorker>();
        services.AddSingleton<OutsideChangeGuard>();
        services.AddSingleton<IAssetRereader, IngestionAssetRereader>();
        services.AddSingleton<IFileWriteTargetWriter, MediaAssetFileWriter>();
        // The profile name written into View files (batched write-back D7 to D9).
        services.AddSingleton<IFileWriteTargetWriter, MediaEngine.Application.LocalAssets.FileWrites.ViewItemFileWriter>();
        services.AddSingleton<LibraryMoveRunner>();
        services.AddSingleton<FileWriteScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<FileWriteScheduler>());
        services.AddSingleton<IngestionQueueProgressService>();
        services.AddSingleton<IIngestionQueueProgressService>(sp => sp.GetRequiredService<IngestionQueueProgressService>());
        services.AddHostedService(sp => sp.GetRequiredService<IngestionQueueProgressService>());
        services.AddHostedService<TextTrackRefreshOperationWorker>();
        services.AddSingleton<DocumentTextReadService>();
        services.AddHostedService<DocumentTextReadOperationWorker>();
        services.AddSingleton<DocumentFilingService>();
        services.AddHostedService<DocumentApplyRulesOperationWorker>();
        services.AddSingleton<IOcrProcessRunner, OcrProcessRunner>();
        services.AddSingleton<IOcrService, OcrService>();
        services.AddSingleton<DocumentOcrQueue>();
        services.AddTuvimaHttpClient(OcrLanguageDownloader.HttpClientName, TimeSpan.FromMinutes(10), addStandardResilience: false);
        services.AddSingleton<OcrLanguageDownloader>();
        services.AddSingleton<DocumentOcrService>();
        services.AddHostedService<DocumentOcrOperationWorker>();
        // People (spec view-people-search WP7): looks through each person's own photos for faces in the background. The face engine itself is
        // registered here too: it runs YuNet and SFace once the models and the native runtime have been fetched through Tools, and until then
        // reports itself unavailable so nothing is looked at.
        services.AddSingleton<MediaEngine.Api.Services.Faces.IFaceEngine, MediaEngine.Api.Services.Faces.OnnxFaceEngine>();
        services.AddSingleton<MediaEngine.Api.Services.Faces.FaceScanService>();
        services.AddSingleton<MediaEngine.Api.Services.Faces.ViewPeopleService>();
        services.AddHostedService<MediaEngine.Api.Services.Faces.FaceScanWorker>();
        services.AddHostedService<ArtworkRenditionRepairStartupService>();
        services.AddHostedService<ArtworkRenditionBackgroundService>();
        services.AddHostedService<RejectedFileCleanupService>();
        services.AddHostedService<ImportUploadSweepHostedService>();
        services.AddSingleton<ViewSourceIndexingOptions>();
        services.AddSingleton<IViewSourceWatcherFactory, FileSystemViewSourceWatcherFactory>();
        services.AddSingleton<ViewSourceIndexingHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<ViewSourceIndexingHostedService>());
        services.AddHostedService<ViewMissingFileHostedService>();
        services.AddHostedService<ViewTrashRecoveryHostedService>();
        services.AddSingleton<ViewIntakeHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<ViewIntakeHostedService>());
        services.AddHostedService<ViewDuplicatesHostedService>();
        services.AddHostedService<ViewTidyHostedService>();
        services.AddHostedService<RetagSweepWorker>();
        services.AddSingleton<ArtworkWritebackService>();
        services.AddHostedService<ArtworkWritebackWorker>();
        services.AddHostedService<MissingUniverseSweepService>();
        services.AddSingleton<MediaEngine.Application.Libraries.RecycleBinKeptProgress>();
        services.AddSingleton<MediaEngine.Application.Libraries.RecycleBinRetentionHostedService>();
        services.AddHostedService(sp => sp.GetRequiredService<MediaEngine.Application.Libraries.RecycleBinRetentionHostedService>());
        services.AddSingleton<MediaEngine.Application.Libraries.HeldSubtitleExporter>();
        services.AddSingleton<MediaEngine.Application.Libraries.FolderFirstCheckService>();
        services.AddHostedService<MediaEngine.Application.Libraries.FolderFirstCheckHostedService>();
        services.AddSingleton<MediaEngine.Api.Services.Unmatched.UnmatchedRetryWake>();
        services.AddSingleton<MediaEngine.Api.Services.Unmatched.UnmatchedAssetService>();
        services.AddSingleton<MediaEngine.Api.Services.Unmatched.UnmatchedCountService>();
        services.AddSingleton<MediaEngine.Api.Services.Unmatched.ItemLookupStateService>();
        services.AddHostedService<MediaEngine.Api.Services.Unmatched.UnmatchedRetryHostedService>();
        services.AddSingleton<SubtitleIndexer>();
        services.AddHostedService<SubtitleIndexHostedService>();

        // Recovery must finish before any identity worker can lease jobs.
        services.AddHostedService<HydrationStartupSweepService>();
        services.AddHostedService(sp => sp.GetRequiredService<InitialSweepCommandService>());
        services.AddHostedService(sp => sp.GetRequiredService<LibraryReconciliationService>());
        services.AddHostedService<StorageMaintenanceHostedService>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IItemExtraFactsReader, MediaEngine.Api.Services.Extras.ItemExtraFactsReader>();
        services.AddHostedService<MediaEngine.Api.Services.Extras.ItemExtrasSyncHostedService>();

        services.AddHostedService<ModelAutoDownloadService>();
        services.AddHostedService(sp => sp.GetRequiredService<UniverseEnrichmentService>());
        services.AddHostedService<EnrichmentRefreshScheduleWorker>();
        services.AddHostedService<PeopleEnrichmentHostedService>();
        services.AddHostedService<RetailMatchHostedService>();
        services.AddHostedService<WikidataBridgeHostedService>();
        services.AddHostedService<QuickHydrationHostedService>();
        services.AddSingleton<IIdentityBypassLibraries, ConfiguredIdentityBypassLibraries>();
        services.AddSingleton<MediaEngine.Domain.Contracts.IActivityRunRecorder, ActivityRunRecorder>();
        services.AddHostedService<ActivityRunSweeper>();
        services.AddHostedService<WorkReadinessService>();
        services.AddHostedService<MusicBrainzEnrichmentHostedService>();
        services.AddHostedService<MusicAlbumManifestHostedService>();
        services.AddHostedService<HardwareBenchmarkBackgroundService>();
        services.AddHostedService(sp => sp.GetRequiredService<PluginScheduledSegmentService>());
        services.AddHostedService(sp => sp.GetRequiredService<PluginJobScheduler>());
        services.AddHostedService(sp => sp.GetRequiredService<PluginEventDispatcher>());
        services.AddHostedService(sp => sp.GetRequiredService<PluginBackgroundHost>());
        services.AddHostedService(sp => sp.GetRequiredService<MediaEngine.Api.Services.Plugins.Service.PluginServiceHost>());
        return services;
    }
}
