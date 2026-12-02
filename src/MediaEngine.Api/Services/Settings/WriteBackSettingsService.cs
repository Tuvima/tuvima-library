using MediaEngine.Api.Services.FileWrites;
using MediaEngine.Contracts.Artwork;
using MediaEngine.Contracts.WriteBack;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage;

namespace MediaEngine.Api.Services.Settings;

/// <summary>
/// Write-back settings (Settings > Storage): whether artwork is written into files, how often waiting file writes are worked through, Write
/// now, and the files that could not be written. The counts and the failed list leave out files in libraries the caller may not know about,
/// so each action takes the caller's hidden libraries as a lazy question, asked in the same place it always was.
/// </summary>
internal sealed class WriteBackSettingsService(
    IConfigurationLoader configLoader,
    FileWriteScheduler scheduler,
    MediaFileWriteIntentRepository intents)
{
    public ArtworkWritebackSettingsDto GetArtwork()
    {
        var settings = configLoader.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")
            ?? new WriteBackConfiguration();
        return new ArtworkWritebackSettingsDto(settings.Enabled, settings.ArtworkEnabled);
    }

    public ArtworkWritebackSettingsDto SaveArtwork(UpdateArtworkWritebackSettingsDto request)
    {
        var settings = configLoader.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")
            ?? new WriteBackConfiguration();
        settings.ArtworkEnabled = request.ArtworkEnabled;
        configLoader.SaveConfig(string.Empty, "writeback", settings);
        return new ArtworkWritebackSettingsDto(settings.Enabled, settings.ArtworkEnabled);
    }

    public async Task<FileWriteScheduleDto> GetScheduleAsync(Func<Task<IReadOnlySet<string>>> hiddenLibraries, CancellationToken ct) =>
        await scheduler.GetScheduleAsync(await hiddenLibraries(), ct);

    public async Task<SettingsOutcome<FileWriteScheduleDto>> SaveScheduleAsync(
        UpdateFileWriteScheduleDto request, Func<Task<IReadOnlySet<string>>> hiddenLibraries, CancellationToken ct)
    {
        if (!WriteBackConfiguration.IsValidRunInterval(request.IntervalMinutes))
        {
            return SettingsOutcome.BadRequest(
                $"The time between runs must be between {WriteBackConfiguration.MinRunIntervalMinutes} and {WriteBackConfiguration.MaxRunIntervalMinutes} minutes.");
        }

        var settings = configLoader.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback")
            ?? new WriteBackConfiguration();
        settings.RunIntervalMinutes = request.IntervalMinutes;
        configLoader.SaveConfig(string.Empty, "writeback", settings);
        return await scheduler.GetScheduleAsync(await hiddenLibraries(), ct);
    }

    public async Task<SettingsOutcome<FileWriteScheduleDto>> StartRunAsync(Func<Task<IReadOnlySet<string>>> hiddenLibraries, CancellationToken ct) =>
        await StartRunAsync(scheduler, configLoader, ct, await hiddenLibraries());

    /// <summary>
    /// Write now. With write-back off no tags are written, so asking for a run is refused with a plain message, unless a file is
    /// waiting to be filed: filing does not depend on the tag-writing switch, so the run files it and writes nothing.
    /// </summary>
    internal static async Task<SettingsOutcome<FileWriteScheduleDto>> StartRunAsync(
        FileWriteScheduler scheduler, IConfigurationLoader configLoader, CancellationToken ct,
        IReadOnlySet<string>? hiddenLibraryIds = null)
    {
        var settings = configLoader.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback") ?? new WriteBackConfiguration();
        if (!settings.Enabled && !await scheduler.HasFilingWaitingAsync(ct))
        {
            return SettingsOutcome.Conflict("Write-back is turned off, so nothing can be written now. Turn it on first.");
        }

        return scheduler.RequestRun()
            ? await scheduler.GetScheduleAsync(hiddenLibraryIds, ct)
            : SettingsOutcome.Conflict("A write run is already going.");
    }

    public async Task<IReadOnlyList<FailedFileWriteDto>> GetFailedAsync(Func<Task<IReadOnlySet<string>>> hiddenLibraries, CancellationToken ct)
    {
        var hidden = await hiddenLibraries();
        return (await intents.GetFailedAsync(hiddenLibraryIds: hidden, ct: ct)).Select(row => new FailedFileWriteDto
        {
            TargetKind = row.TargetKind,
            AssetId = row.AssetId,
            LocalItemId = row.LocalItemId,
            Title = row.Title,
            Path = row.Path,
            Reason = row.Reason,
            Attempts = row.Attempts,
            UpdatedAt = DateTimeOffset.Parse(row.UpdatedAt, System.Globalization.CultureInfo.InvariantCulture),
        }).ToList();
    }
}
