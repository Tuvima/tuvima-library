using System.Collections.Concurrent;
using System.Threading.Channels;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Authorization;
using MediaEngine.Domain.Playback;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

/// <summary>
/// The Engine's live list of what is being watched and prepared (playing-now spec D4). It lives in memory only: nothing is stored, and a
/// restart empties it (an encode cannot survive a restart anyway). Telemetry feeds the watching sessions, the packager and the offline
/// encode queue feed the encodes, and every encode owns a cancel handle so Stop ends it at once.
/// </summary>
public sealed class PlaybackActivityRegistry(TimeProvider clock)
{
    /// <summary>A playing player sends a heartbeat every few seconds; a playing session that has been silent this long is lost.</summary>
    internal static readonly TimeSpan PlayingStaleAfter = TimeSpan.FromSeconds(45);

    /// <summary>A player fetches stream pieces every few seconds, so a read this recent counts as someone watching.</summary>
    internal static readonly TimeSpan ReadFreshFor = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<Guid, EncodeEntry> _encodes = new();
    private readonly Channel<DeliveryInterval> _intervals = Channel.CreateBounded<DeliveryInterval>(
        new BoundedChannelOptions(4096) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private long _bytes;
    public void NoteBytes(long bytes) => Interlocked.Add(ref _bytes, bytes);
    internal long TakeBytes() => Interlocked.Exchange(ref _bytes, 0);
    internal ChannelReader<DeliveryInterval> Intervals => _intervals.Reader;
    internal string StateOf(WatchEntry watch) => _engineRecorded.ContainsKey(watch.PlayerSessionId) ? "starting" : watch.State;

    // No database calls or waits on the playback path. A marker keeps attempts with no forward motion visible.
    public void RecordInterval(PlaybackTelemetryTransition transition)
    {
        var session = transition.Session;
        if (transition.WasIgnored || (!transition.WasCreated && transition.CreditedSeconds <= 0)
            || session.AssetId is not { } asset || (session.Feature != AccountFeatureId.Watch && session.Feature != AccountFeatureId.Listen))
        {
            return;
        }

        var client = session.DeviceId ?? session.AuthoritySessionId;
        if (!_watches.TryGetValue(session.PlayerSessionId, out var watch))
        {
            _watches.TryGetValue(EngineWatchId(session.ProfileId, asset, client), out watch);
        }

        var method = watch is not null && watch.ProfileId == session.ProfileId && watch.AssetId == asset && watch.ClientId == client
            ? watch.ObservedMethod : null;
        var end = session.LastObservedAt.ToUnixTimeMilliseconds();
        var start = end - (long)Math.Round(transition.CreditedSeconds * 1000);
        _intervals.Writer.TryWrite(new DeliveryInterval(session.Id, start, end,
            start < end && session.PlayedDurationSeconds == transition.CreditedSeconds, method ?? "unknown"));
    }

    private readonly ConcurrentDictionary<Guid, WatchEntry> _watches = new();
    private readonly ConcurrentDictionary<Guid, long> _lastReadByAsset = new();
    private readonly ConcurrentDictionary<Guid, byte> _engineRecorded = new();

    private readonly ConcurrentDictionary<(Guid AssetId, Guid ProfileId), (string Name, long Ticks)> _versionNames = new();

    /// <summary>Raised after any change, so a listener can refresh. Never throws into the caller.</summary>
    public event Action? Changed;

    /// <summary>
    /// Which copy of a film this person's player was last sent ("Mobile", "High" or "Original"), so Playing now can name it (mobile-versions-of-films
    /// section 6c). Kept in memory only, like the rest of the list; a name nobody has asked for in a day is dropped.
    /// </summary>
    public void NoteVersion(Guid assetId, Guid profileId, string name)
    {
        var now = clock.GetUtcNow();
        _versionNames[(assetId, profileId)] = (name, now.UtcTicks);
        var stale = now.UtcTicks - TimeSpan.FromDays(1).Ticks;
        foreach (var pair in _versionNames.Where(pair => pair.Value.Ticks < stale))
        {
            _versionNames.TryRemove(pair.Key, out _);
        }
    }

    /// <summary>The version last named for this person's player on this film, or null when none was.</summary>
    public string? VersionNameOf(Guid assetId, Guid profileId) =>
        _versionNames.TryGetValue((assetId, profileId), out var noted) ? noted.Name : null;

    /// <summary>Starts tracking an encode (waiting for a slot until <see cref="EncodeEntry.WaitingForSlot"/> is cleared).</summary>
    public EncodeEntry BeginEncode(Guid id, string kind, Guid assetId, Func<Task> stop, string? quality = null, string? requestedBy = null, string? title = null)
    {
        var now = clock.GetUtcNow();
        var entry = new EncodeEntry(id, kind, assetId, stop, now) { WaitingForSlot = true, Quality = quality, RequestedBy = requestedBy, Title = title };
        _encodes[id] = entry;
        Changed?.Invoke();
        return entry;
    }

    public void EndEncode(Guid id)
    {
        if (_encodes.TryRemove(id, out _))
        {
            Changed?.Invoke();
        }
    }

    /// <summary>How long after a player says it closed its conversions keep running, in case the same player is only restarting the film.</summary>
    internal static readonly TimeSpan StopAfterClose = TimeSpan.FromSeconds(14);

    /// <summary>
    /// A viewer's player read a piece of the stream for this video. <paramref name="encodeId"/> names the conversion whose stream it was, so a
    /// leftover conversion of the same film that nobody reads is not kept alive by the one being watched (issue 1477).
    /// </summary>
    public void NoteRead(Guid assetId, Guid? encodeId = null, RequestAuthority? reader = null)
    {
        var now = clock.GetUtcNow();
        _lastReadByAsset[assetId] = now.UtcTicks;
        if (encodeId is { } readId && _encodes.TryGetValue(readId, out var read))
        {
            read.LastReadAt = now;
        }
        // Attribute only a real read from a known client. Two players in the same browser
        // can share an authority, in which case the read cannot identify a player.
        var client = reader?.DeviceId ?? reader?.SessionId;
        var matches = _watches.Values.Where(w => w.AssetId == assetId
            && (reader is null ? _engineRecorded.ContainsKey(w.PlayerSessionId)
                : w.ProfileId == reader.ActiveProfileId && w.ClientId == client)).Take(2).ToArray();
        if (matches is [var watch])
        {
            var updated = _engineRecorded.ContainsKey(watch.PlayerSessionId)
                ? watch with { State = PlaybackTelemetryStates.Playing, LastObservedAt = now }
                : watch;
            if (reader is not null)
            {
                var method = encodeId is null ? PlayingNowSteps.PlayingDirectly
                    : _encodes.TryGetValue(encodeId.Value, out var job) && job.Step != PlayingNowSteps.Preparing
                        ? job.Step : watch.PackageId == encodeId ? watch.ObservedMethod : null;
                updated = updated with { PackageId = encodeId, ReadDirectly = encodeId is null, ObservedMethod = method };
            }

            _watches.TryUpdate(watch.PlayerSessionId, updated, watch);
        }
    }

    /// <summary>
    /// A player asked again for a conversion that is not ready yet (it is waiting for a slot, or still preparing). A person looking at the
    /// waiting screen counts as watching, so their place in line is kept for as long as their player keeps asking (issue 1487).
    /// </summary>
    public void NoteInterest(Guid encodeId)
    {
        if (_encodes.TryGetValue(encodeId, out var wanted))
        {
            wanted.LastReadAt = clock.GetUtcNow();
        }
    }

    /// <summary>
    /// The Engine saw a player ask for this video's manifest. When that player's own session reports (telemetry) have not arrived, this keeps
    /// the person, device and title on the Playing now list anyway (issue: "Nobody watching" while a movie plays). The player's own report
    /// replaces it as soon as one arrives.
    /// </summary>
    public void ObserveEngineWatch(WatchEntry watch)
    {
        var duplicate = _watches.Values.Any(existing =>
            existing.AssetId == watch.AssetId && existing.ProfileId == watch.ProfileId && existing.ClientId == watch.ClientId
            && existing.PlayerSessionId != watch.PlayerSessionId && IsLive(existing, watch.LastObservedAt, TimeSpan.FromMinutes(5)));
        if (duplicate)
        {
            return;
        }

        _engineRecorded[watch.PlayerSessionId] = 0;
        _watches[watch.PlayerSessionId] = watch;
        Changed?.Invoke();
    }

    /// <summary>The key an Engine-recorded session uses: keep separate devices of the same profile distinct.</summary>
    public static Guid EngineWatchId(Guid profileId, Guid assetId, Guid? clientId = null) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"engine-watch:{profileId:N}:{assetId:N}:{clientId:N}")));

    /// <summary>A player session was seen (or changed state). The newest facts replace the old ones.</summary>
    public void ObserveWatch(WatchEntry watch)
    {
        var engineId = EngineWatchId(watch.ProfileId, watch.AssetId, watch.ClientId);
        if (engineId != watch.PlayerSessionId && _engineRecorded.TryRemove(engineId, out _)
            && _watches.TryRemove(engineId, out var fallback))
        {
            watch = watch with { PackageId = fallback.PackageId, ReadDirectly = fallback.ReadDirectly, ObservedMethod = fallback.ObservedMethod };
        }

        // A heartbeat changes position and state. Keep delivery evidence until the next read or asset change.
        _watches.AddOrUpdate(watch.PlayerSessionId, watch, (_, previous) =>
            previous.AssetId == watch.AssetId && previous.ProfileId == watch.ProfileId && previous.ClientId == watch.ClientId
                ? watch with { PackageId = previous.PackageId, ReadDirectly = previous.ReadDirectly, ObservedMethod = previous.ObservedMethod }
                : watch);
        Changed?.Invoke();
    }

    /// <summary>
    /// A player session ended (stopped, closed, replaced). When that was the last session on the film, its conversions are marked as closed:
    /// they stop a few seconds later unless a player reads them again (the same player restarting the film), instead of running on for the
    /// whole grace period (issue 1477).
    /// </summary>
    public void CloseWatch(Guid playerSessionId)
    {
        _engineRecorded.TryRemove(playerSessionId, out _);
        if (_watches.TryRemove(playerSessionId, out var closed))
        {
            var now = clock.GetUtcNow();
            if (!_watches.Values.Any(other => other.AssetId == closed.AssetId))
            {
                _lastReadByAsset.TryRemove(closed.AssetId, out _);
                foreach (var encode in _encodes.Values)
                {
                    if (encode.Kind == PlayingNowKinds.PlaybackEncode && encode.AssetId == closed.AssetId)
                    {
                        encode.LastReadAt = null;
                        encode.ViewerClosedAt = now;
                    }
                }
            }

            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Drop the closing client's sessions without removing a different device on the same profile.
    /// </summary>
    public void ClosePlayersOf(Guid profileId, Guid assetId, Guid? clientId = null)
    {
        foreach (var watch in _watches.Values)
        {
            if (watch.ProfileId == profileId && watch.AssetId == assetId && watch.ClientId == clientId)
            {
                _engineRecorded.TryRemove(watch.PlayerSessionId, out _);
                _watches.TryRemove(watch.PlayerSessionId, out _);
            }
        }

        if (!_watches.Values.Any(other => other.AssetId == assetId))
        {
            var now = clock.GetUtcNow();
            _lastReadByAsset.TryRemove(assetId, out _);
            foreach (var encode in _encodes.Values)
            {
                if (encode.Kind == PlayingNowKinds.PlaybackEncode && encode.AssetId == assetId && encode.ViewerClosedAt is null)
                {
                    encode.LastReadAt = null;
                    encode.ViewerClosedAt = now;
                }
            }
        }

        Changed?.Invoke();
    }

    public IReadOnlyList<EncodeEntry> Encodes => [.. _encodes.Values];

    public IReadOnlyList<WatchEntry> Watches => [.. _watches.Values];

    /// <summary>True while a player is playing this video, is paused within the allowed time, or has just read its stream.</summary>
    public bool HasViewer(Guid assetId, DateTimeOffset now, TimeSpan pausedFor)
    {
        if (_lastReadByAsset.TryGetValue(assetId, out var ticks) && now - new DateTimeOffset(ticks, TimeSpan.Zero) < ReadFreshFor)
        {
            return true;
        }

        foreach (var watch in _watches.Values)
        {
            if (watch.AssetId == assetId && IsLive(watch, now, pausedFor))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True while somebody is watching this conversion: its own stream was read (or asked for) just now, or a player is open on the film
    /// and this is the conversion that player used last. With two conversions of one film and one viewer, only the one being read counts;
    /// the other is a leftover (an abandoned jump, an earlier method) and stops after the grace period.
    /// </summary>
    public bool HasViewer(EncodeEntry encode, DateTimeOffset now, TimeSpan pausedFor)
    {
        if (encode.LastReadAt is { } read && now - read < ReadFreshFor)
        {
            return true;
        }

        var live = _watches.Values.Where(w => w.AssetId == encode.AssetId && IsLive(w, now, pausedFor)).ToArray();
        if (live.Any(w => w.PackageId == encode.Id))
        {
            return true;
        }

        var viewers = live.Count(w => w.PackageId is null && !w.ReadDirectly);
        if (viewers == 0)
        {
            return false;
        }

        // One conversion is kept per open player: the ones used most recently.
        var used = encode.LastReadAt ?? encode.StartedAt;
        var newer = _encodes.Values.Count(other => other.Id != encode.Id && other.Kind == PlayingNowKinds.PlaybackEncode
            && other.AssetId == encode.AssetId && !other.IsStopping && (other.LastReadAt ?? other.StartedAt) > used
            && !live.Any(w => w.PackageId == other.Id)
            // A conversion nobody ever read is a leftover once it is no longer brand new: it does not take a viewer's place.
            && (other.LastReadAt is not null || now - other.StartedAt < ReadFreshFor));
        return newer < viewers;
    }

    /// <summary>How many players are open on this film, counting any that paused within the last day (the longest paused allowance).</summary>
    public int OpenPlayers(Guid assetId, DateTimeOffset now) =>
        _watches.Values.Count(watch => watch.AssetId == assetId && IsLive(watch, now, TimeSpan.FromDays(1)));

    /// <summary>Whether a session still counts as watching: playing within a short silence, or paused within the paused allowance.</summary>
    public static bool IsLive(WatchEntry watch, DateTimeOffset now, TimeSpan pausedFor) =>
        watch.State == PlaybackTelemetryStates.Paused
            ? now - watch.LastObservedAt < pausedFor
            : watch.State == PlaybackTelemetryStates.Playing && now - watch.LastObservedAt < PlayingStaleAfter;

    /// <summary>
    /// Updates who is watching each playback encode and returns the ones whose last viewer left more than the grace period ago
    /// (D6). An encode starts with its start time as the last viewer time, so a player that is still opening is given the grace period.
    /// </summary>
    public IReadOnlyList<EncodeEntry> Evaluate(DateTimeOffset now, TimeSpan grace, TimeSpan pausedFor)
    {
        var due = new List<EncodeEntry>();
        foreach (var encode in _encodes.Values)
        {
            if (encode.Kind != PlayingNowKinds.PlaybackEncode)
            {
                continue;
            }

            if (encode.ViewerClosedAt is { } closedAt)
            {
                // The film's last player closed. Requests that were already on their way when it closed (a piece of the stream, one more
                // progress report) arrive a moment later and must not bring the conversion back to life: only a read or a report that
                // comes clearly after the close means someone opened the film again (issue 1477).
                if (ReopenedAfter(encode, closedAt, now, pausedFor))
                {
                    encode.LastViewerAt = now;
                    encode.ViewerClosedAt = null;
                }
                else if (!encode.IsStopping && now - closedAt >= StopAfterClose)
                {
                    due.Add(encode);
                }

                continue;
            }

            if (HasViewer(encode, now, pausedFor))
            {
                encode.LastViewerAt = now;
            }
            else if (PlayerWentSilent(encode, now))
            {
                // A player that was playing stopped reporting and stopped reading (the tab was closed, the device went to sleep): that is a
                // close nobody announced, so the conversion stops a few seconds from now instead of running out the whole grace period.
                encode.ViewerClosedAt = now;
            }
            else if (!encode.IsStopping && now - encode.LastViewerAt >= grace)
            {
                due.Add(encode);
            }
        }

        return due;
    }

    /// <summary>How long after a close a read or a report still counts as one that was already on its way.</summary>
    internal static readonly TimeSpan InFlightAfterClose = TimeSpan.FromSeconds(3);

    private bool ReopenedAfter(EncodeEntry encode, DateTimeOffset closedAt, DateTimeOffset now, TimeSpan pausedFor)
    {
        var after = closedAt + InFlightAfterClose;
        if (encode.LastReadAt is { } read && read > after && now - read < ReadFreshFor)
        {
            return true;
        }

        return _watches.Values.Any(watch => watch.AssetId == encode.AssetId && watch.LastObservedAt > after && IsLive(watch, now, pausedFor));
    }

    /// <summary>
    /// True when this film's only players were playing and have gone quiet: no report within the playing silence and no read of this
    /// conversion. A paused player is different: it keeps its paused allowance.
    /// </summary>
    private bool PlayerWentSilent(EncodeEntry encode, DateTimeOffset now)
    {
        var any = false;
        foreach (var watch in _watches.Values)
        {
            if (watch.AssetId != encode.AssetId)
            {
                continue;
            }

            // A player that was last heard from before this conversion began is not this conversion's viewer.
            if (watch.LastObservedAt < encode.StartedAt)
            {
                continue;
            }

            if (watch.State != PlaybackTelemetryStates.Playing || now - watch.LastObservedAt < PlayingStaleAfter)
            {
                return false;
            }

            any = true;
        }

        return any;
    }

    /// <summary>
    /// When another title is waiting for an encode slot, the running encodes nobody is watching that have been idle for at least
    /// <paramref name="idleFor"/>, longest idle first, at most one per waiting title. Giving up an unwatched encode early keeps a new
    /// title from waiting out the full grace period (issue 1081); segments already finished stay on disk.
    /// </summary>
    public IReadOnlyList<EncodeEntry> PreemptableForWaiting(DateTimeOffset now, TimeSpan pausedFor, TimeSpan idleFor)
    {
        var waiting = _encodes.Values.Count(e => e.Kind == PlayingNowKinds.PlaybackEncode && e.WaitingForSlot && !e.IsStopping);
        if (waiting == 0)
        {
            return [];
        }

        return [.. _encodes.Values
            .Where(e => e.Kind == PlayingNowKinds.PlaybackEncode && !e.WaitingForSlot && !e.IsStopping
                && !HasViewer(e, now, pausedFor) && now - e.LastViewerAt >= idleFor)
            .OrderBy(e => e.LastViewerAt)
            .Take(waiting)];
    }

    internal static IEnumerable<WatchEntry> Affected(EncodeEntry job, IEnumerable<WatchEntry> live) =>
        live.Where(w => job.Kind == PlayingNowKinds.PlaybackEncode && w.AssetId == job.AssetId
            && !w.ReadDirectly && (w.PackageId is null || w.PackageId == job.Id));

    internal static string StopToken(EncodeEntry job, IEnumerable<WatchEntry> affected, bool watched)
    {
        var ids = string.Join(",", affected.Select(w => w.PlayerSessionId).Order());
        var value = $"{job.Id:N}/{job.StartedAt.UtcTicks}/{watched}/{ids}";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
    }

    public async Task<bool> StopCheckedAsync(Guid id, string? token, TimeSpan pausedFor)
    {
        if (!_encodes.TryGetValue(id, out var job) || job.IsStopping)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var affected = Affected(job, Watches.Where(w => IsLive(w, now, pausedFor)));
        var watched = job.Kind == PlayingNowKinds.PlaybackEncode && HasViewer(job, now, pausedFor);
        if (token != StopToken(job, affected, watched))
        {
            return false;
        }

        await StopEntryAsync(job).ConfigureAwait(false);
        return true;
    }

    /// <summary>Stops one encode. False when it is not tracked (already finished or stopped).</summary>
    public async Task<bool> StopAsync(Guid id)
    {
        if (!_encodes.TryGetValue(id, out var entry))
        {
            return false;
        }

        await StopEntryAsync(entry).ConfigureAwait(false);
        return true;
    }

    internal async Task StopEntryAsync(EncodeEntry entry)
    {
        entry.IsStopping = true;
        await entry.Stop().ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>Stops every playback encode nobody is watching. Offline copies are never touched.</summary>
    public async Task<int> StopUnwatchedAsync(TimeSpan pausedFor)
    {
        var now = clock.GetUtcNow();
        var stopped = 0;
        foreach (var encode in _encodes.Values)
        {
            if (encode.Kind == PlayingNowKinds.PlaybackEncode && !encode.IsStopping && !HasViewer(encode, now, pausedFor))
            {
                await StopEntryAsync(encode).ConfigureAwait(false);
                stopped++;
            }
        }

        return stopped;
    }

    internal void RaiseChanged() => Changed?.Invoke();
}

/// <summary>One encode being prepared or waiting. Written by the packager, read by the list.</summary>
public sealed class EncodeEntry(Guid id, string kind, Guid assetId, Func<Task> stop, DateTimeOffset startedAt)
{
    public Guid Id { get; } = id;
    public string Kind { get; } = kind;
    public Guid AssetId { get; } = assetId;
    public Func<Task> Stop { get; } = stop;
    public DateTimeOffset StartedAt { get; } = startedAt;
    public DateTimeOffset LastViewerAt { get; internal set; } = startedAt;

    /// <summary>When a player last read this conversion's own stream, or asked for it while it was not ready; null when never (or since its player closed).</summary>
    public DateTimeOffset? LastReadAt { get; internal set; }

    /// <summary>When the last player on this film said it closed; cleared as soon as someone watches again.</summary>
    public DateTimeOffset? ViewerClosedAt { get; internal set; }
    public volatile bool WaitingForSlot;
    public volatile bool IsStopping;
    public string? Source { get; set; }
    public string? Target { get; set; }
    public string? Reason { get; set; }
    public string? Encoder { get; set; }
    public string Step { get; set; } = PlayingNowSteps.Preparing;
    public string RanOn { get; set; } = PlaybackEncodePlaces.Processor;
    public string? Heaviness { get; set; }

    /// <summary>"Processor" or "Graphics card" while this encode also converts HDR colours to SDR; null when it does not.</summary>
    public string? ToneMapRanOn { get; set; }
    public string? Quality { get; init; }
    public string? RequestedBy { get; init; }
    public string? Title { get; init; }

    /// <summary>How much is prepared (0 to 100), or null; read each time the list is built.</summary>
    public Func<int?>? Percent { get; set; }
}

/// <summary>What the Engine knows about one open player session, captured when it opened.</summary>
public sealed record WatchEntry(
    Guid PlayerSessionId,
    Guid AssetId,
    Guid AccountId,
    Guid ProfileId,
    Guid? DeviceId,
    string? DeviceName,
    string Title,
    string? Subtitle,
    string? CoverUrl,
    bool IsVault,
    string State,
    double PositionSeconds,
    double? DurationSeconds,
    DateTimeOffset StartedAt,
    DateTimeOffset LastObservedAt)
{
    // Paired device or browser session. Never expose the authority session id to the Dashboard.
    public Guid? ClientId { get; init; }
    public Guid? PackageId { get; init; }
    public string? ObservedMethod { get; init; }
    public string? Client { get; init; }
    public string? Connection { get; init; }
    public bool ReadDirectly { get; init; }
}
