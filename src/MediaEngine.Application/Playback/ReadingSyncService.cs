using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;
using MediaEngine.Storage;
using MediaEngine.Storage.Playback;

namespace MediaEngine.Application.Playback;

public sealed class ReadingSyncService(ReadingSyncRepository store, AiSettings settings, ModelInventory inventory)
{
    private readonly SemaphoreSlim _commands = new(1, 1);
    private int _busy;
    private volatile bool _checking;
    internal volatile bool WaitingForResources;
    internal bool Paused => settings.ReadingSyncPaused;
    internal bool Ready => !Paused && settings.ReadingSyncSpeechEnabled && settings.AudioPackEnabled && inventory.AudioReady;

    internal bool MayCheck(bool inWindow) => Ready && (!settings.ReadingSyncMaintenanceOnly || inWindow);

    // Only one speculative excerpt can be outstanding across the server.
    // No user activity is persisted in the alignment queue.
    internal sealed record Prediction(SyncPair Pair, long Position, long? Target, CancellationToken Token)
    {
        internal volatile bool Released;
        internal TaskCompletionSource<bool> Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal ReadingSyncVisits Visits { get; } = new();
    private Prediction? _hint;
    private long _nextHint;
    private long _nextIdle;
    private int _speechMs;

    // Single writer (the alignment worker). Smooth brief spikes, including
    // cold model loads. No identifiers or timing history survive a restart.
    internal void RecordSpeechTime(long elapsedMs)
    {
        var sample = (int)Math.Clamp(elapsedMs, 1, 7500);
        var prior = _speechMs;
        Volatile.Write(ref _speechMs, prior == 0 ? sample : (3 * prior + sample) / 4);
    }

    // Budget inference, twice that time for rest, and one more inference
    // interval for scheduling jitter. At normal speed, snapping to the eight-second
    // spacing of the two manual checks lets quick switches reuse their clips.
    public int PredictionLeadMs =>
        Math.Clamp((4 * Volatile.Read(ref _speechMs) + 1000 + 4000) / 8000 * 8000, 8000, 30000);

    internal bool MayPredict(bool inWindow) => settings.ReadingSyncPredictionEnabled && MayCheck(inWindow);

    // Avoid materializing the caller's entire catalogue for a disabled or busy worker.
    public bool AcceptingHints => settings.ReadingSyncPredictionEnabled && Ready &&
        Volatile.Read(ref _hint) == null && Volatile.Read(ref _nextHint) - Environment.TickCount64 <= 8000;

