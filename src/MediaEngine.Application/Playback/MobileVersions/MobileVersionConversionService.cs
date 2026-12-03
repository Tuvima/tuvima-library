using System.Collections.Concurrent;
using System.Globalization;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Models;
using MediaEngine.Storage.Playback;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.Playback.MobileVersions;

/// <summary>
/// Makes the mobile versions of films (spec mobile-versions-of-films D2, D5, D9, D11, D15, WP3, WP4, WP8). It takes the waiting rows of
/// <c>media_versions</c> in queue order (what a person asked for now, then Mobile before High, newest film first) and converts each film in pieces of
/// about ten minutes, beside the film in its Managed folder.
/// <list type="bullet">
/// <item>Background work starts only when the computer has been measured and <see cref="ConversionSchedule.CanStartBackground"/> allows it; "Make now"
/// uses <see cref="ConversionSchedule.CanStartOnDemand"/> (it ignores the hours and the idle rule, never Pause). Until the computer is measured nothing
/// starts and a measurement is asked for.</item>
/// <item>How many run together comes from the measured speed and the share setting, never from core counts; the ffmpeg process runs at low priority.</item>
/// <item>Between pieces the work looks again at the schedule, Pause, the slot gate and whether a viewer is waiting for a slot. If any says stop, the
/// film waits with its finished pieces kept, and the next start continues from the next piece, also after the Engine restarted.</item>
/// <item>The finished copy is joined from the pieces and moved into place in one step, so a half-written file never appears beside the film.</item>
/// </list>
/// A copy that fails is tried once more; a second failure leaves it failed with the plain reason (the retry button starts it over).
/// <para>"Run now" (<see cref="IMobileVersionActivity.RunNowActive"/>) lets waiting automatic work start outside the active hours, like "Make now" does for one film, but
/// never through a pause; it ends when a pause is set or when nothing is waiting any more. "Cancel" (<see cref="IMobileVersionJobControl"/>) stops the copy being made
/// for one film at once and leaves no pieces behind.</para>
/// </summary>
public sealed class MobileVersionConversionService(
    MediaVersionRepository versions,
    IMobileVersionSettingsStore settingsStore,
    IMeasurementReadiness readiness,
    IMobileVersionMeasurementRunner measurementRunner,
    IMediaAssetRepository assets,
    IFFmpegService ffmpeg,
    IConfigurationLoader configuration,
    MobileVersionFolderPolicy policy,
    IEncodeLanguageSource languageSource,
    MobileVersionActivity activity,
    TimeProvider clock,
    ILogger<MobileVersionConversionService> logger,
    IProfileRepository profiles,
    PlaybackActivityRegistry playback,
    EncodeSlotGate slots,
    IRunningProcessControl processes) : BackgroundService, IMobileVersionJobControl
{
    /// <summary>A copy that fails this many times is left failed.</summary>
    internal const int MaxAttempts = 2;

    private const string StoppedReason = "Stopped from Playing now.";

    private readonly ConcurrentDictionary<string, RunningJob> _running = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _retryNotBefore = new();

    // Versions whose video tool process from an earlier Engine could not be ended: nothing is started for them (so two conversions never share a
    // folder) until the next look finds the leftover gone. Value is the pieces folder.
    private readonly ConcurrentDictionary<string, string> _held = new();
    private DateTimeOffset _lastMeasurementRequest = DateTimeOffset.MinValue;

    /// <summary>How long a piece is. A multiple of the keyframe beat, shortened in tests.</summary>
    internal TimeSpan PieceLength { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How often the queue is looked at.</summary>
    internal TimeSpan TickEvery { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a copy that failed waits before its second try.</summary>
    internal TimeSpan RetryAfter { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long to wait between requests to measure the computer (a failed measurement is not repeated every tick).</summary>
    internal TimeSpan MeasurementRetryAfter { get; init; } = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecoverAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Mobile version recovery failed during startup");
        }

        using var timer = new PeriodicTimer(TickEvery, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "The mobile version queue pass failed; it will be tried again");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Engine is stopping: running conversions are stopped below and left to continue at the next start.
        }
        finally
        {
            foreach (var job in _running.Values)
            {
                await job.Stop.CancelAsync().ConfigureAwait(false);
            }

            await WhenIdleAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public bool CancelRunning(Guid assetId, string label)
    {
        if (!_running.TryGetValue(KeyOf(assetId, label), out var job))
        {
            return false;
        }

        job.CancelRequested = true;
        try
        {
            job.Stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The copy finished a moment ago and let go of its stop switch: there is nothing left to stop.
            return false;
        }

        return true;
    }

    /// <summary>Waits until every conversion that is running has stopped or finished (tests, and Engine shutdown).</summary>
    internal Task WhenIdleAsync() => Task.WhenAll(_running.Values.Select(job => job.Task));

    /// <summary>
    /// What a stopped Engine left behind: a video tool process that outlived an Engine that was killed is ended first (so two conversions never write
    /// the same film), versions it was part-way through go back to waiting (their finished pieces stay), half-written pieces are removed, and folders of
    /// pieces nobody is waiting for any more are cleared.
    /// </summary>
    internal async Task RecoverAsync(CancellationToken ct)
    {
        var putBack = await versions.PutInterruptedBackAsync(ct).ConfigureAwait(false);
        if (putBack > 0)
        {
            logger.LogInformation("{Count} mobile versions were interrupted by a restart and are waiting to continue from their next piece", putBack);
        }

        var root = PartsRoot();
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var assetFolder in Directory.EnumerateDirectories(root))
        {
            foreach (var labelFolder in Directory.EnumerateDirectories(assetFolder))
            {
                ct.ThrowIfCancellationRequested();
                if (!TryClearLeftover(labelFolder))
                {
                    if (Guid.TryParseExact(Path.GetFileName(assetFolder), "N", out var heldAsset))
                    {
                        _held[KeyOf(heldAsset, Path.GetFileName(labelFolder))] = labelFolder;
                    }

                    continue;
                }

                var keep = Guid.TryParseExact(Path.GetFileName(assetFolder), "N", out var assetId)
                    && await versions.GetAsync(assetId, Path.GetFileName(labelFolder), ct).ConfigureAwait(false)
                        is { State: MediaVersionStates.Waiting or MediaVersionStates.Preparing };
                if (keep)
                {
                    foreach (var half in Directory.EnumerateFiles(labelFolder, "*" + PieceTemporarySuffix))
                    {
                        TryDelete(half);
                    }
                }
                else
                {
                    TryDeleteFolder(labelFolder);
                }
            }

            if (!Directory.EnumerateFileSystemEntries(assetFolder).Any())
            {
                TryDeleteFolder(assetFolder);
            }
        }
    }

    /// <summary>
    /// Ends the video tool process an earlier Engine left running for this folder, but only when it is verifiably the same one: the process id, the
    /// start time and the program file all match what was noted when it started. Anything else under that id is left alone.
    /// </summary>
    private bool StopLeftoverProcess(string folder)
    {
        var noted = ConversionProcessMarker.Read(folder);
        if (noted is null)
        {
            return true;
        }

        var running = processes.Find(noted.ProcessId);
        if (running is null || !ConversionProcessMarker.IsTheSameProcess(noted, running))
        {
            // Gone, or the id now belongs to another program: nothing to end.
            ConversionProcessMarker.Delete(folder);
            return true;
        }

        if (processes.Stop(noted.ProcessId, running))
        {
            logger.LogInformation("Ended the video tool process {ProcessId} that an earlier Engine left running for {Folder}", noted.ProcessId, folder);
            ConversionProcessMarker.Delete(folder);
            return true;
        }

        logger.LogWarning("The video tool process {ProcessId} that an earlier Engine left running for {Folder} could not be ended; that copy waits until it is gone", noted.ProcessId, folder);
        return false;
    }

    /// <summary>
    /// <see cref="StopLeftoverProcess"/> for one folder that never throws, so one folder cannot stop the others from being looked at. False means the
    /// leftover may still be running (it could not be ended or could not be checked), and the folder must not be used.
    /// </summary>
    private bool TryClearLeftover(string folder)
    {
        try
        {
            return StopLeftoverProcess(folder);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check for a video tool process left running in {Folder}; that copy waits", folder);
            return false;
        }
    }

    /// <summary>Runs the video tool in the background and keeps a note of its process in the pieces folder until it ends (see <see cref="ConversionProcessMarker"/>).</summary>
    private async Task<(int ExitCode, string Output, string Error)> RunNotedAsync(string folder, string arguments, CancellationToken ct)
    {
        try
        {
            return await ffmpeg.RunBackgroundAsync(arguments, start => ConversionProcessMarker.Write(folder, start, logger), ct).ConfigureAwait(false);
        }
        finally
        {
            ConversionProcessMarker.Delete(folder);
        }
    }

    /// <summary>
    /// One look at the queue: starts the waiting versions that may start now. Returns after starting them; each runs on its own until it finishes
    /// or has to stop (see <see cref="WhenIdleAsync"/>).
    /// </summary>
    internal async Task TickAsync(CancellationToken ct)
    {
        foreach (var finished in _running.Where(pair => pair.Value.Task.IsCompleted).Select(pair => pair.Key).ToList())
        {
            _running.TryRemove(finished, out _);
        }

        activity.SetRunning(_running.Count);

        var queue = await versions.ListQueueAsync(200, ct).ConfigureAwait(false);
        if (queue.Count == 0)
        {
            // Run now is for the work that was waiting: once nothing waits and nothing runs, it is over.
            if (_running.IsEmpty && activity.RunNowActive)
            {
                activity.SetRunNow(false);
            }

            return;
        }

        if (!ffmpeg.IsAvailable || ViewerWaitingForSlot() || !slots.HasFreeSlot)
        {
            return;
        }

        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var paused = settings.IsPausedAt(now);
        if ((paused || !settings.Enabled) && activity.RunNowActive)
        {
            // Run now never goes through a pause, and never works while Mobile versions is switched off.
            activity.SetRunNow(false);
        }

        var onDemandAllowed = ConversionSchedule.CanStartOnDemand(paused);
        var backgroundAllowed = activity.RunNowActive && settings.Enabled
            ? onDemandAllowed
            : ConversionSchedule.CanStartBackground(clock.GetLocalNow(), settings, activity.IsSomeonePlaying, activity.IsIngesting, paused);

        var snapshot = await readiness.GetAsync(ct).ConfigureAwait(false);
        var due = queue.Where(row => row.MakeNowAt is not null ? onDemandAllowed : backgroundAllowed).ToList();
        if (due.Count == 0)
        {
            return;
        }

        // Measure first, never guess (D1, A1): nothing starts until this computer has been measured; the first request starts the measurement.
        if (!snapshot.CanStartAutomatic)
        {
            if (!snapshot.IsMeasuring && now - _lastMeasurementRequest >= MeasurementRetryAfter)
            {
                _lastMeasurementRequest = now;
                await measurementRunner.RequestMeasurementAsync(ct).ConfigureAwait(false);
            }

            return;
        }

        foreach (var row in due)
        {
            var key = KeyOf(row.AssetId, row.Label);
            if (_running.ContainsKey(key) || (_retryNotBefore.TryGetValue(key, out var notBefore) && now < notBefore))
            {
                continue;
            }

            if (_held.TryGetValue(key, out var heldFolder))
            {
                // An earlier Engine's video tool was still running here at the last look: try again, and start nothing until it is gone.
                if (!TryClearLeftover(heldFolder))
                {
                    continue;
                }

                _held.TryRemove(key, out _);
                foreach (var half in Directory.Exists(heldFolder) ? Directory.EnumerateFiles(heldFolder, "*" + PieceTemporarySuffix) : [])
                {
                    TryDelete(half);
                }
            }

            var label = row.Label == MediaVersionLabels.High ? VersionLabel.High : VersionLabel.Mobile;
            var measurement = snapshot.For(label);
            if (!MeasurementGate.CanStartAutomatic(measurement))
            {
                continue;
            }

            var onDemand = row.MakeNowAt is not null;
            var total = MeasurementGate.TotalSlots(measurement);
            var background = _running.Values.Count(job => !job.OnDemand);
            if (_running.Count >= total || (!onDemand && background >= snapshot.SlotsFor(label, settings.BackgroundSlotShare)))
            {
                continue;
            }

            await versions.SetStateAsync(row.AssetId, row.Label, MediaVersionStates.Preparing, row.ProgressPct, null, ct).ConfigureAwait(false);
            var stop = new CancellationTokenSource();
            var started = new TaskCompletionSource();
            var job = new RunningJob(onDemand, stop, started.Task);
            _running[key] = job;
            _ = RunAndRecordAsync(row, label, onDemand, stop, started, ct);
        }

        activity.SetRunning(_running.Count);
    }

    // The running task is kept so tests and shutdown can wait for it; it never throws (every failure is recorded on the version).
    private async Task RunAndRecordAsync(
        MediaVersionRow row, VersionLabel label, bool onDemand, CancellationTokenSource stop, TaskCompletionSource finished, CancellationToken engineStopping)
    {
        var key = KeyOf(row.AssetId, row.Label);
        try
        {
            await Task.Yield();
            await ConvertAsync(row, label, onDemand, stop, engineStopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (engineStopping.IsCancellationRequested)
        {
            // The Engine is stopping; the version stays "preparing" and is put back to waiting at the next start.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Making the {Label} version of asset {AssetId} failed unexpectedly", row.Label, row.AssetId);
            await FailAsync(row, "The copy could not be made.", permanent: false, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // Leave the running list first and report finished last: a finished task must never still be listed, or a new run of the same version
            // started right after it (a retry) would be removed by this one's clean-up and WhenIdleAsync would not wait for it.
            stop.Dispose();
            _running.TryRemove(key, out _);
            activity.SetRunning(_running.Count);
            finished.TrySetResult();
        }
    }

    private async Task ConvertAsync(MediaVersionRow row, VersionLabel label, bool onDemand, CancellationTokenSource stopSource, CancellationToken engineStopping)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopSource.Token, engineStopping);
        var ct = linked.Token;

        var asset = await assets.FindByIdAsync(row.AssetId, ct).ConfigureAwait(false);
        if (asset is null || !File.Exists(asset.FilePathRoot))
        {
            await FailAsync(row, "The film's file is missing.", permanent: false, ct).ConfigureAwait(false);
            return;
        }

        if (policy.UnavailableReason(asset.FilePathRoot) is { } unavailable)
        {
            // The folder became read-only (or write-back was turned off) after the film was queued: nothing is written.
            await FailAsync(row, $"Not available: {unavailable}.", permanent: true, ct).ConfigureAwait(false);
            return;
        }

        var source = asset.FilePathRoot;
        var probe = await ffmpeg.ProbeAsync(source, ct).ConfigureAwait(false);
        if (probe is null || probe.Duration <= TimeSpan.Zero)
        {
            await FailAsync(row, "The film could not be read to make a copy.", permanent: false, ct).ConfigureAwait(false);
            return;
        }

        var finalPath = Path.Combine(
            Path.GetDirectoryName(source) ?? string.Empty,
            VersionNaming.Name(Path.GetFileNameWithoutExtension(source), label));
        var owner = await OwnerProfileAsync(ct).ConfigureAwait(false);
        var languages = await languageSource.ForAsync(row.AssetId, owner, ct).ConfigureAwait(false);
        var contents = MobileVersionCopyCheck.Describe(label, probe, languages);

        // A copy that is already there and is this film's (a restored folder, a rebuilt data store) is attached, not made again. A person's own
        // "Make now" or "Make again" always makes it afresh.
        if (row.MakeNowAt is null && File.Exists(finalPath)
            && await ffmpeg.ProbeAsync(finalPath, ct).ConfigureAwait(false) is { } existing
            && MobileVersionCopyCheck.Matches(probe.Duration, existing.Duration))
        {
            var existingContents = MobileVersionCopyCheck.DescribeExisting(label, existing);
            await versions.MarkReadyAsync(
                row.AssetId, row.Label, finalPath, new FileInfo(finalPath).Length, existingContents.Picture, existingContents.Audio,
                existingContents.Subtitles, existingContents.AudioLanguage, ct).ConfigureAwait(false);
            logger.LogInformation("The existing {Label} copy {Path} was attached; nothing was converted", row.Label, finalPath);
            return;
        }

        var pieceSeconds = Math.Max(KeyframeBeat, (int)PieceLength.TotalSeconds / KeyframeBeat * KeyframeBeat);
        // The last piece takes whatever is left over (up to just under two pieces): a sliver of a piece cannot be joined cleanly.
        var pieceCount = Math.Max(1, (int)Math.Floor(probe.Duration.TotalSeconds / pieceSeconds));
        var folder = PartsFolder(row.AssetId, row.Label);
        PrepareFolder(folder, source, pieceSeconds, row.Label, languages);
        var finished = CountFinishedPieces(folder, pieceCount);

        var progress = ProgressOf(finished, pieceCount);
        var tracked = playback.BeginEncode(
            row.Id, PlayingNowKinds.OfflineEncode, row.AssetId, () => stopSource.CancelAsync(),
            quality: label == VersionLabel.High ? "High" : "Mobile", title: "A copy for a phone");
        tracked.WaitingForSlot = false;
        tracked.Step = PlayingNowSteps.EncodingPicture;
        tracked.Percent = () => progress;

        try
        {
            var software = false;
            for (var piece = finished; piece < pieceCount; piece++)
            {
                var stopReason = await ReasonToStopAsync(onDemand, ct).ConfigureAwait(false);
                if (stopReason is not null)
                {
                    await versions.SetStateAsync(row.AssetId, row.Label, MediaVersionStates.Waiting, progress, null, CancellationToken.None).ConfigureAwait(false);
                    logger.LogInformation(
                        "The {Label} version of asset {AssetId} stopped after {Done} of {Total} pieces: {Reason}", row.Label, row.AssetId, piece, pieceCount, stopReason);
                    return;
                }

                // The slot is taken only when one is free right now (never queued for), so a viewer's own conversion is never held up by more than the piece in hand.
                var slotHeld = slots.TryAcquire();
                if (!slotHeld)
                {
                    await versions.SetStateAsync(row.AssetId, row.Label, MediaVersionStates.Waiting, progress, null, CancellationToken.None).ConfigureAwait(false);
                    return;
                }

                try
                {
                    var made = await MakePieceAsync(source, folder, piece, pieceCount, pieceSeconds, probe, row.Label, languages, software, ct).ConfigureAwait(false);
                    if (!made.Success && !software && made.UsedHardware)
                    {
                        // The graphics card could not do this piece: the processor does it, for the rest of the film too.
                        software = true;
                        made = await MakePieceAsync(source, folder, piece, pieceCount, pieceSeconds, probe, row.Label, languages, software, ct).ConfigureAwait(false);
                    }

                    if (!made.Success)
                    {
                        logger.LogWarning("Converting piece {Piece} of asset {AssetId} failed: {Error}", piece, row.AssetId, made.Error);
                        RemovePiecesFolder(folder);
                        await FailAsync(row, "The video tool could not convert this film.", permanent: false, ct).ConfigureAwait(false);
                        return;
                    }
                }
                finally
                {
                    slots.Release();
                }

                progress = ProgressOf(piece + 1, pieceCount);
                await versions.SetStateAsync(row.AssetId, row.Label, MediaVersionStates.Preparing, progress, null, ct).ConfigureAwait(false);
            }

            await FinishAsync(row, label, source, folder, finalPath, pieceCount, probe, languages, contents, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopSource.IsCancellationRequested && !engineStopping.IsCancellationRequested)
        {
            RemovePiecesFolder(folder);
            if (_running.TryGetValue(KeyOf(row.AssetId, row.Label), out var job) && job.CancelRequested)
            {
                // Cancelled for this film: it is not made again until a person asks (like a removal).
                await versions.SetRemovedAsync(row.AssetId, row.Label, onPurpose: true, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                // Stopped from Playing now: this copy is not made until a person asks again.
                await FailAsync(row, StoppedReason, permanent: true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            playback.EndEncode(row.Id);
        }
    }

    /// <summary>Joins the finished pieces into the copy, writes the side subtitle files and moves the copy into place in one step.</summary>
    private async Task FinishAsync(
        MediaVersionRow row, VersionLabel label, string source, string folder, string finalPath, int pieceCount, MediaProbeResult probe,
        EncodeLanguages languages, MobileVersionContents contents, CancellationToken ct)
    {
        var list = Path.Combine(folder, "join.txt");
        await File.WriteAllLinesAsync(list, Enumerable.Range(0, pieceCount).Select(index => $"file '{PieceName(index)}'"), ct).ConfigureAwait(false);

        // The copy is written beside the film under a name the scanner does not read, then renamed over the final name in one step.
        var partial = finalPath + ".partial";
        var join = await RunNotedAsync(
            folder, $"-v error -y -f concat -safe 0 -i {Quote(list)} -c copy -movflags +faststart -f mp4 {Quote(partial)}", ct).ConfigureAwait(false);
        if (join.ExitCode != 0 || !File.Exists(partial))
        {
            logger.LogWarning("Joining the pieces of asset {AssetId} failed: {Error}", row.AssetId, join.Error);
            TryDelete(partial);
            RemovePiecesFolder(folder);
            await FailAsync(row, "The finished pieces could not be joined.", permanent: false, ct).ConfigureAwait(false);
            return;
        }

        var joined = await ffmpeg.ProbeAsync(partial, ct).ConfigureAwait(false);
        if (joined is null || !MobileVersionCopyCheck.Matches(probe.Duration, joined.Duration))
        {
            logger.LogWarning(
                "The joined copy of asset {AssetId} is {Copy} long but the film is {Film}", row.AssetId, joined?.Duration, probe.Duration);
            TryDelete(partial);
            RemovePiecesFolder(folder);
            await FailAsync(row, "The finished copy is not as long as the film.", permanent: false, ct).ConfigureAwait(false);
            return;
        }

        File.Move(partial, finalPath, overwrite: true);

        // The subtitles are small files written once for the whole film. A film whose subtitles cannot be read still gets its copy.
        var subtitleArguments = EncodeQueueService.BuildSideSubtitleArguments(source, finalPath, probe, languages);
        if (subtitleArguments is not null)
        {
            var subtitles = await RunNotedAsync(folder, "-v error " + subtitleArguments, ct).ConfigureAwait(false);
            if (subtitles.ExitCode != 0)
            {
                logger.LogWarning("The subtitle files of asset {AssetId} could not be written: {Error}", row.AssetId, subtitles.Error);
            }
        }

        await versions.MarkReadyAsync(
            row.AssetId, row.Label, finalPath, new FileInfo(finalPath).Length, contents.Picture, contents.Audio, contents.Subtitles,
            contents.AudioLanguage, ct).ConfigureAwait(false);
        RemovePiecesFolder(folder);
        logger.LogInformation("The {Label} version of asset {AssetId} is ready at {Path}", row.Label, row.AssetId, finalPath);
    }

    private sealed record PieceResult(bool Success, bool UsedHardware, string? Error);

    private async Task<PieceResult> MakePieceAsync(
        string source, string folder, int piece, int pieceCount, int pieceSeconds, MediaProbeResult probe, string label, EncodeLanguages languages,
        bool software, CancellationToken ct)
    {
        var encoder = software ? "libx264" : AdaptiveHlsService.ChooseEncoder(configuration.LoadTranscoding().HardwareAcceleration, ffmpeg.HardwareCapabilities).Encoder;
        var start = piece * (double)pieceSeconds;
        var length = piece == pieceCount - 1 ? probe.Duration.TotalSeconds - start + 1 : pieceSeconds;
        var temporary = Path.Combine(folder, PieceName(piece) + PieceTemporarySuffix);
        var arguments = EncodeQueueService.BuildFilmPieceArguments(source, temporary, label, start, length, probe, encoder, languages);
        var result = await RunNotedAsync(folder, "-v error -nostdin " + arguments, ct).ConfigureAwait(false);
        var usedHardware = encoder != "libx264";
        if (result.ExitCode != 0 || !File.Exists(temporary) || new FileInfo(temporary).Length == 0)
        {
            TryDelete(temporary);
            return new PieceResult(false, usedHardware, result.Error);
        }

        // A piece counts as finished only once it has its final name, so a crash never leaves a half-written piece that looks complete.
        File.Move(temporary, Path.Combine(folder, PieceName(piece)), overwrite: true);
        return new PieceResult(true, usedHardware, null);
    }

    /// <summary>Why this conversion must stop before its next piece, or null when it may go on.</summary>
    private async Task<string?> ReasonToStopAsync(bool onDemand, CancellationToken ct)
    {
        var settings = await settingsStore.LoadAsync(ct).ConfigureAwait(false);
        var paused = settings.IsPausedAt(clock.GetUtcNow());
        if (paused)
        {
            return "paused";
        }

        if (!(onDemand || (activity.RunNowActive && settings.Enabled)
                ? ConversionSchedule.CanStartOnDemand(paused)
                : ConversionSchedule.CanStartBackground(clock.GetLocalNow(), settings, activity.IsSomeonePlaying, activity.IsIngesting, paused)))
        {
            return "outside the active hours";
        }

        // A viewer's own conversion is waiting for a slot: it takes this one at once (spec D9, D11).
        return ViewerWaitingForSlot() ? "a viewer needs the slot" : null;
    }

    private bool ViewerWaitingForSlot() =>
        playback.Encodes.Any(encode => encode.Kind == PlayingNowKinds.PlaybackEncode && encode.WaitingForSlot);

    private async Task FailAsync(MediaVersionRow row, string reason, bool permanent, CancellationToken ct)
    {
        var failed = permanent || row.RetryCount + 1 >= MaxAttempts;
        await versions.RecordFailureAsync(
            row.AssetId, row.Label, failed ? MediaVersionStates.Failed : MediaVersionStates.Waiting, reason, ct).ConfigureAwait(false);
        if (!failed)
        {
            _retryNotBefore[KeyOf(row.AssetId, row.Label)] = clock.GetUtcNow() + RetryAfter;
        }
    }

    private async Task<Guid?> OwnerProfileAsync(CancellationToken ct)
    {
        var all = await profiles.GetAllAsync(ct).ConfigureAwait(false);
        return (all.FirstOrDefault(profile => profile.IsServerAdministrator)
            ?? all.FirstOrDefault(profile => profile.Role == ProfileRole.Administrator))?.Id;
    }

    // ── Pieces on disk ──────────────────────────────────────────────────────────────────────────

    private const int KeyframeBeat = EncodeQueueService.KeyframeSeconds;
    private const string PieceTemporarySuffix = ".tmp";

    private static string PieceName(int index) => $"part-{index:D4}.mp4";

    private static int ProgressOf(int finished, int total) => total <= 0 ? 0 : Math.Min(99, finished * 100 / total);

    private static string KeyOf(Guid assetId, string label) => $"{assetId:N}:{label}";

    private string PartsRoot()
    {
        var root = configuration.LoadCore().LibraryRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            root = AppContext.BaseDirectory;
        }

        return Path.Combine(root, ".data", "mobile-version-pieces");
    }

    private string PartsFolder(Guid assetId, string label) => Path.Combine(PartsRoot(), assetId.ToString("N"), label);

    /// <summary>
    /// Makes sure the pieces on disk belong to this film as it is now. Pieces made from a different file, piece length, copy kind or language
    /// choice are thrown away, so a resumed copy is always made of pieces that fit together.
    /// </summary>
    private void PrepareFolder(string folder, string source, int pieceSeconds, string label, EncodeLanguages languages)
    {
        var info = new FileInfo(source);
        var fingerprint = string.Join('|', info.Length.ToString(CultureInfo.InvariantCulture), info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            pieceSeconds.ToString(CultureInfo.InvariantCulture), label, languages.Preferred, languages.Original);
        var planFile = Path.Combine(folder, "plan.txt");
        if (Directory.Exists(folder) && !(File.Exists(planFile) && File.ReadAllText(planFile) == fingerprint))
        {
            TryDeleteFolder(folder);
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(planFile, fingerprint);
    }

    /// <summary>How many pieces from the start are finished. A finished piece after a gap is not trusted and is removed.</summary>
    private int CountFinishedPieces(string folder, int pieceCount)
    {
        var finished = 0;
        while (finished < pieceCount && File.Exists(Path.Combine(folder, PieceName(finished))))
        {
            finished++;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "part-*.mp4").ToList())
        {
            var name = Path.GetFileName(file);
            var isKept = Enumerable.Range(0, finished).Any(index => PieceName(index) == name);
            if (!isKept)
            {
                TryDelete(file);
            }
        }

        return finished;
    }

    private static string Quote(string value) => $"\"{value.Replace("\"", "\\\"")}\"";

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove the leftover file {Path}", path);
        }
    }

    // The folder of one version's pieces, and the folder of the film above it once nothing else is in it.
    private void RemovePiecesFolder(string folder)
    {
        TryDeleteFolder(folder);
        var parent = Path.GetDirectoryName(folder);
        if (parent is not null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
        {
            TryDeleteFolder(parent);
        }
    }

    private void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove the leftover folder {Path}", path);
        }
    }

    private sealed class RunningJob(bool onDemand, CancellationTokenSource stop, Task task)
    {
        public bool OnDemand { get; } = onDemand;

        public CancellationTokenSource Stop { get; } = stop;

        public Task Task { get; } = task;

        public volatile bool CancelRequested;
    }
}
