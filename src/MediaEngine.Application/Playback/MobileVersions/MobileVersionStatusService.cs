using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>Why a Mobile versions action was refused.</summary>
public enum MobileVersionFailure
{
    /// <summary>The film (or its version) does not exist.</summary>
    NotFound,

    /// <summary>The request holds something the settings do not accept.</summary>
    Invalid,

    /// <summary>The request is fine but cannot be done now (for example the film's folder is read-only).</summary>
    Conflict,
}

/// <summary>The answer of a Mobile versions action: a value, or a plain-English reason it was refused.</summary>
public sealed record MobileVersionResult<T>(T? Value, MobileVersionFailure? Failure, string? Message)
{
    public bool IsSuccess => Failure is null;

    public static MobileVersionResult<T> Ok(T value) => new(value, null, null);

    public static MobileVersionResult<T> Fail(MobileVersionFailure failure, string message) => new(default, failure, message);
}

/// <summary>
/// What the Engine connection points of Mobile versions do (spec mobile-versions-of-films sections 6, 6b, 6c): the settings, the status
/// Settings and the status row show, pause and resume, and a film's versions. Actions only record intent in <c>media_versions</c>; making and
/// removing the files is done by the conversion work wired in a later packet.
/// </summary>
public sealed class MobileVersionStatusService(
    IMobileVersionSettingsStore settingsStore,
    MediaVersionRepository versions,
    ConversionSpeedMeasurementRepository measurements,
    IMobileVersionMeasurementRunner measurementRunner,
    IConfigurationLoader configuration,
    ILibraryFolderResolver folders,
    TimeProvider clock)
{
    private const long BytesPerGb = 1024L * 1024L * 1024L;
    private const int MaxPauseHours = 168;
    private const string ReadOnlyFolderReason = "folder is read-only";
    private const string WriteBackOffReason = "file write-back is off";

    // ── Settings ────────────────────────────────────────────────────────────────────────────────

    public async Task<MobileVersionSettingsDto> GetSettingsAsync(CancellationToken ct) =>
        MobileVersionSettingsMapper.ToDto(await settingsStore.LoadAsync(ct).ConfigureAwait(false));

    /// <summary>
    /// Saves the settings. A pause has its own actions, so a save never changes one that is in force, even when the page still holds an older copy.
    /// </summary>
    public async Task<MobileVersionResult<MobileVersionSettingsDto>> SaveSettingsAsync(MobileVersionSettingsDto request, CancellationToken ct)
    {
        var requested = MobileVersionSettingsMapper.ToSettings(request, out var problems);
        if (problems.Count > 0)
        {
            return MobileVersionResult<MobileVersionSettingsDto>.Fail(MobileVersionFailure.Invalid, string.Join(" ", problems));
        }

        var current = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var toSave = requested with { PausedUntil = current.PausedUntil };
        await settingsStore.SaveAsync(toSave, ct).ConfigureAwait(false);
        return MobileVersionResult<MobileVersionSettingsDto>.Ok(MobileVersionSettingsMapper.ToDto(toSave));
    }

    public async Task<MobileVersionResult<MobileVersionStatusDto>> PauseAsync(MobileVersionPauseRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset until;
        if (request.UntilResumed)
        {
            until = MobileVersionSettings.PausedUntilResumed;
        }
        else if (request.Hours is >= 1 and <= MaxPauseHours)
        {
            until = clock.GetUtcNow().AddHours(request.Hours.Value);
        }
        else
        {
            return MobileVersionResult<MobileVersionStatusDto>.Fail(
                MobileVersionFailure.Invalid, $"Pause for 1 to {MaxPauseHours} hours, or until you resume.");
        }

        var current = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        await settingsStore.SaveAsync(current with { PausedUntil = until }, ct).ConfigureAwait(false);
        return MobileVersionResult<MobileVersionStatusDto>.Ok(await GetStatusAsync(ct).ConfigureAwait(false));
    }

    public async Task<MobileVersionStatusDto> ResumeAsync(CancellationToken ct)
    {
        var current = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        if (current.PausedUntil is not null)
        {
            await settingsStore.SaveAsync(current with { PausedUntil = null }, ct).ConfigureAwait(false);
        }
        return await GetStatusAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Asks for a new speed measurement ("Measure again") and returns the status as it stands; the measurement itself runs elsewhere.</summary>
    public async Task<MobileVersionStatusDto> RequestMeasurementAsync(CancellationToken ct)
    {
        await measurementRunner.RequestMeasurementAsync(ct).ConfigureAwait(false);
        return await GetStatusAsync(ct).ConfigureAwait(false);
    }

    // ── Status ──────────────────────────────────────────────────────────────────────────────────

    public async Task<MobileVersionStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var summary = await versions.GetSummaryAsync(ct).ConfigureAwait(false);
        var stored = await measurements.ListAsync(ct).ConfigureAwait(false);
        var pending = await versions.GetPendingDurationsAsync(ct).ConfigureAwait(false);

        // Newest first: the first row of a quality is its latest measurement.
        var latest = stored
            .GroupBy(row => row.Quality, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(row => row.Quality == MediaVersionLabels.Mobile ? 0 : 1)
            .ToList();
        var mobileSpeed = latest.FirstOrDefault(row => row.Quality == MediaVersionLabels.Mobile);
        var measured = MeasurementGate.CanStartAutomatic(ToMeasurement(mobileSpeed));

        var now = clock.GetUtcNow();
        var localNow = clock.GetLocalNow();
        var isPaused = settings.IsPausedAt(now);
        var waiting = summary.Sum(row => row.Waiting);
        var usedBytes = summary.Sum(row => row.ReadyBytes);
        var limitBytes = Math.Max(1, configuration.LoadTranscoding().ShadowStorageLimitGb) * BytesPerGb;

        var (state, text) = DescribeState(settings, measured, waiting, isPaused, localNow);
        return new MobileVersionStatusDto
        {
            State = state,
            StateText = text,
            DoneCount = summary.Where(row => row.Label == MediaVersionLabels.Mobile).Sum(row => row.Done),
            WaitingCount = waiting,
            FailedCount = summary.Sum(row => row.Failed),
            EstimateMinutes = EstimateMinutes(pending, latest, settings.BackgroundSlotShare),
            StorageUsedBytes = usedBytes,
            StorageLimitBytes = limitBytes,
            PausedUntil = isPaused && !settings.IsPausedUntilResumed ? settings.PausedUntil : null,
            PausedUntilResumed = isPaused && settings.IsPausedUntilResumed,
            Measurements = [.. latest.Select(row => new MobileVersionMeasurementDto
            {
                Quality = row.Quality,
                Encoder = row.Encoder,
                TimesRealTime = row.TimesRealTime,
                MeasuredAt = row.MeasuredAt,
            })],
            Libraries = ListLibraries(),
            CleanupWarning = await PlanCleanupWarningAsync(settings, usedBytes, limitBytes, now, ct).ConfigureAwait(false),
        };
    }

    // The schedule words need to know whether someone is watching or the library is being scanned; this packet has no such feed, so they are
    // reported as "no" and the conversion work refines the sentence once it runs.
    private static (string State, string Text) DescribeState(
        MobileVersionSettings settings, bool measured, int waiting, bool isPaused, DateTimeOffset localNow)
    {
        if (isPaused)
        {
            return ("paused", ConversionSchedule.StateText(localNow, settings, isSomeonePlaying: false, isIngesting: false, isPaused: true));
        }
        if (!settings.Enabled)
        {
            return ("off", "Off");
        }
        if (!measured)
        {
            return ("not_measured", "Waiting for the first speed measurement of this computer");
        }
        if (waiting == 0)
        {
            return ("up_to_date", "Up to date");
        }

        var text = ConversionSchedule.StateText(localNow, settings, isSomeonePlaying: false, isIngesting: false, isPaused: false);
        var running = ConversionSchedule.CanStartBackground(localNow, settings, isSomeonePlaying: false, isIngesting: false, isPaused: false);
        return (running ? "running" : "waiting", text);
    }

    // The machine converts about "speed" minutes of film per minute in all; background work may use the share setting of that.
    private static int? EstimateMinutes(
        IReadOnlyList<MediaVersionPendingDuration> pending,
        IReadOnlyList<ConversionSpeedMeasurementRow> latest,
        double share)
    {
        double total = 0;
        var any = false;
        foreach (var label in pending)
        {
            var speed = latest.FirstOrDefault(row => row.Quality == label.Label);
            if (speed is null || label.FilmsWithKnownLength == 0 || !ToMeasurement(speed)!.IsUsable || share <= 0)
            {
                continue;
            }
            var minutes = ConversionSchedule.EstimateMinutes(TimeSpan.FromSeconds(label.TotalSeconds), speed.TimesRealTime * Math.Min(share, 1.0));
            if (minutes is { } value)
            {
                total += value;
                any = true;
            }
        }
        return any ? (int)Math.Ceiling(total) : null;
    }

    private static ConversionSpeedMeasurement? ToMeasurement(ConversionSpeedMeasurementRow? row) =>
        row is null
            ? null
            : new ConversionSpeedMeasurement(
                row.Encoder,
                row.Quality == MediaVersionLabels.High ? VersionLabel.High : VersionLabel.Mobile,
                row.TimesRealTime,
                row.MeasuredAt,
                row.HardwareFingerprint);

    private List<MobileVersionLibraryDto> ListLibraries()
    {
        var writeBackOn = (configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback") ?? new WriteBackConfiguration()).Enabled;
        var result = new List<MobileVersionLibraryDto>();
        foreach (var library in configuration.LoadLibraries().Libraries.Where(library => !library.IsVault && HoldsFilms(library)))
        {
            var managed = library.CataloguedSources.Any(source => source.AllowsFileMutation);
            result.Add(new MobileVersionLibraryDto
            {
                LibraryId = library.Id,
                Name = library.Name,
                Enabled = managed && writeBackOn,
                Reason = !managed ? ReadOnlyFolderReason : !writeBackOn ? WriteBackOffReason : null,
            });
        }
        return result;
    }

    private static bool HoldsFilms(LibraryFolderConfig library) =>
        string.Equals(library.Category, "Movies", StringComparison.OrdinalIgnoreCase)
        || library.MediaTypes.Contains("Movies", StringComparer.OrdinalIgnoreCase);

    private async Task<MobileVersionCleanupWarningDto?> PlanCleanupWarningAsync(
        MobileVersionSettings settings, long usedBytes, long limitBytes, DateTimeOffset now, CancellationToken ct)
    {
        var extras = await versions.ListReadyExtrasAsync(ct).ConfigureAwait(false);
        if (extras.Count == 0)
        {
            return null;
        }

        // A device list does not know about these copies yet (they are not offline downloads), so none is listed on a device.
        var usage = extras.Select(extra => new ExtraVersionUsage(
            extra.Version.Id.ToString("D"),
            VersionLabel.High,
            extra.Version.SizeBytes,
            extra.Version.CreatedAt,
            extra.Version.LastUsedAt,
            ListedOnConnectedDevice: false,
            Keep: false,
            KeepForGood: extra.Version.KeepForGood,
            WarnedAt: extra.Version.WarnedAt)).ToList();
        var plan = CleanupPlanner.Plan(now, usage, usedBytes, limitBytes, settings.Cleanup);
        if (!plan.WarningActive || plan.Planned.Count == 0)
        {
            return null;
        }

        var byId = extras.ToDictionary(extra => extra.Version.Id.ToString("D"), StringComparer.Ordinal);
        return new MobileVersionCleanupWarningDto
        {
            Count = plan.Planned.Count,
            BytesToFree = plan.BytesToFree,
            StartsAt = plan.Planned.Min(item => item.RemoveAfter),
            PlannedRemovals = [.. plan.Planned.Select(item => new MobileVersionPlannedRemovalDto
            {
                WorkId = byId[item.VersionId].WorkId,
                AssetId = byId[item.VersionId].Version.AssetId,
                Label = MobileVersionWire.LabelHigh,
                SizeBytes = item.SizeBytes,
                LastActivityAt = item.LastActivityAt,
                RemoveAfter = item.RemoveAfter,
            })],
        };
    }

    // ── A film's versions ───────────────────────────────────────────────────────────────────────

    public async Task<MobileVersionResult<FilmVersionsDto>> GetFilmVersionsAsync(Guid workId, CancellationToken ct)
    {
        var file = await versions.FindFilmFileAsync(workId, ct).ConfigureAwait(false);
        return file is null ? FilmNotFound() : MobileVersionResult<FilmVersionsDto>.Ok(await BuildFilmAsync(workId, file, ct).ConfigureAwait(false));
    }

    /// <summary>"Make now": puts the film's version at the front of the queue (a version that is already ready or being made is left alone).</summary>
    public async Task<MobileVersionResult<FilmVersionsDto>> MakeNowAsync(Guid workId, MakeMobileVersionNowRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await RequestVersionAsync(workId, request.Label, requireNew: false, ct).ConfigureAwait(false);
    }

    /// <summary>Adds an extra version (High) for one film, made on demand.</summary>
    public async Task<MobileVersionResult<FilmVersionsDto>> AddVersionAsync(Guid workId, AddFilmVersionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await RequestVersionAsync(workId, request.Label, requireNew: true, ct).ConfigureAwait(false);
    }

    /// <summary>Removes one version; rules do not make it again (only Make again does).</summary>
    public async Task<MobileVersionResult<FilmVersionsDto>> RemoveAsync(Guid workId, RemoveFilmVersionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryLabel(request.Label, out var label))
        {
            return InvalidLabel();
        }
        var file = await versions.FindFilmFileAsync(workId, ct).ConfigureAwait(false);
        if (file is null)
        {
            return FilmNotFound();
        }
        var existing = await versions.GetAsync(file.AssetId, label, ct).ConfigureAwait(false);
        if (existing is null || existing.State == MediaVersionStates.Removed)
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.NotFound, "That version does not exist.");
        }

        await versions.SetRemovedAsync(file.AssetId, label, onPurpose: true, ct).ConfigureAwait(false);
        return MobileVersionResult<FilmVersionsDto>.Ok(await BuildFilmAsync(workId, file, ct).ConfigureAwait(false));
    }

    /// <summary>Keep for good (or stop keeping) one version, so clean-up never removes it.</summary>
    public async Task<MobileVersionResult<FilmVersionsDto>> KeepAsync(Guid workId, KeepFilmVersionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryLabel(request.Label, out var label))
        {
            return InvalidLabel();
        }
        var file = await versions.FindFilmFileAsync(workId, ct).ConfigureAwait(false);
        if (file is null)
        {
            return FilmNotFound();
        }
        if (!await versions.SetKeepForGoodAsync(file.AssetId, label, request.Keep, ct).ConfigureAwait(false))
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.NotFound, "That version does not exist.");
        }
        return MobileVersionResult<FilmVersionsDto>.Ok(await BuildFilmAsync(workId, file, ct).ConfigureAwait(false));
    }

    private async Task<MobileVersionResult<FilmVersionsDto>> RequestVersionAsync(Guid workId, string? requestedLabel, bool requireNew, CancellationToken ct)
    {
        if (!TryLabel(string.IsNullOrWhiteSpace(requestedLabel) ? MobileVersionWire.LabelMobile : requestedLabel, out var label))
        {
            return InvalidLabel();
        }
        var file = await versions.FindFilmFileAsync(workId, ct).ConfigureAwait(false);
        if (file is null)
        {
            return FilmNotFound();
        }
        if (UnavailableReason(file.FilePath) is { } reason)
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.Conflict, $"Not available: {reason}.");
        }

        var now = clock.GetUtcNow();
        var existing = await versions.GetAsync(file.AssetId, label, ct).ConfigureAwait(false);
        var startOver = existing is null || existing.State is MediaVersionStates.Failed or MediaVersionStates.Removed;
        if (requireNew && !startOver)
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.Conflict, "This film already has that version.");
        }

        // Ready and in-progress versions stay as they are; waiting ones only move to the front; the rest start over ("Make again").
        if (existing is not { State: MediaVersionStates.Ready or MediaVersionStates.Preparing })
        {
            var row = existing is null || startOver
                ? (existing ?? NewRow(file.AssetId, label, now)) with
                {
                    State = MediaVersionStates.Waiting,
                    ProgressPct = 0,
                    LastError = null,
                    RemovedOnPurpose = false,
                    SizeBytes = 0,
                    Path = null,
                    WarnedAt = null,
                    RetryCount = 0,
                    MakeNowAt = now,
                }
                : existing with { MakeNowAt = now };
            await versions.UpsertAsync(row, ct).ConfigureAwait(false);
        }
        return MobileVersionResult<FilmVersionsDto>.Ok(await BuildFilmAsync(workId, file, ct).ConfigureAwait(false));
    }

    private async Task<FilmVersionsDto> BuildFilmAsync(Guid workId, MediaVersionFilmFile file, CancellationToken ct)
    {
        var rows = await versions.ListByAssetAsync(file.AssetId, ct).ConfigureAwait(false);
        return new FilmVersionsDto
        {
            WorkId = workId,
            AssetId = file.AssetId,
            ReadOnlyReason = UnavailableReason(file.FilePath),
            Versions = [.. rows.Select(row => new FilmVersionDto
            {
                Id = row.Id,
                Label = row.Label,
                State = row.State,
                SizeBytes = row.SizeBytes,
                ProgressPct = row.ProgressPct,
                Picture = row.PictureSummary,
                Audio = row.AudioSummary,
                Subtitles = row.SubtitleSummary,
                AudioLanguage = row.AudioLanguage,
                LastUsedAt = row.LastUsedAt,
                KeepForGood = row.KeepForGood,
                RemovedOnPurpose = row.RemovedOnPurpose,
                LastError = row.LastError,
            })],
        };
    }

    /// <summary>Why no version is made for a film at this path, or null when they are (managed folder and file write-back on).</summary>
    private string? UnavailableReason(string filePath)
    {
        var source = folders.ResolveSourceForPath(filePath)?.Source;
        if (source is null || !source.AllowsFileMutation)
        {
            return ReadOnlyFolderReason;
        }
        var writeBack = configuration.LoadConfig<WriteBackConfiguration>(string.Empty, "writeback") ?? new WriteBackConfiguration();
        return writeBack.Enabled ? null : WriteBackOffReason;
    }

    private static MediaVersionRow NewRow(Guid assetId, string label, DateTimeOffset now) => new(
        Guid.NewGuid(), assetId, label, MediaVersionStates.Waiting, null, 0, 0, null, null, null, null, now, null, null, false, false, null, null, 0);

    private static bool TryLabel(string? text, out string label)
    {
        var trimmed = text?.Trim().ToLowerInvariant();
        label = trimmed ?? string.Empty;
        return trimmed is MediaVersionLabels.Mobile or MediaVersionLabels.High;
    }

    private static MobileVersionResult<FilmVersionsDto> InvalidLabel() =>
        MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.Invalid, "The version must be \"mobile\" or \"high\".");

    private static MobileVersionResult<FilmVersionsDto> FilmNotFound() =>
        MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.NotFound, "That film was not found.");
}