    public async Task<bool> PredictAsync(Guid asset, ReadingSyncHint hint, IReadOnlySet<Guid> visible,
        bool inWindow, WorkSignal signals, CancellationToken ct)
    {
        if (!AcceptingHints || !MayPredict(inWindow) || !visible.Contains(asset))
        {
            return false;
        }

        var pairs = store.PairsFor(asset).Where(p => visible.Contains(p.BookId) && visible.Contains(p.AudioId)).ToArray();
        SyncPair? pair;
        long position;
        long? target = null;
        if (hint is { PositionMs: >= 0, SpineIndex: null, Word: null })
        {
            pair = pairs.Length == 1 && pairs[0].AudioId == asset ? pairs[0] : null;
            position = hint.PositionMs.Value;
            if (pair == null || position > long.MaxValue - 8000)
            {
                return false;
            }
            // The player leaves eight seconds before the projected playhead.
            target = position + 8000;
            Visits.Visit(pair, target.Value, Environment.TickCount64);
        }
        else if (hint is { PositionMs: null, SpineIndex: >= 0, Word: >= 0 })
        {
            var section = pairs.Where(p => p.BookId == asset)
                .SelectMany(p => Read(asset, p.AudioId)
                    .Where(a => a.SpineIndex == hint.SpineIndex)
                    .Select(a => new ReadingSyncMatchDto(asset, p.AudioId, Guid.Empty, a))).ToArray();
            var covered = section.FirstOrDefault(m => m.Anchor.IsSentence &&
                m.Anchor.FirstWord <= hint.Word && m.Anchor.LastWord >= hint.Word);
            if (covered != null)
            {
                if (section.All(m => m.AudioId == covered.AudioId))
                {
                    Visits.Visit(pairs.Single(p => p.AudioId == covered.AudioId), covered.Anchor.StartMs, Environment.TickCount64);
                }
                return false;
            }
            if (ReadingSyncHint.Estimate(section, hint.Word.Value) is not { } estimate)
            {
                return false;
            }
            pair = pairs.Single(p => p.AudioId == estimate.Audio);
            position = estimate.Position;
            Visits.Visit(pair, position, Environment.TickCount64);
        }
        else
        {
            return false;
        }
        if (pair == null || Candidate(pair, position, target) == null)
        {
            return false;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(TimeSpan.FromSeconds(25));
        var request = new Prediction(pair, position, target, lifetime.Token);
        if (Interlocked.CompareExchange(ref _hint, request, null) != null)
        {
            return false;
        }
        try
        {
            // A settled page sends one hint. Reserve the single slot through a short
            // cooldown, but never expose it to a worker waking for unrelated work.
            var remaining = Volatile.Read(ref _nextHint) - Environment.TickCount64;
            if (remaining > 0)
            {
                if (remaining > 8000)
                {
                    return false;
                }
                await Task.WhenAny(request.Completed.Task, Task.Delay((int)remaining, lifetime.Token)).ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                if (request.Completed.Task.IsCompleted || !MayPredict(inWindow))
                {
                    return false;
                }
            }
            request.Released = true;
            signals.Raise(WorkSignalKeys.ReadingSync);
            return await request.Completed.Task.WaitAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            Interlocked.CompareExchange(ref _hint, null, request);
        }
    }

    internal SyncTask? Candidate(SyncPair pair, long position, long? target)
    {
        var task = store.Prediction(pair, position);
        // Never suppress a page search on the strength of an interpolated time.
        if (task == null || target == null)
        {
            return task;
        }
        var at = Math.Min(target.Value, task.DurationMs - 1);
        return ReadingSyncCoverage.Read(store.Nearby(pair, at))
            .Any(a => a.IsSentence && a.StartMs <= at && at < a.EndMs) ? null : task;
    }

    internal bool HintPending => Volatile.Read(ref _hint) != null;

    internal SyncTask? IdleCheck(long now)
    {
        if (!MayPredict(true) || HintPending || now < _nextIdle || now < Volatile.Read(ref _nextHint) ||
            Visits.Take(now) is not { } visit)
        {
            return null;
        }
        foreach (var offset in new[] { 0, 16000, -16000 })
        {
            var target = visit.Center + offset;
            if (target >= 0 && Candidate(visit.Pair, Math.Max(0, target - 8000), target) is { } job &&
                target < job.DurationMs)
            {
                _nextIdle = now + 60000;
                return job;
            }
        }
        return null;
    }

    internal Prediction? WaitingPrediction => Volatile.Read(ref _hint) is { Released: true } request ? request : null;

    internal void EndPrediction(Prediction request, long started, bool success)
    {
        // Slow hardware gets a proportionally longer rest between predictions.
        var now = Environment.TickCount64;
        Volatile.Write(ref _nextHint, now + Math.Max(5000, (now - started) * 2));
        request.Completed.TrySetResult(success);
    }

    // Reserve before selection so an old worker cannot repopulate a cleared cache.
    internal bool TryBegin() => Interlocked.CompareExchange(ref _busy, 1, 0) == 0;

    internal void MarkChecking(bool checking) => _checking = checking;

    internal void End()
    {
        _checking = false;
        Volatile.Write(ref _busy, 0);
    }

    public async Task<bool> ChangeAsync(string action, Func<string, bool> saveSetting, WorkSignal signals, CancellationToken ct)
    {
        await _commands.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (action == "clear")
            {
                if (!Paused || !TryBegin())
                {
                    return false;
                }

                try
                {
                    await store.ClearAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    End();
                }
            }
            else if (!saveSetting(action))
            {
                return false;
            }

            if (!Ready || !settings.ReadingSyncPredictionEnabled)
            {
                Visits.Clear();
                Volatile.Read(ref _hint)?.Completed.TrySetResult(false);
            }
            signals.Raise(WorkSignalKeys.ReadingSync);
            return true;
        }
        finally
        {
            _commands.Release();
        }
    }

