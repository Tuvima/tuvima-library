using System.Collections.Concurrent;
using System.Diagnostics;
using MediaEngine.Contracts.LiveTv;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Configuration;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using MediaEngine.Domain.Services;
using MediaEngine.Storage.LiveTv;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Live viewing (spec live-tv-and-dvr WP3): starts a channel as a live stream through the playback decision ladder, keeps its pieces so a viewer
/// can pause and rewind back to when they tuned in, and ends it, freeing the tuner. A start takes one stream of the channel's source and is
/// refused with a plain sentence naming what is using the streams when there is none (D7, D12). Streams are held in memory only: after an Engine
/// restart a viewer simply tunes in again.
/// </summary>
public sealed class LiveStreamService(
    LiveTvChannelRepository channels,
    LiveTvSourceRepository sources,
    LiveTvGuideRepository guide,
    LiveTvRecordingRepository recordings,
    LiveTvRecordingPermissions permissions,
    ISecretStore secrets,
    LiveTvTunerLedger ledger,
    ILiveStreamProbe probe,
    ILiveStreamPackager packager,
    IConfigurationLoader configuration,
    AssetPathService paths,
    TimeProvider clock,
    ILogger<LiveStreamService> logger)
{
    private readonly ConcurrentDictionary<Guid, LiveStreamSession> _sessions = new();

    /// <summary>Where the pieces of live streams are written. Emptied at start-up: a stream never outlives the Engine.</summary>
    public string Root => Path.Combine(paths.DataRoot, "live-tv", "streams");

    /// <summary>
    /// Starts <paramref name="channelId"/> for the caller. <paramref name="decide"/> is the ladder: it is given what the stream holds (or null when it
    /// could not be read in time) and answers how to make it for this player. A caller who is already watching the channel gets that stream back.
    /// </summary>
    public async Task<LiveTvStreamDto> StartAsync(
        LiveTvCaller caller, Guid channelId, Func<MediaProbeResult?, LiveStreamPlan> decide, CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        var page = await channels.ListAsync(new LiveTvChannelQuery { ChannelIds = [channelId], WatchableOnly = true, Limit = 1 }, ct).ConfigureAwait(false);
        var channel = page.Items.FirstOrDefault()
            ?? throw new LiveTvRefusedException(LiveTvRefusal.NotFound, "That channel is not available to watch.");
        var source = await sources.FindAsync(channel.SourceId, ct).ConfigureAwait(false)
            ?? throw new LiveTvRefusedException(LiveTvRefusal.NotFound, "That channel's source was not found.");

        var existing = _sessions.Values.FirstOrDefault(session => session.Owner.ProfileId == caller.ProfileId && session.ChannelId == channelId && !session.IsOver);
        if (existing is not null)
        {
            existing.Touch(clock.GetUtcNow());
            return await DescribeAsync(existing, caller, ct).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        var onNow = await guide.FindOnAtAsync(channelId, now, ct).ConfigureAwait(false);
        if (onNow is not null && !caller.AllowsContentRating(onNow.ContentRating))
        {
            throw new LiveTvRefusedException(LiveTvRefusal.Forbidden, "What is on this channel is rated above this profile's limit.");
        }

        var address = string.IsNullOrWhiteSpace(channel.StreamUrlProtected) ? string.Empty : secrets.Decrypt(channel.StreamUrlProtected);
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new LiveTvRefusedException(
                LiveTvRefusal.Unavailable, "This channel's address cannot be read on this computer. Refresh the source to read the channel list again.");
        }

        var sessionId = Guid.NewGuid();
        var use = new TunerUse(sessionId, TunerUseKind.Live, source.Id, channel.DisplayName, null, caller.ProfileId, caller.DisplayName, now);
        if (!ledger.TryReserve(source, use, out var busy))
        {
            throw new LiveTvBusyException(busy!);
        }

        var session = new LiveStreamSession(sessionId, channelId, channel.DisplayName, source.Id, caller, now, Path.Combine(Root, sessionId.ToString("N")));
        _sessions[sessionId] = session;
        try
        {
            var found = await probe.ProbeAsync(address, TimeSpan.FromSeconds(Math.Max(1, settings.LiveProbeTimeoutSeconds)), ct).ConfigureAwait(false);
            var plan = decide(found);
            session.Plan = plan;
            Directory.CreateDirectory(session.Directory);
            var segmentSeconds = Math.Max(1, settings.LiveSegmentSeconds);
            var run = new LiveStreamRun(address, plan, session.Directory, segmentSeconds, ListSegments(settings, segmentSeconds));
            session.Run = Task.Run(() => RunPackagerAsync(session, run), CancellationToken.None);
            await WaitForFirstPieceAsync(session, TimeSpan.FromSeconds(Math.Max(1, settings.LiveStartTimeoutSeconds)), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not LiveTvRefusedException)
        {
            // Only the kind of problem is logged: its text can name the channel's address, which can hold a login.
            logger.LogWarning("A live stream could not be started ({Problem}).", ex.GetType().Name);
            await EndAsync(session, LiveTvStreamStates.Failed, "The channel did not start. Check the antenna or the provider and try again.").ConfigureAwait(false);
            throw new LiveTvRefusedException(LiveTvRefusal.Unavailable, session.EndedReason!);
        }
        catch
        {
            await EndAsync(session, LiveTvStreamStates.Failed, "The start was cancelled.").ConfigureAwait(false);
            throw;
        }

        if (session.IsOver)
        {
            throw new LiveTvRefusedException(LiveTvRefusal.Unavailable, session.EndedReason ?? "The channel did not start.");
        }

        return await DescribeAsync(session, caller, ct).ConfigureAwait(false);
    }

    /// <summary>The stream as the caller sees it, or null when it does not exist or is not theirs (an administrator sees any).</summary>
    public async Task<LiveTvStreamDto?> GetAsync(Guid sessionId, LiveTvCaller caller, CancellationToken ct)
    {
        if (!TryGet(sessionId, caller, out var session))
        {
            return null;
        }

        session!.Touch(clock.GetUtcNow());
        return await DescribeAsync(session, caller, ct).ConfigureAwait(false);
    }

    /// <summary>A player says it is still there (paused, for instance), so the stream is not ended as idle. False when it is not the caller's or is over.</summary>
    public bool KeepAlive(Guid sessionId, LiveTvCaller caller)
    {
        if (!TryGet(sessionId, caller, out var session) || session!.IsOver)
        {
            return false;
        }

        session.Touch(clock.GetUtcNow());
        return true;
    }

    /// <summary>Ends a stream the caller owns (an administrator may end any). False when there is none such.</summary>
    public async Task<bool> StopAsync(Guid sessionId, LiveTvCaller caller, CancellationToken ct)
    {
        if (!TryGet(sessionId, caller, out var session))
        {
            return false;
        }

        ct.ThrowIfCancellationRequested();
        await EndAsync(session!, LiveTvStreamStates.Ended, "You stopped watching.").ConfigureAwait(false);
        return true;
    }

    /// <summary>True when the profile owns the stream or is an administrator. Used before a piece is served.</summary>
    public bool CanAccess(Guid sessionId, LiveTvCaller caller) => TryGet(sessionId, caller, out _);

    /// <summary>
    /// Opens one file of a running stream (the playlist or a piece) for reading, and counts it as the viewer being there. Only files the packager
    /// wrote are served; anything that climbs out of the stream's folder is refused.
    /// </summary>
    public FileStream? OpenResource(Guid sessionId, string resourcePath)
    {
        if (!_sessions.TryGetValue(sessionId, out var session) || session.State != LiveTvStreamStates.Live)
        {
            return null;
        }

        var normalized = (resourcePath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0 || normalized.Split('/').Any(part => part is ".." or "." || part.Length == 0)
            || Path.GetExtension(normalized).ToLowerInvariant() is not (".m3u8" or ".ts" or ".m4s" or ".mp4"))
        {
            return null;
        }

        var root = Path.GetFullPath(session.Directory);
        var path = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return null;
        }

        session.Touch(clock.GetUtcNow());
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException)
        {
            // A piece the packager just removed from the end of the window: the player asks again for the next one.
            return null;
        }
    }

    /// <summary>Every enabled source with what is using its streams now, for the tuner status and the "stop one" choice (spec D7, D12).</summary>
    public async Task<IReadOnlyList<(LiveTvSource Source, IReadOnlyList<TunerUse> InUse)>> TunerStatusAsync(CancellationToken ct) =>
        [.. (await sources.ListAsync(ct).ConfigureAwait(false)).Select(source => (source, ledger.InUse(source.Id)))];

    /// <summary>The streams of a source that are running now, for the "tuners busy" list.</summary>
    public IReadOnlyList<Guid> RunningFor(Guid sourceId) =>
        [.. _sessions.Values.Where(session => session.SourceId == sourceId && !session.IsOver).Select(session => session.Id)];

    /// <summary>
    /// Ends the most recently started streams of a source to give streams to scheduled recordings (a recording is never dropped, spec D7). Each
    /// viewer's stream says so in plain words. Returns how many were ended.
    /// </summary>
    public async Task<int> EndForRecordingAsync(Guid sourceId, int count, string recordingTitle)
    {
        var ended = 0;
        foreach (var session in _sessions.Values.Where(session => session.SourceId == sourceId && !session.IsOver).OrderByDescending(session => session.TunedInAt).Take(count).ToList())
        {
            await EndAsync(session, LiveTvStreamStates.Ended, $"Live TV stopped because a scheduled recording of {recordingTitle} needed the tuner.").ConfigureAwait(false);
            ended++;
        }

        return ended;
    }

    /// <summary>Ends streams nobody has asked about for the idle time, giving their tuners back.</summary>
    public async Task<int> EndIdleAsync()
    {
        var idle = TimeSpan.FromMinutes(Math.Max(1, configuration.LoadLiveTv().LiveIdleMinutes));
        var now = clock.GetUtcNow();
        var ended = 0;
        foreach (var session in _sessions.Values.Where(session => !session.IsOver && now - session.LastTouched > idle).ToList())
        {
            await EndAsync(session, LiveTvStreamStates.Ended,
                $"Live TV stopped after {(int)idle.TotalMinutes} minutes with nobody watching, so the tuner was freed. Tune in again to continue.").ConfigureAwait(false);
            ended++;
        }

        // A stream goes on through the program that follows, so a profile with a content limit is checked again at every look (spec D10): a stream
        // never carries a program rated above the limit.
        foreach (var session in _sessions.Values.Where(session => !session.IsOver && session.Owner.AllowsRating is not null).ToList())
        {
            var onNow = await guide.FindOnAtAsync(session.ChannelId, now, CancellationToken.None).ConfigureAwait(false);
            if (onNow is not null && !session.Owner.AllowsContentRating(onNow.ContentRating))
            {
                await EndAsync(session, LiveTvStreamStates.Ended, "Live TV stopped because the program that is on now is rated above this profile's limit.").ConfigureAwait(false);
                ended++;
            }
        }

        // A finished stream is kept a short while so its player can read why it ended, then forgotten.
        foreach (var session in _sessions.Values.Where(session => session.IsOver && now - session.LastTouched > TimeSpan.FromMinutes(10)).ToList())
        {
            _sessions.TryRemove(session.Id, out _);
        }

        return ended;
    }

    /// <summary>Ends every stream (the Engine is stopping).</summary>
    public async Task EndAllAsync()
    {
        foreach (var session in _sessions.Values.Where(session => !session.IsOver).ToList())
        {
            await EndAsync(session, LiveTvStreamStates.Ended, "The Engine stopped.").ConfigureAwait(false);
        }
    }

    /// <summary>Removes pieces left by streams of an earlier run. Called once at start-up.</summary>
    public void RemoveLeftovers()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Pieces of earlier live streams could not be removed ({Problem}).", ex.GetType().Name);
        }
    }

    private bool TryGet(Guid sessionId, LiveTvCaller caller, out LiveStreamSession? session)
    {
        session = null;
        if (!_sessions.TryGetValue(sessionId, out var found) || (found.Owner.ProfileId != caller.ProfileId && !caller.IsAdministrator))
        {
            return false;
        }

        session = found;
        return true;
    }

    private static int ListSegments(LiveTvSettings settings, int segmentSeconds) =>
        Math.Max(6, settings.LiveBufferMinutes * 60 / segmentSeconds);

    private async Task RunPackagerAsync(LiveStreamSession session, LiveStreamRun run)
    {
        LiveStreamEnd end;
        try
        {
            end = await packager.RunAsync(run, session.Stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            end = new LiveStreamEnd(true, null);
        }
        catch (Exception ex)
        {
            // The run's own failure: only the kind of problem is logged, because its text can name the stream's address.
            logger.LogWarning("A live stream stopped unexpectedly ({Problem}).", ex.GetType().Name);
            end = new LiveStreamEnd(false, "The stream stopped unexpectedly.");
        }

        if (session.Stop.IsCancellationRequested)
        {
            return;
        }

        var neverStarted = session.State == LiveTvStreamStates.Starting;
        await EndAsync(
            session,
            neverStarted ? LiveTvStreamStates.Failed : LiveTvStreamStates.Ended,
            neverStarted
                ? "The channel did not start. Check the antenna or the provider and try again."
                : "The channel stopped sending, so Live TV ended. Tune in again to continue.",
            waitForRun: false).ConfigureAwait(false);
        if (end.Detail is { Length: > 0 } detail)
        {
            logger.LogInformation("A live stream ended: {Detail}", detail);
        }
    }

    private async Task WaitForFirstPieceAsync(LiveStreamSession session, TimeSpan timeout, CancellationToken ct)
    {
        var waited = Stopwatch.StartNew();
        while (!session.IsOver)
        {
            if (HasFirstPiece(session.Directory))
            {
                session.MarkLive();
                return;
            }

            if (waited.Elapsed >= timeout)
            {
                await EndAsync(session, LiveTvStreamStates.Failed, "The channel did not start in time. Check the antenna or the provider and try again.").ConfigureAwait(false);
                return;
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    private static bool HasFirstPiece(string directory)
    {
        var playlist = Path.Combine(directory, ILiveStreamPackager.PlaylistName);
        if (!File.Exists(playlist))
        {
            return false;
        }

        try
        {
            return File.ReadLines(playlist).Any(line => line.Length > 0 && line[0] != '#' && File.Exists(Path.Combine(directory, Path.GetFileName(line.Trim()))));
        }
        catch (IOException)
        {
            // The packager is rewriting the playlist right now; the next look finds it.
            return false;
        }
    }

    private async Task EndAsync(LiveStreamSession session, string state, string reason, bool waitForRun = true)
    {
        if (!session.End(state, reason))
        {
            return;
        }

        session.Touch(clock.GetUtcNow());
        await session.Stop.CancelAsync().ConfigureAwait(false);
        if (waitForRun && session.Run is { } run)
        {
            // The packager stops quickly once told to; a run that does not is left to finish by itself rather than holding the caller.
            await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        ledger.Release(session.Id);
        DeleteDirectory(session.Directory);
    }

    private void DeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The pieces of a finished live stream could not be removed ({Problem}).", ex.GetType().Name);
        }
    }

    private async Task<LiveTvStreamDto> DescribeAsync(LiveStreamSession session, LiveTvCaller caller, CancellationToken ct)
    {
        var settings = configuration.LoadLiveTv();
        var now = clock.GetUtcNow();
        var rows = await guide.ListNowAndNextAsync([session.ChannelId], now, ct).ConfigureAwait(false);
        var origin = rows.Any(row => row.Origin == LiveTvGuideOrigins.Tuner) ? LiveTvGuideOrigins.Tuner : LiveTvGuideOrigins.Xmltv;
        var ordered = rows.Where(row => row.Origin == origin).OrderBy(row => row.StartsAt).ToList();
        var current = ordered.FirstOrDefault(row => row.StartsAt <= now);
        var next = current is null ? ordered.FirstOrDefault() : ordered.Skip(1).FirstOrDefault();

        var maxRewind = settings.LiveBufferMinutes * 60d;
        var elapsed = Math.Max(0, (now - session.TunedInAt).TotalSeconds);
        var live = session.State == LiveTvStreamStates.Live;
        var running = await recordings.ListByStatusAsync([LiveTvRecordingStatuses.Recording], ct).ConfigureAwait(false);
        var path = session.Plan?.Path;
        if (path is not null)
        {
            path = session.State switch
            {
                LiveTvStreamStates.Live => path with { Phase = PlaybackPathPhases.Ready, WaitingLabel = string.Empty },
                LiveTvStreamStates.Starting => path with { Phase = PlaybackPathPhases.Working },
                _ => path with { Phase = PlaybackPathPhases.Failed, FailureDetail = session.EndedReason },
            };
        }

        return new LiveTvStreamDto
        {
            Id = session.Id,
            ChannelId = session.ChannelId,
            ChannelName = session.ChannelName,
            State = session.State,
            IsLive = live,
            TunedInAt = session.TunedInAt,
            BufferedSeconds = live ? Math.Min(elapsed, maxRewind) : 0,
            MaxRewindSeconds = maxRewind,
            PlaybackPath = path,
            Now = current is null ? null : ToProgram(current),
            Next = next is null ? null : ToProgram(next),
            CanRecord = await permissions.CanRecordAsync(caller, ct).ConfigureAwait(false),
            IsRecording = running.Any(recording => recording.ChannelId == session.ChannelId),
            EndedReason = session.EndedReason,
        };
    }

    internal static LiveTvProgramDto ToProgram(LiveTvGuideEntry entry) => new()
    {
        Title = entry.Title,
        Subtitle = entry.Subtitle,
        Description = entry.Description,
        Category = entry.Category,
        ContentRating = entry.ContentRating,
        SeasonNumber = entry.SeasonNumber,
        EpisodeNumber = entry.EpisodeNumber,
        StartsAt = entry.StartsAt,
        EndsAt = entry.EndsAt,
        Origin = entry.Origin,
    };
}
