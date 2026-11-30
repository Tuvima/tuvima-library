using MediaEngine.Domain;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Providers.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using EntityAsset = MediaEngine.Domain.Entities.EntityAsset;

namespace MediaEngine.Providers.Tests;

/// <summary>
/// The nightly enrichment catch-up is what is left of the old deferred enrichment worker (engine-and-dashboard-health-pass WP10):
/// once a night, inside its schedule window, it gives TV episodes with a missed picture pass another go, under a run record.
/// </summary>
public sealed class NightlyEnrichmentSweepServiceTests
{
    private static readonly DateTime TwoOClock = new(2026, 11, 30, 2, 3, 0);

    [Fact]
    public void Service_RunsAsAHostedBackgroundWorker()
    {
        Assert.True(typeof(IHostedService).IsAssignableFrom(typeof(NightlyEnrichmentSweepService)));
    }

    [Fact]
    public async Task Sweep_AtTheScheduledTime_GivesEveryMissedEpisodeStillAnotherPictureGo_UnderTheNightlyRunRecord()
    {
        var episodes = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var assets = new MissingStillsAssets(episodes);
        var images = new RecordingImages();
        var recorder = new RecordingRecorder();
        var service = NewService(assets, images, recorder);

        var ran = await service.RunSweepIfDueAsync(TwoOClock, CancellationToken.None);

        Assert.True(ran);
        Assert.Equal(["pass2_nightly_sweep"], recorder.TaskKeys);
        Assert.Equal(episodes, images.EpisodeStillAssetIds);
    }

    [Fact]
    public async Task Sweep_WithNoRunRecorder_StillGivesMissedEpisodeStillsAnotherPictureGo()
    {
        var episode = Guid.NewGuid();
        var images = new RecordingImages();
        var service = NewService(new MissingStillsAssets([episode]), images, recorder: null);

        var ran = await service.RunSweepIfDueAsync(TwoOClock, CancellationToken.None);

        Assert.True(ran);
        Assert.Equal([episode], images.EpisodeStillAssetIds);
    }

    [Fact]
    public async Task Sweep_OutsideTheScheduledWindow_DoesNothing()
    {
        var images = new RecordingImages();
        var recorder = new RecordingRecorder();
        var service = NewService(new MissingStillsAssets([Guid.NewGuid()]), images, recorder);

        Assert.False(await service.RunSweepIfDueAsync(new DateTime(2026, 11, 30, 3, 3, 0), CancellationToken.None));
        Assert.False(await service.RunSweepIfDueAsync(new DateTime(2026, 11, 30, 2, 20, 0), CancellationToken.None));

        Assert.Empty(recorder.TaskKeys);
        Assert.Empty(images.EpisodeStillAssetIds);
    }

    [Fact]
    public async Task Sweep_AlreadyRunThisHour_DoesNotRunAgain()
    {
        var images = new RecordingImages();
        var recorder = new RecordingRecorder();
        var service = NewService(new MissingStillsAssets([Guid.NewGuid()]), images, recorder);

        Assert.True(await service.RunSweepIfDueAsync(TwoOClock, CancellationToken.None));
        Assert.False(await service.RunSweepIfDueAsync(TwoOClock.AddMinutes(4), CancellationToken.None));

        Assert.Single(recorder.TaskKeys);
        Assert.Single(images.EpisodeStillAssetIds);
    }

    [Fact]
    public async Task Sweep_FollowsTheScheduleInMaintenanceSettings()
    {
        var maintenance = new MaintenanceSettings();
        maintenance.Schedules["pass2_nightly_sweep"] = "30 4 * * *";
        var service = NewService(new MissingStillsAssets([]), new RecordingImages(), new RecordingRecorder(), maintenance);

        Assert.False(await service.RunSweepIfDueAsync(TwoOClock, CancellationToken.None));
        Assert.True(await service.RunSweepIfDueAsync(new DateTime(2026, 11, 30, 4, 35, 0), CancellationToken.None));
    }

    [Fact]
    public async Task Sweep_WhenOneEpisodeFails_LogsItAndTheRunStillCompletes()
    {
        var images = new RecordingImages { Throw = new InvalidOperationException("provider unavailable") };
        var service = NewService(new MissingStillsAssets([Guid.NewGuid()]), images, new RecordingRecorder());

        var ran = await service.RunSweepIfDueAsync(TwoOClock, CancellationToken.None);

        Assert.True(ran);
    }

