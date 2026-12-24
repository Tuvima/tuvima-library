using System.Text.Json;
using MediaEngine.AI.Configuration;
using MediaEngine.AI.Infrastructure;
using MediaEngine.Contracts.Ai;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Enums;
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
    internal bool Ready => !Paused && settings.ReadingSyncSpeechEnabled && settings.AudioPackEnabled &&
        inventory.GetState(AiModelRole.Audio) is AiModelState.Ready or AiModelState.Loaded;

    internal bool MayCheck(bool inWindow) => Ready && (!settings.ReadingSyncMaintenanceOnly || inWindow);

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
            progress.Total, progress.Checked, progress.Matched, progress.Deferred, running);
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
        store.Results(book, audio).SelectMany(json => JsonSerializer.Deserialize<ReadingSyncAnchorDto[]>(json) ?? []).ToArray();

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