    public ReadingSyncStatus Status(string window, TimeOnly now, bool ffmpeg)
    {
        var progress = store.Progress();
        var running = Volatile.Read(ref _busy) != 0;
        var inWindow = ReadingSyncSchedule.InWindow(window, now);
        var state = true switch
        {
            _ when Paused => running ? "stopping" : "paused",
            _ when running => _checking ? "checking" : "preparing",
            _ when progress.Files == 0 => "empty",
            _ when progress.Unprepared > 0 && !ffmpeg => "ffmpeg",
            _ when progress.Unprepared > 0 && WaitingForResources => "busy",
            _ when progress.Unprepared > 0 && progress.Deferred == 0 => "preparing",
            _ when progress.Checked == progress.Total && progress.Deferred == 0 => "complete",
            _ when !settings.ReadingSyncSpeechEnabled => "off",
            _ when !settings.AudioPackEnabled => "pack",
            _ when !Ready => "model",
            _ when !ffmpeg => "ffmpeg",
            _ when progress.Total > progress.Checked && !inWindow && (settings.ReadingSyncMaintenanceOnly || progress.Total - progress.Checked == progress.Bulk) => "scheduled",
            _ when WaitingForResources => "busy",
            _ when progress.Deferred > 0 => "retry",
            _ => "queued"
        };
        return new(settings.ReadingSyncSpeechEnabled, settings.AudioPackEnabled, Paused,
            settings.ReadingSyncMaintenanceOnly, window, state, progress.Files, progress.Unprepared,
            progress.Total, progress.Checked, progress.Matched, progress.Deferred, running)
        {
            PredictionEnabled = settings.ReadingSyncPredictionEnabled,
        };
    }

    public IEnumerable<ReadingSyncMatchDto> Matches(Guid asset, IReadOnlyDictionary<Guid, Guid> visible)
    {
        foreach (var pair in store.PairsFor(asset))
        {
            if (!visible.ContainsKey(pair.BookId) || !visible.TryGetValue(pair.AudioId, out var work))
            {
                continue;
            }

            foreach (var hit in Read(pair.BookId, pair.AudioId))
            {
                yield return new(pair.BookId, pair.AudioId, work, hit);
            }
        }
    }

    public ReadingSyncAnchorDto[] Read(Guid book, Guid audio) =>
        ReadingSyncCoverage.Read(store.Results(book, audio));

    public IReadOnlyList<ReadingChapterLabelDto> ChapterLabels(Guid asset, IReadOnlySet<Guid> visible)
    {
        if (!visible.Contains(asset))
        {
            return [];
        }

        var labels = new List<ReadingChapterLabelDto>();
        foreach (var row in store.HeadingRows(asset))
        {
            if (!visible.Contains(row.Audio) || (row.Book is Guid book && !visible.Contains(book)))
            {
                continue;
            }

            labels.Add(new(row.Audio, row.Marker, row.StartMs, row.Title));
        }
        return labels;
    }

    public ReadingSyncTargetDto? Target(Guid audio, IReadOnlySet<Guid> visible, long? position)
    {
        if (!Ready || !visible.Contains(audio) || position < 0)
        {
            return null;
        }
        var pairs = store.PairsFor(audio).Where(p => p.AudioId == audio && visible.Contains(p.BookId)).ToArray();
        return pairs.Length == 1
            ? new(pairs[0].BookId, position is long at && store.Pending(pairs[0].BookId, audio, at))
            : null;
    }

    public async Task<bool> RequestAsync(Guid book, Guid audio, long position, CancellationToken ct)
    {
        if (!Ready || position < 0)
        {
            return false;
        }

        return await store.RequestAsync(book, audio, position, ct).ConfigureAwait(false);
    }
}
