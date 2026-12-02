using System.Collections.Concurrent;
using System.Globalization;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// The recording engine (spec live-tv-and-dvr WP4): on each tick it applies series rules, looks again at conflicts, starts recordings whose time
/// has come and stops ones whose time is over or whose drive is nearly full, and hands finished files to the library. A recording is a durable row, so
/// the Engine records with no screen open, and after a restart each running row is resumed if its time is not over or finished honestly if it is.
/// It never drops a recording without a note, never deletes anything already recorded, and never starts past a source's stream limit.
/// </summary>
public sealed class LiveTvRecordingEngine(
    LiveTvRecordingRepository recordings,
    LiveTvChannelRepository channels,
    LiveTvSourceRepository sources,
    LiveTvTunerLedger ledger,
    LiveStreamService live,
    LiveTvRecordingBooker booker,
    LiveTvRecordingSettingsService settingsService,
    RecordingLibraryHandoff handoff,
    IStreamRecorder recorder,
    IDiskSpaceProbe disk,
    ISecretStore secrets,
    IConfigurationLoader configuration,
    TimeProvider clock,
    ILogger<LiveTvRecordingEngine> logger)
{
    private enum StopReason
    {
        None,
        Finished,
        User,
        DiskFull,
        Shutdown,
    }

    private sealed class ActiveRecording(LiveTvRecording row)
    {
        public LiveTvRecording Row { get; } = row;

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public CancellationTokenSource Cancel { get; } = new();

        public Task? Run { get; set; }

        public StopReason Reason { get; set; }

        public long LastBytes { get; set; }

        public DateTimeOffset LastGrowthAt { get; set; }

        public long FreeBytesWhenStopped { get; set; }

        public string? ExtraNote { get; set; }
    }

    private readonly ConcurrentDictionary<Guid, ActiveRecording> _active = new();
    private bool _recovered;
    private bool _shuttingDown;
    private DateTimeOffset _lastRules = DateTimeOffset.MinValue;

    /// <summary>The recordings running now.</summary>
    public IReadOnlyCollection<Guid> RunningIds => [.. _active.Keys];

    public async Task TickAsync(CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        var now = clock.GetUtcNow();
        if (!_recovered)
        {
            _recovered = true;
            await RecoverAsync(now, settings, ct).ConfigureAwait(false);
        }

        await WatchRunningAsync(now, settings, ct).ConfigureAwait(false);
        if (now - _lastRules >= TimeSpan.FromMinutes(1))
        {
            _lastRules = now;
            foreach (var rule in await recordings.ListRulesAsync(null, activeOnly: true, ct).ConfigureAwait(false))
            {
                await booker.ApplyRuleAsync(rule, ct).ConfigureAwait(false);
            }
        }

        await ReviewConflictsAsync(now, ct).ConfigureAwait(false);
        await StartDueAsync(now, settings, ct).ConfigureAwait(false);
        await HandOffPendingAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Starts anything due right now without waiting for the next tick ("Record this").</summary>
    public async Task StartDueNowAsync(CancellationToken ct) =>
        await StartDueAsync(clock.GetUtcNow(), configuration.LoadLiveTv(), ct).ConfigureAwait(false);

    /// <summary>Stops a running recording the person asked to stop; what was recorded is kept. False when it is not running.</summary>
    public async Task<bool> StopAsync(Guid recordingId)
    {
        if (!_active.TryGetValue(recordingId, out var active))
        {
            return false;
        }

        active.Reason = StopReason.User;
        await active.Cancel.CancelAsync().ConfigureAwait(false);
        if (active.Run is { } run)
        {
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// The Engine is stopping. Running recordings are told to stop but left marked as recording, so the next start picks them up (resumes one whose
    /// time is not over, reports the rest honestly).
    /// </summary>
    public async Task StopForShutdownAsync()
    {
        _shuttingDown = true;
        var runs = new List<Task>();
        foreach (var active in _active.Values)
        {
            active.Reason = StopReason.Shutdown;
            await active.Cancel.CancelAsync().ConfigureAwait(false);
            if (active.Run is { } run)
            {
                runs.Add(run);
            }
        }

        await Task.WhenAny(Task.WhenAll(runs), Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
    }

    // ---- Starting ----

    private async Task StartDueAsync(DateTimeOffset now, LiveTvSettings settings, CancellationToken ct)
    {
        var due = (await recordings.ListByStatusAsync([LiveTvRecordingStatuses.Scheduled], ct).ConfigureAwait(false))
            .Where(recording => recording.StartsAt <= now)
            .ToList();
        if (due.Count == 0)
        {
            return;
        }

        var destination = await settingsService.GetAsync(ct).ConfigureAwait(false);
        foreach (var recording in due)
        {
            if (now >= recording.EndsAt)
            {
                await MissAsync(recording, "Not recorded: the Engine was not running when this was due.", ct).ConfigureAwait(false);
                continue;
            }

            if (destination is null)
            {
                await MissAsync(recording, "Not recorded: recording is not set up. An administrator chooses where recordings are saved.", ct).ConfigureAwait(false);
                continue;
            }

            if (disk.FreeBytes(destination.Folder) is { } free && free < Bytes(settings.RecordingLowSpaceGigabytes))
            {
                await MissAsync(recording, LowSpaceNote(free, settings), ct).ConfigureAwait(false);
                continue;
            }

            var channel = await channels.FindAsync(recording.ChannelId, ct).ConfigureAwait(false);
            var source = channel is null ? null : await sources.FindAsync(channel.SourceId, ct).ConfigureAwait(false);
            var address = channel?.StreamUrlProtected is { Length: > 0 } protectedAddress ? secrets.Decrypt(protectedAddress) : string.Empty;
            if (channel is null || source is null || address.Length == 0 || channel.MissingSince is not null)
            {
                await MissAsync(recording, "Not recorded: the channel is no longer in the channel list.", ct).ConfigureAwait(false);
                continue;
            }

            if (source.Status != LiveTvSourceStatuses.Active)
            {
                await MissAsync(recording, $"Not recorded: {source.Name} was paused.", ct).ConfigureAwait(false);
                continue;
            }

            if (!await recordings.TryClaimAsync(recording.Id, now, ct).ConfigureAwait(false))
            {
                continue;
            }

            recording.Status = LiveTvRecordingStatuses.Recording;
            recording.StartedAt ??= now;
            recording.Attempts++;
            var busy = await ReserveAsync(recording, source, now).ConfigureAwait(false);
            if (busy is not null)
            {
                await MissAsync(recording, "Not recorded: " + busy.Message.Replace(LiveTvTunerLedger.StopOneToContinue, string.Empty, StringComparison.Ordinal), ct).ConfigureAwait(false);
                continue;
            }

            recording.FilePath = RecordingFileNamer.PathFor(destination.Folder, recording);
            recording.UpdatedAt = now;
            await recordings.UpdateAsync(recording, ct).ConfigureAwait(false);
            Launch(recording, address, now);
        }
    }

    /// <summary>
    /// Takes a stream for a recording. A scheduled recording comes before someone watching: viewers of the source are ended (with a plain sentence on
    /// their stream) until there is room, so a recording is never dropped for a viewer. Returns what is in the way when there is still no room.
    /// </summary>
    private async Task<LiveTvBusy?> ReserveAsync(LiveTvRecording recording, LiveTvSource source, DateTimeOffset now)
    {
        var use = new TunerUse(recording.Id, TunerUseKind.Recording, source.Id, recording.ChannelName, recording.Title, recording.ProfileId, null, now);
        if (ledger.TryReserve(source, use, out var busy))
        {
            return null;
        }

        if (busy!.InUse.Any(other => other.Kind == TunerUseKind.Live))
        {
            await live.EndForRecordingAsync(source.Id, 1, recording.Title).ConfigureAwait(false);
            if (ledger.TryReserve(source, use, out busy))
            {
                return null;
            }
        }

        return busy;
    }

    private void Launch(LiveTvRecording recording, string address, DateTimeOffset now)
    {
        var active = new ActiveRecording(recording) { LastGrowthAt = now, LastBytes = SizeOf(recording.FilePath) };
        _active[recording.Id] = active;
        active.Run = Task.Run(() => RunAsync(active, address));
    }

    // ---- Running ----

    private async Task RunAsync(ActiveRecording active, string address)
    {
        var settings = configuration.LoadLiveTv();
        var row = active.Row;
        var reconnects = 0;
        var lost = false;
        try
        {
            while (true)
            {
                var append = SizeOf(row.FilePath) > 0;
                await recorder.RecordAsync(new StreamRecordingRequest(address, row.FilePath!, append), active.Cancel.Token).ConfigureAwait(false);
                if (active.Cancel.IsCancellationRequested)
                {
                    break;
                }

                // The stream ended by itself: a program that has run its time is simply finished, anything earlier is a drop to reconnect.
                if (clock.GetUtcNow() >= row.EndsAt)
                {
                    active.Reason = StopReason.Finished;
                    break;
                }

                reconnects++;
                if (reconnects > Math.Max(0, settings.RecordingMaxReconnects))
                {
                    lost = true;
                    break;
                }

                await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, settings.RecordingReconnectSeconds)), active.Cancel.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped on purpose (the time ran out, the person stopped it, the drive filled or the Engine is stopping); the reason is on the recording.
            _ = active.Reason;
        }
        catch (Exception ex)
        {
            // Only the kind of problem is logged: its text can name the stream's address.
            logger.LogWarning("A recording stopped unexpectedly ({Problem}).", ex.GetType().Name);
            lost = true;
        }

        await FinishAsync(active, reconnects, lost).ConfigureAwait(false);
    }

    private async Task FinishAsync(ActiveRecording active, int reconnects, bool lost)
    {
        var row = active.Row;
        if (_shuttingDown)
        {
            // Left as "recording" on purpose: the next start resumes it or reports what happened.
            ledger.Release(row.Id);
            _active.TryRemove(row.Id, out _);
            return;
        }

        var settings = configuration.LoadLiveTv();
        var now = clock.GetUtcNow();
        await active.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var bytes = SizeOf(row.FilePath);
            var usable = bytes >= Math.Max(1, settings.RecordingMinFileBytes);
            var stoppedAt = Time(active.LastGrowthAt);
            var reason = active.Reason;
            (row.Status, row.StatusNote) = (reason, lost, usable) switch
            {
                (StopReason.User, _, true) => (LiveTvRecordingStatuses.Partial, "You stopped this recording before it finished. What was recorded is kept."),
                (StopReason.User, _, false) => (LiveTvRecordingStatuses.Cancelled, "Stopped before anything was recorded."),
                (StopReason.DiskFull, _, true) => (LiveTvRecordingStatuses.Partial,
                    $"Stopped early at {stoppedAt}: the drive was nearly full ({Gigabytes(active.FreeBytesWhenStopped)} free). What was recorded is kept, and nothing already recorded was deleted."),
                (StopReason.DiskFull, _, false) => (LiveTvRecordingStatuses.Failed, "Nothing was recorded: the drive was nearly full."),
                (_, true, true) => (LiveTvRecordingStatuses.Partial,
                    $"The stream stopped at {stoppedAt} and could not be picked up again, so the end of this program is missing. What was recorded is kept."),
                (_, true, false) => (LiveTvRecordingStatuses.Failed, "Nothing usable was recorded: the channel did not send anything. Check the antenna or the provider."),
                (_, _, true) => (LiveTvRecordingStatuses.Recorded, reconnects > 0
                    ? $"The stream dropped {reconnects} time(s) and was picked up again, so short gaps may be missing."
                    : active.ExtraNote),
                _ => (LiveTvRecordingStatuses.Failed, "Nothing usable was recorded. The channel may have had no signal."),
            };

            if (usable)
            {
                MoveToFinishedName(row);
            }
            else
            {
                DeleteLeftover(row.FilePath);
                row.FilePath = null;
            }

            row.FileBytes = usable ? bytes : 0;
            row.FinishedAt = now;
            row.UpdatedAt = now;
            await recordings.UpdateAsync(row, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            active.Gate.Release();
            ledger.Release(row.Id);
            _active.TryRemove(row.Id, out _);
        }

        if (LiveTvRecordingStatuses.HasFile(row.Status))
        {
            await TryHandOffAsync(row, CancellationToken.None).ConfigureAwait(false);
            await NoteBeyondKeepLastAsync(row.RuleId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void MoveToFinishedName(LiveTvRecording row)
    {
        if (string.IsNullOrWhiteSpace(row.FilePath) || !File.Exists(row.FilePath))
        {
            return;
        }

        try
        {
            var finished = RecordingFileNamer.FinishedPath(row.FilePath);
            File.Move(row.FilePath, finished);
            row.FilePath = finished;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("A finished recording could not be given its final name ({Problem}).", ex.GetType().Name);
            row.StatusNote = (row.StatusNote is { Length: > 0 } ? row.StatusNote + " " : string.Empty) + "It could not be renamed, so it still has the ending .recording.";
        }
    }

    private void DeleteLeftover(string? path)
    {
        // Only a file too small to be a recording is removed (nothing usable was written); a recording that has content is never deleted here.
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("An empty recording file could not be removed ({Problem}).", ex.GetType().Name);
        }
    }

    // ---- Watching what runs ----

    private async Task WatchRunningAsync(DateTimeOffset now, LiveTvSettings settings, CancellationToken ct)
    {
        foreach (var active in _active.Values)
        {
            var row = active.Row;
            var bytes = SizeOf(row.FilePath);
            if (bytes != active.LastBytes)
            {
                active.LastBytes = bytes;
                active.LastGrowthAt = now;
                await active.Gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    row.FileBytes = bytes;
                    row.UpdatedAt = now;
                    await recordings.UpdateAsync(row, ct).ConfigureAwait(false);
                }
                finally
                {
                    active.Gate.Release();
                }
            }

            if (active.Reason != StopReason.None)
            {
                continue;
            }

            if (now >= row.EndsAt)
            {
                active.Reason = StopReason.Finished;
                await active.Cancel.CancelAsync().ConfigureAwait(false);
            }
            else if (!string.IsNullOrWhiteSpace(row.FilePath) && disk.FreeBytes(row.FilePath) is { } free && free < Bytes(settings.RecordingStopSpaceGigabytes))
            {
                active.FreeBytesWhenStopped = free;
                active.Reason = StopReason.DiskFull;
                await active.Cancel.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    // ---- Conflicts ----

    private async Task ReviewConflictsAsync(DateTimeOffset now, CancellationToken ct)
    {
        foreach (var conflict in await recordings.ListByStatusAsync([LiveTvRecordingStatuses.Conflict], ct).ConfigureAwait(false))
        {
            if (now >= conflict.EndsAt)
            {
                await MissAsync(conflict, "Not recorded: the tuners were still booked for something else when this was on. " + conflict.StatusNote, ct).ConfigureAwait(false);
                continue;
            }

            var source = await sources.FindAsync(conflict.SourceId, ct).ConfigureAwait(false);
            if (source is null)
            {
                await MissAsync(conflict, "Not recorded: the source was removed.", ct).ConfigureAwait(false);
                continue;
            }

            var (fits, blocking) = await booker.FitAsync(source, conflict.StartsAt < now ? now : conflict.StartsAt, conflict.EndsAt, conflict.Id, ct).ConfigureAwait(false);
            if (fits)
            {
                conflict.Status = LiveTvRecordingStatuses.Scheduled;
                conflict.StatusNote = null;
            }
            else
            {
                conflict.StatusNote = LiveTvRecordingBooker.ConflictMessage(source, blocking);
            }

            conflict.UpdatedAt = now;
            await recordings.UpdateAsync(conflict, ct).ConfigureAwait(false);
        }
    }

    private async Task MissAsync(LiveTvRecording recording, string note, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        recording.Status = LiveTvRecordingStatuses.Missed;
        recording.StatusNote = note;
        recording.FinishedAt = now;
        recording.UpdatedAt = now;
        await recordings.UpdateAsync(recording, ct).ConfigureAwait(false);
    }

    // ---- After a restart ----

    private async Task RecoverAsync(DateTimeOffset now, LiveTvSettings settings, CancellationToken ct)
    {
        foreach (var row in await recordings.ListByStatusAsync([LiveTvRecordingStatuses.Recording], ct).ConfigureAwait(false))
        {
            if (_active.ContainsKey(row.Id))
            {
                continue;
            }

            var restartNote = $"The Engine restarted (it last saved this at {Time(row.UpdatedAt)}).";
            var bytes = SizeOf(row.FilePath);
            var usable = bytes >= Math.Max(1, settings.RecordingMinFileBytes);
            var channel = await channels.FindAsync(row.ChannelId, ct).ConfigureAwait(false);
            var source = channel is null ? null : await sources.FindAsync(channel.SourceId, ct).ConfigureAwait(false);
            var address = channel?.StreamUrlProtected is { Length: > 0 } protectedAddress ? secrets.Decrypt(protectedAddress) : string.Empty;

            if (now < row.EndsAt && source is not null && address.Length > 0 && !string.IsNullOrWhiteSpace(row.FilePath)
                && await ReserveAsync(row, source, now).ConfigureAwait(false) is null)
            {
                // Still inside its time: carry on into the same file. The gap while the Engine was off is not recoverable, and the note says so.
                row.StatusNote = $"{restartNote} Recording carried on, so a gap of a few minutes may be missing.";
                row.Attempts++;
                row.UpdatedAt = now;
                await recordings.UpdateAsync(row, ct).ConfigureAwait(false);
                Launch(row, address, now);
                continue;
            }

            row.Status = usable ? LiveTvRecordingStatuses.Partial : LiveTvRecordingStatuses.Failed;
            row.StatusNote = usable
                ? $"{restartNote} The recording could not be carried on, so the end of this program may be missing. What was recorded is kept."
                : $"{restartNote} Nothing usable had been saved.";
            if (usable)
            {
                MoveToFinishedName(row);
                row.FileBytes = bytes;
            }
            else
            {
                DeleteLeftover(row.FilePath);
                row.FilePath = null;
                row.FileBytes = 0;
            }

            row.FinishedAt = now;
            row.UpdatedAt = now;
            await recordings.UpdateAsync(row, ct).ConfigureAwait(false);
        }
    }

    // ---- Handing files to the library ----

    private async Task HandOffPendingAsync(CancellationToken ct)
    {
        foreach (var row in await recordings.ListNotHandedToLibraryAsync(ct).ConfigureAwait(false))
        {
            await TryHandOffAsync(row, ct).ConfigureAwait(false);
        }
    }

    private async Task TryHandOffAsync(LiveTvRecording row, CancellationToken ct)
    {
        try
        {
            await handoff.HandOffAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("A finished recording could not be handed to the library ({Problem}); it will be tried again.", ex.GetType().Name);
        }
    }

    /// <summary>
    /// Keep last N (spec D6): recordings of a rule beyond the newest N are flagged with a plain note. The Engine does not delete library items by
    /// itself, so the note says to remove them in the library; nothing recorded is ever deleted here.
    /// </summary>
    private async Task NoteBeyondKeepLastAsync(Guid? ruleId, CancellationToken ct)
    {
        if (ruleId is not { } id || await recordings.FindRuleAsync(id, ct).ConfigureAwait(false) is not { KeepLast: { } keep })
        {
            return;
        }

        var finished = await recordings.ListRecordedForRuleAsync(id, ct).ConfigureAwait(false);
        foreach (var older in finished.Take(Math.Max(0, finished.Count - keep)).Where(recording => !(recording.StatusNote ?? string.Empty).Contains("keep-last", StringComparison.Ordinal)))
        {
            older.StatusNote = (older.StatusNote is { Length: > 0 } ? older.StatusNote + " " : string.Empty)
                + $"Beyond the keep-last {keep} limit of its rule. Remove it from the library to free the space; Library never deletes recordings by itself.";
            older.UpdatedAt = clock.GetUtcNow();
            await recordings.UpdateAsync(older, ct).ConfigureAwait(false);
        }
    }

    // ---- Small helpers ----

    private static long SizeOf(string? path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (IOException)
        {
            // The file is being written; the next look reads its size.
            return 0;
        }
    }

    private string LowSpaceNote(long free, LiveTvSettings settings) =>
        $"Not recorded: only {Gigabytes(free)} was free on the drive recordings are saved to, and new recordings pause below {Gigabytes(Bytes(settings.RecordingLowSpaceGigabytes))}. Nothing already recorded was deleted.";

    private static long Bytes(double gigabytes) => (long)(gigabytes * 1024 * 1024 * 1024);

    private static string Gigabytes(long bytes) => (bytes / 1024d / 1024d / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " GB";

    private static string Time(DateTimeOffset moment) => moment.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
}
