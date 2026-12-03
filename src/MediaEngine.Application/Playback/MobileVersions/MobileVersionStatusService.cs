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
/// Settings and the status row show, pause and resume, and a film's versions. Making a copy is the conversion work's job; Remove (and Cancel, where a
/// copy file exists) also deletes the copy and its subtitle files, through <see cref="MobileVersionFileRemover"/> and its guards.
/// </summary>
public sealed class MobileVersionStatusService(
    IMobileVersionSettingsStore settingsStore,
    MediaVersionRepository versions,
    IMeasurementReadiness readiness,
    IMobileVersionMeasurementRunner measurementRunner,
    IConfigurationLoader configuration,
    ILibraryFolderResolver folders,
    TimeProvider clock,
    IMobileVersionActivity activity,
    IKnownDevicePlayback knownDevices,
    HighVersionRuleMatcher highRules,
    IMobileVersionJobControl jobs,
    MobileVersionCleanupReader cleanupReader)
{
    private const int MaxPauseHours = 168;
    private const string ReadOnlyFolderReason = MobileVersionFolderPolicy.ReadOnlyFolderReason;
    private const string WriteBackOffReason = MobileVersionFolderPolicy.WriteBackOffReason;

    private readonly MobileVersionFolderPolicy _folderPolicy = new(folders, configuration);
    private readonly MobileVersionFileRemover _fileRemover = new(new MobileVersionFolderPolicy(folders, configuration));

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
        if (!toSave.Enabled)
        {
            // Switching Mobile versions off ends a "Run now" that is still going.
            activity.SetRunNow(false);
        }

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
        activity.SetRunNow(false);
        return MobileVersionResult<MobileVersionStatusDto>.Ok(await GetStatusAsync(ct).ConfigureAwait(false));
    }

    /// <summary>
    /// "Run now": waiting automatic work starts outside the active hours and the idle rule, never through a pause, until it is done or a pause is set.
    /// Refused while paused or while Mobile versions is off.
    /// </summary>
    public async Task<MobileVersionResult<MobileVersionStatusDto>> RunNowAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        if (settings.IsPausedAt(clock.GetUtcNow()))
        {
            return MobileVersionResult<MobileVersionStatusDto>.Fail(MobileVersionFailure.Conflict, "Conversions are paused. Resume them first.");
        }
        if (!settings.Enabled)
        {
            return MobileVersionResult<MobileVersionStatusDto>.Fail(MobileVersionFailure.Conflict, "Mobile versions is off. Switch it on first.");
        }

        activity.SetRunNow(true);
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
        var pending = await versions.GetPendingDurationsAsync(ct).ConfigureAwait(false);

        // Only measurements of this computer as it is now count (same encoder and hardware); Mobile first.
        var snapshot = await readiness.GetAsync(ct).ConfigureAwait(false);
        var latest = new[] { snapshot.Mobile, snapshot.High }.OfType<ConversionSpeedMeasurement>().ToList();
        var measured = snapshot.CanStartAutomatic;

        var now = clock.GetUtcNow();
        var localNow = clock.GetLocalNow();
        var isPaused = settings.IsPausedAt(now);
        var waiting = summary.Sum(row => row.Waiting);
        var cleanup = await cleanupReader.ReadAsync(settings, now, ct).ConfigureAwait(false);

        var (state, text) = DescribeState(
            settings, snapshot.IsMeasuring, measured, waiting, isPaused, localNow,
            activity.IsSomeonePlaying, activity.IsIngesting);
        var runNow = activity.RunNowActive && !isPaused && settings.Enabled && measured && waiting > 0 && !snapshot.IsMeasuring;
        if (runNow)
        {
            (state, text) = ("running", "Running now");
        }

        return new MobileVersionStatusDto
        {
            State = state,
            StateText = text,
            DoneCount = summary.Where(row => row.Label == MediaVersionLabels.Mobile).Sum(row => row.Done),
            WaitingCount = waiting,
            FailedCount = summary.Sum(row => row.Failed),
            EstimateMinutes = EstimateMinutes(pending, latest, settings.BackgroundSlotShare),
            StorageUsedBytes = cleanup.UsedBytes,
            StorageLimitBytes = cleanup.LimitBytes,
            RunNowActive = runNow,
            PausedUntil = isPaused && !settings.IsPausedUntilResumed ? settings.PausedUntil : null,
            PausedUntilResumed = isPaused && settings.IsPausedUntilResumed,
            Measuring = snapshot.IsMeasuring,
            NeedsMeasuring = snapshot.NeedsMeasuring,
            Measurements = [.. latest.Select(row => new MobileVersionMeasurementDto
            {
                Quality = WireLabel(row.Quality),
                Encoder = row.Encoder,
                TimesRealTime = row.TimesRealTime,
                MeasuredAt = row.MeasuredAt,
                Slots = MeasurementGate.Slots(row, settings.BackgroundSlotShare),
            })],
            Libraries = ListLibraries(),
            CleanupWarning = await BuildCleanupWarningAsync(cleanup, ct).ConfigureAwait(false),
        };
    }

    // The schedule words say whether someone is watching or the library is being scanned, from the live feed of the conversion work.
    private static (string State, string Text) DescribeState(
        MobileVersionSettings settings, bool measuring, bool measured, int waiting, bool isPaused, DateTimeOffset localNow,
        bool isSomeonePlaying, bool isIngesting)
    {
        if (measuring)
        {
            return ("measuring", "Checking this computer");
        }
        if (isPaused)
        {
            return ("paused", ConversionSchedule.StateText(localNow, settings, isSomeonePlaying, isIngesting, isPaused: true));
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

        var text = ConversionSchedule.StateText(localNow, settings, isSomeonePlaying, isIngesting, isPaused: false);
        if (text.StartsWith("Paused:", StringComparison.Ordinal))
        {
            return ("paused", text);
        }

        var running = ConversionSchedule.CanStartBackground(localNow, settings, isSomeonePlaying, isIngesting, isPaused: false);
        return (running ? "running" : "waiting", text);
    }

    // The machine converts about "speed" minutes of film per minute in all; background work may use the share setting of that.
    private static int? EstimateMinutes(
        IReadOnlyList<MediaVersionPendingDuration> pending,
        IReadOnlyList<ConversionSpeedMeasurement> latest,
        double share)
    {
        double total = 0;
        var any = false;
        foreach (var label in pending)
        {
            var speed = latest.FirstOrDefault(row => WireLabel(row.Quality) == label.Label);
            if (speed is null || label.FilmsWithKnownLength == 0 || !speed.IsUsable || share <= 0)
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

    private static string WireLabel(VersionLabel label) => label == VersionLabel.High ? MediaVersionLabels.High : MediaVersionLabels.Mobile;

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

    private async Task<MobileVersionCleanupWarningDto?> BuildCleanupWarningAsync(MobileVersionCleanupView view, CancellationToken ct)
    {
        var plan = view.Plan;
        if (!plan.WarningActive || plan.Planned.Count == 0)
        {
            return null;
        }

        var titles = await versions.GetFilmTitlesAsync(
            [.. plan.Planned.Select(item => view.ExtrasById[item.VersionId].WorkId).Distinct()], ct).ConfigureAwait(false);
        return new MobileVersionCleanupWarningDto
        {
            Count = plan.Planned.Count,
            BytesToFree = plan.BytesToFree,
            StartsAt = plan.Planned.Min(item => item.RemoveAfter),
            PlannedRemovals = [.. plan.Planned.Select(item =>
            {
                var extra = view.ExtrasById[item.VersionId];
                return new MobileVersionPlannedRemovalDto
                {
                    WorkId = extra.WorkId,
                    AssetId = extra.Version.AssetId,
                    Title = titles.GetValueOrDefault(extra.WorkId, string.Empty),
                    Label = MobileVersionWire.LabelHigh,
                    SizeBytes = item.SizeBytes,
                    LastActivityAt = item.LastActivityAt,
                    RemoveAfter = item.RemoveAfter,
                };
            })],
        };
    }

    /// <summary>"Keep all" on the warning: every planned removal counts as used today, so none of them is removed for a whole unused period.</summary>
    public async Task<MobileVersionStatusDto> KeepAllAsync(CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var view = await cleanupReader.ReadAsync(settings, now, ct).ConfigureAwait(false);
        foreach (var planned in view.Plan.Planned)
        {
            await versions.KeepAsync(view.ExtrasById[planned.VersionId].Version.Id, now, ct).ConfigureAwait(false);
        }

        return await GetStatusAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What a High rule would make, before it is saved: the films that match every filter and for which High adds something (in a folder Library manages),
    /// how many of them still need a High made, how much room that takes (about 2.5 GB per hour of running time) and how long it takes at the measured speed.
    /// </summary>
    public async Task<MobileVersionResult<MobileVersionEstimateDto>> EstimateAsync(MobileVersionEstimateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var filters = MobileVersionSettingsMapper.ToFilters(request.Filters, out var problems);
        if (problems.Count > 0)
        {
            return MobileVersionResult<MobileVersionEstimateDto>.Fail(MobileVersionFailure.Invalid, string.Join(" ", problems));
        }
        if (filters.Count == 0)
        {
            return MobileVersionResult<MobileVersionEstimateDto>.Fail(MobileVersionFailure.Invalid, "Add at least one rule to see what it would make.");
        }

        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var films = (await versions.ListFilmFactsAsync(ct).ConfigureAwait(false)).Where(film => _folderPolicy.IsManaged(film.FilePath)).ToList();
        var matching = await highRules.MatchAsync(filters, films, ct).ConfigureAwait(false);
        var devices = await knownDevices.ListAsync(ct).ConfigureAwait(false);

        var matched = films.Where(film => matching.Contains(film.AssetId)).ToList();
        var useful = matched
            .Where(film => HighVersionPolicy.IsUseful(film.HeightPx, HighVersionPolicy.CodecPlaysEverywhere(film.VideoCodec, devices)))
            .ToList();
        var toMake = useful.Where(film => film.HighState is null).ToList();

        var snapshot = await readiness.GetAsync(ct).ConfigureAwait(false);
        int? minutes = null;
        if (snapshot.High is { IsUsable: true } speed && settings.BackgroundSlotShare > 0)
        {
            var seconds = toMake.Sum(film => film.DurationSeconds ?? 0);
            minutes = ConversionSchedule.EstimateMinutes(TimeSpan.FromSeconds(seconds), speed.TimesRealTime * Math.Min(settings.BackgroundSlotShare, 1.0));
        }

        return MobileVersionResult<MobileVersionEstimateDto>.Ok(new MobileVersionEstimateDto
        {
            FilmCount = useful.Count,
            ToMakeCount = toMake.Count,
            SkippedAddsNothingCount = matched.Count - useful.Count,
            TotalSizeBytes = toMake.Sum(film => HighVersionPolicy.EstimateBytes(film.DurationSeconds ?? 0)),
            EstimateMinutes = minutes,
        });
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

        // A copy being made is stopped first, so nothing writes to the file while it is deleted.
        if (existing.State == MediaVersionStates.Preparing)
        {
            jobs.CancelRunning(file.AssetId, label);
        }

        // The files go with it (the copy and its subtitle files), guarded: only the copy Library made beside the film, and never in a Read-only folder.
        var removal = _fileRemover.Remove(file.FilePath, ToVersionLabel(label), existing.Path);
        if (removal.Outcome == MobileVersionFileOutcome.Failed)
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(
                MobileVersionFailure.Conflict, $"The copy could not be deleted ({removal.Reason}). Nothing was changed; try again.");
        }

        await versions.SetRemovedAsync(file.AssetId, label, onPurpose: true, ct).ConfigureAwait(false);
        if (removal.IsGone)
        {
            // The space is free: a removed version no longer holds a path or a size.
            await versions.ClearFileAsync(file.AssetId, label, ct).ConfigureAwait(false);
        }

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

    /// <summary>
    /// Cancel for one film: the copy being made is stopped (its pieces cleared) or the waiting version is taken off the queue, and it is not made again until a
    /// person asks ("Make again"), not even by the automatic queue.
    /// </summary>
    public async Task<MobileVersionResult<FilmVersionsDto>> CancelAsync(Guid workId, CancelFilmVersionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryLabel(string.IsNullOrWhiteSpace(request.Label) ? MobileVersionWire.LabelMobile : request.Label, out var label))
        {
            return InvalidLabel();
        }
        var file = await versions.FindFilmFileAsync(workId, ct).ConfigureAwait(false);
        if (file is null)
        {
            return FilmNotFound();
        }
        var existing = await versions.GetAsync(file.AssetId, label, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.NotFound, "That version does not exist.");
        }
        if (existing.State is not (MediaVersionStates.Waiting or MediaVersionStates.Preparing))
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.Conflict, "Nothing is being made for this film.");
        }

        await versions.SetRemovedAsync(file.AssetId, label, onPurpose: true, ct).ConfigureAwait(false);
        jobs.CancelRunning(file.AssetId, label);

        // Where a copy file or a half-written one exists, it is deleted too (same guard as Remove). A file that cannot be deleted now stays; the
        // version is already off the queue, and the film's next Make again replaces it in one step.
        var removal = _fileRemover.Remove(file.FilePath, ToVersionLabel(label), existing.Path);
        if (removal.IsGone)
        {
            await versions.ClearFileAsync(file.AssetId, label, ct).ConfigureAwait(false);
        }

        return MobileVersionResult<FilmVersionsDto>.Ok(await BuildFilmAsync(workId, file, ct).ConfigureAwait(false));
    }

    /// <summary>The warning's "Keep" for one version: it counts as used today, so clean-up leaves it for the whole unused period again.</summary>
    public async Task<MobileVersionResult<FilmVersionsDto>> KeepForNowAsync(Guid workId, KeepFilmVersionForNowRequest request, CancellationToken ct)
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
        if (existing is null || !await versions.KeepAsync(existing.Id, clock.GetUtcNow(), ct).ConfigureAwait(false))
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

        // High is not made when it would add nothing. A person's "Make again" of a High that already has a row is their own choice and is not second-guessed.
        if (label == MediaVersionLabels.High && (requireNew || existing is null) && await HighAddsNothingAsync(file.AssetId, ct).ConfigureAwait(false))
        {
            return MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.Conflict, HighVersionPolicy.AddsNothingReason);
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

    private async Task<bool> HighAddsNothingAsync(Guid assetId, CancellationToken ct)
    {
        var facts = await versions.GetFilmFactsAsync(assetId, ct).ConfigureAwait(false);
        if (facts is null)
        {
            return false;
        }

        var devices = await knownDevices.ListAsync(ct).ConfigureAwait(false);
        return !HighVersionPolicy.IsUseful(facts.HeightPx, HighVersionPolicy.CodecPlaysEverywhere(facts.VideoCodec, devices));
    }

    private async Task<FilmVersionsDto> BuildFilmAsync(Guid workId, MediaVersionFilmFile file, CancellationToken ct)
    {
        var rows = await versions.ListByAssetAsync(file.AssetId, ct).ConfigureAwait(false);
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var snapshot = await readiness.GetAsync(ct).ConfigureAwait(false);
        var (usedBytes, limitBytes) = await cleanupReader.ReadUsageAsync(ct).ConfigureAwait(false);
        var readOnlyReason = UnavailableReason(file.FilePath);
        var paused = settings.IsPausedAt(clock.GetUtcNow());

        // The Add High row: hidden when High adds nothing, otherwise its size (about 2.5 GB per hour) and the time it takes at the measured speed.
        var facts = await versions.GetFilmFactsAsync(file.AssetId, ct).ConfigureAwait(false);
        var addsNothing = false;
        long? sizeEstimate = null;
        int? timeEstimate = null;
        if (facts is not null)
        {
            var devices = await knownDevices.ListAsync(ct).ConfigureAwait(false);
            addsNothing = !HighVersionPolicy.IsUseful(facts.HeightPx, HighVersionPolicy.CodecPlaysEverywhere(facts.VideoCodec, devices));
            if (!addsNothing && facts.DurationSeconds is > 0)
            {
                sizeEstimate = HighVersionPolicy.EstimateBytes(facts.DurationSeconds.Value);
                var speed = snapshot.High;
                if (speed is { IsUsable: true })
                {
                    timeEstimate = ConversionSchedule.EstimateMinutes(TimeSpan.FromSeconds(facts.DurationSeconds.Value), speed.TimesRealTime);
                }
            }
        }

        return new FilmVersionsDto
        {
            WorkId = workId,
            AssetId = file.AssetId,
            ReadOnlyReason = readOnlyReason,
            HighAddsNothing = addsNothing,
            HighAddsNothingReason = addsNothing ? HighVersionPolicy.AddsNothingReason : null,
            HighSizeEstimateBytes = sizeEstimate,
            HighTimeEstimateMinutes = timeEstimate,
            Versions = [.. rows.Select(row => new FilmVersionDto
            {
                Id = row.Id,
                Label = row.Label,
                State = row.State,
                SizeBytes = row.SizeBytes,
                ProgressPct = row.ProgressPct,
                QueueState = QueueState(row, readOnlyReason, snapshot, paused, usedBytes >= limitBytes),
                EstimateMinutes = TimeLeft(row, facts?.DurationSeconds, snapshot),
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

    // The one word for where an unfinished version is, in the order a person would look for the reason: finished, being made, not allowed here,
    // the computer is not measured yet, everything is paused, the storage is full, an earlier try failed, or simply waiting for the active hours.
    private static string? QueueState(
        MediaVersionRow row, string? readOnlyReason, MeasurementReadinessSnapshot snapshot, bool paused, bool storageFull)
    {
        if (row.State == MediaVersionStates.Ready)
        {
            return MobileVersionWire.QueueReady;
        }
        if (row.State is not (MediaVersionStates.Waiting or MediaVersionStates.Preparing))
        {
            return null;
        }
        if (row.State == MediaVersionStates.Preparing)
        {
            return MobileVersionWire.QueuePreparing;
        }
        if (readOnlyReason is not null)
        {
            return MobileVersionWire.QueueReadOnlyFolder;
        }
        if (snapshot.IsMeasuring || !snapshot.CanStartAutomatic)
        {
            return MobileVersionWire.QueueCheckingComputer;
        }
        if (paused)
        {
            return MobileVersionWire.QueuePaused;
        }
        if (storageFull)
        {
            return MobileVersionWire.QueueNotEnoughSpace;
        }
        return row.RetryCount > 0 ? MobileVersionWire.QueueTryingAgain : MobileVersionWire.QueueQueuedForTonight;
    }

    // What is left of the film's running time at this computer's measured speed for the version's quality.
    private static int? TimeLeft(MediaVersionRow row, double? durationSeconds, MeasurementReadinessSnapshot snapshot)
    {
        if (row.State is not (MediaVersionStates.Waiting or MediaVersionStates.Preparing) || durationSeconds is not > 0)
        {
            return null;
        }

        var speed = snapshot.For(row.Label == MediaVersionLabels.High ? VersionLabel.High : VersionLabel.Mobile);
        if (speed is not { IsUsable: true })
        {
            return null;
        }

        var left = durationSeconds.Value * (100 - Math.Clamp(row.ProgressPct, 0, 100)) / 100.0;
        return ConversionSchedule.EstimateMinutes(TimeSpan.FromSeconds(left), speed.TimesRealTime);
    }

    /// <summary>Why no version is made for a film at this path, or null when they are (managed folder and file write-back on).</summary>
    private string? UnavailableReason(string filePath) => _folderPolicy.UnavailableReason(filePath);

    private static MediaVersionRow NewRow(Guid assetId, string label, DateTimeOffset now) => new(
        Guid.NewGuid(), assetId, label, MediaVersionStates.Waiting, null, 0, 0, null, null, null, null, now, null, null, false, false, null, null, 0);

    private static bool TryLabel(string? text, out string label)
    {
        var trimmed = text?.Trim().ToLowerInvariant();
        label = trimmed ?? string.Empty;
        return trimmed is MediaVersionLabels.Mobile or MediaVersionLabels.High;
    }

    private static VersionLabel ToVersionLabel(string label) => label == MediaVersionLabels.High ? VersionLabel.High : VersionLabel.Mobile;

    private static MobileVersionResult<FilmVersionsDto> InvalidLabel() =>
        MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.Invalid, "The version must be \"mobile\" or \"high\".");

    private static MobileVersionResult<FilmVersionsDto> FilmNotFound() =>
        MobileVersionResult<FilmVersionsDto>.Fail(MobileVersionFailure.NotFound, "That film was not found.");
}