    private static NightlyEnrichmentSweepService NewService(
        IEntityAssetRepository assets,
        IImageEnrichmentService images,
        IRecurringTaskRecorder? recorder,
        MaintenanceSettings? maintenance = null)
        => new(
            new SettingsLoader(maintenance ?? new MaintenanceSettings()),
            NullLogger<NightlyEnrichmentSweepService>.Instance,
            recorder,
            assets,
            images);

    private sealed class RecordingRecorder : IRecurringTaskRecorder
    {
        public List<string> TaskKeys { get; } = [];

        public async Task RecordAsync(string taskKey, Func<CancellationToken, Task<int?>> run, CancellationToken ct)
        {
            TaskKeys.Add(taskKey);
            await run(ct);
        }
    }

    private sealed class RecordingImages : IImageEnrichmentService
    {
        public List<Guid> EpisodeStillAssetIds { get; } = [];

        public Exception? Throw { get; init; }

        public Task EnrichEpisodeStillsAsync(Guid assetId, CancellationToken ct = default)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            EpisodeStillAssetIds.Add(assetId);
            return Task.CompletedTask;
        }

        public Task<ImageEnrichmentResult> EnrichWorkImagesAsync(Guid assetId, string? workQid, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class MissingStillsAssets(IReadOnlyList<Guid> missing) : IEntityAssetRepository
    {
        public Task<IReadOnlyList<Guid>> GetTvEpisodeAssetsMissingProviderStillAsync(int limit, CancellationToken ct = default)
            => Task.FromResult(missing);

        public Task<IReadOnlyList<EntityAsset>> GetByEntityAsync(string entityId, string? assetType = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<EntityAsset>> GetByEntitiesAsync(IReadOnlyCollection<string> entityIds, string? assetType = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EntityAsset?> FindByIdAsync(Guid assetId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpsertAsync(EntityAsset asset, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetPreferredAsync(Guid assetId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetUserChoiceAsync(Guid assetId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> DeleteVariantAsync(Guid assetId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteByEntityAsync(string entityId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(Guid assetId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<EntityAsset?> GetPreferredAsync(string entityId, string assetType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<EntityAsset>> GetPreferredByEntitiesAsync(IReadOnlyCollection<string> entityIds, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<EntityAsset>> GetPreferredArtworkAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateRenditionPathsAsync(Guid assetId, string? originalPath, string? tinyPath, string? smallPath, string? mediumPath, string? largePath, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>A configuration loader that only answers for maintenance settings; the sweep reads nothing else on this path.</summary>
    private sealed class SettingsLoader(MaintenanceSettings maintenance) : IConfigurationLoader
    {
        public event EventHandler<ConfigurationFileChangedEventArgs>? ConfigurationChanged { add { } remove { } }

        public string ConfigDirectoryPath => string.Empty;
        public CoreConfiguration LoadCore() => new();
        public void SaveCore(CoreConfiguration config) { }
        public ScoringSettings LoadScoring() => new();
        public void SaveScoring(ScoringSettings settings) { }
        public MaintenanceSettings LoadMaintenance() => maintenance;
        public void SaveMaintenance(MaintenanceSettings settings) { }
        public HydrationSettings LoadHydration() => new();
        public void SaveHydration(HydrationSettings settings) { }
        public PipelineConfiguration LoadPipelines() => new();
        public void SavePipelines(PipelineConfiguration config) { }
        public DisambiguationSettings LoadDisambiguation() => new();
        public void SaveDisambiguation(DisambiguationSettings settings) { }
        public MediaTypeConfiguration LoadMediaTypes() => new();
        public void SaveMediaTypes(MediaTypeConfiguration config) { }
        public TranscodingSettings LoadTranscoding() => new();
        public void SaveTranscoding(TranscodingSettings settings) { }
        public FieldPriorityConfiguration LoadFieldPriorities() => new();
        public void SaveFieldPriorities(FieldPriorityConfiguration config) { }
        public LibrariesConfiguration LoadLibraries() => new();
        public ProviderConfiguration? LoadProvider(string name) => null;
        public void DeleteProvider(string name) { }
        public void SaveProvider(ProviderConfiguration config) { }
        public IReadOnlyList<ProviderConfiguration> LoadAllProviders() => [];
        public T? LoadConfig<T>(string subdirectory, string name) where T : class => null;
        public void SaveConfig<T>(string subdirectory, string name, T config) where T : class { }
        public T? LoadAi<T>() where T : class => default;
        public void SaveAi<T>(T settings) where T : class { }
        public PaletteConfiguration LoadPalette() => new();
        public void SavePalette(PaletteConfiguration palette) { }
    }
}
