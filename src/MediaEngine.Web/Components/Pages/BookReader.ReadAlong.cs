using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Playback;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Components.Pages;

public partial class BookReader
{
    private bool _hasLocalVoice, _speaking;
    private CancellationTokenSource? _readAlong;

    [JSInvokable]
    public void OnReaderVoice(bool available, bool speaking)
    {
        if (_disposed || _disposing)
        {
            return;
        }

        _hasLocalVoice = available;
        _speaking = speaking;
        StateHasChanged();
    }

    private async Task SpeakPageAsync()
    {
        if (_module == null || !_hasLocalVoice || _readAlong != null)
        {
            return;
        }

        var start = !_speaking;
        try
        {
            _speaking = await _module.InvokeAsync<bool>("speakVisible", start);
            if (_speaking)
            {
                await ClosePanelAsync();
            }
            else if (start)
            {
                ShowNotice(L["ReadAlong_Unavailable"]);
            }
        }
        catch (JSException) { _speaking = false; ShowNotice(L["ReadAlong_Unavailable"]); }
    }

    private Task ToggleReadAlongAsync()
    {
        if (_readAlong is { } current)
        {
            current.Cancel();
            return Task.CompletedTask;
        }
        return !_speaking && _syncPreview is { Audio: not null, Match.Anchor.IsSentence: true }
            ? ConfirmSwitchAsync(_syncPreview, readAlong: true) : Task.CompletedTask;
    }

    internal static ReadingSyncAnchorDto? ActiveSentence(IEnumerable<ReadingSyncMatchDto> matches, Guid book,
        Guid audio, double seconds)
    {
        var at = seconds * 1000;
        var candidate = matches.Where(m => m.BookId == book && m.AudioId == audio && m.Anchor.IsSentence &&
            m.Anchor.StartMs <= at && at < m.Anchor.EndMs).Select(m => m.Anchor).Distinct().Take(2).ToArray();
        return candidate.Length == 1 ? candidate[0] : null;
    }

    private async Task FollowNarrationAsync(PlaybackSessionController player, Guid profile, ReadingSyncMatchDto match,
        ReadingSyncMatchDto[] matches, CancellationTokenSource stop)
    {
        var refreshed = Environment.TickCount64;
        ReadingSyncAnchorDto? shown = null;
        long expires = 0;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            while (await timer.WaitForNextTickAsync(stop.Token) && !_disposing && !_disposed && !_removed &&
                   _module is { } module && profile == PreferencesAccessor.ActiveProfileId && AssetId == match.BookId)
            {
                if (Environment.TickCount64 - refreshed > 15000)
                {
                    matches = await Api.GetReadingSyncMatchesAsync(match.BookId, stop.Token);
                    refreshed = Environment.TickCount64;
                    if (profile != PreferencesAccessor.ActiveProfileId || stop.IsCancellationRequested)
                    {
                        return;
                    }
                }
                var state = player.CreateSnapshot();
                if (state.ProfileId != profile || state.Queue.ElementAtOrDefault(state.CurrentIndex)?.AssetId != match.AudioId)
                {
                    return;
                }

                var anchor = state.IsPlaying && state.PlaybackRate > 0
                    ? ActiveSentence(matches, match.BookId, match.AudioId, state.CurrentTimeSeconds) : null;
                if (anchor == null || _latestCfi == null)
                {
                    if (shown != null)
                    {
                        await module.InvokeVoidAsync("clearNarration");
                    }

                    shown = null;
                    continue;
                }
                if (anchor == shown && expires > Environment.TickCount64)
                {
                    continue;
                }

                var left = (anchor.EndMs - state.CurrentTimeSeconds * 1000) / state.PlaybackRate;
                if (left < 50)
                {
                    continue;
                }

                shown = anchor;
                var duration = Math.Min(1000, left);
                expires = Environment.TickCount64 + (long)duration;
                await module.InvokeVoidAsync("flashSentence", stop.Token, anchor, _latestCfi, duration);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or JSException or HttpRequestException or InvalidOperationException) { }
        finally
        {
            if (_readAlong == stop)
            {
                _readAlong = null;
                if (!_disposed && !_disposing)
                {
                    await CallScriptAsync("clearNarration");
                    StateHasChanged();
                }
            }
            stop.Dispose();
        }
    }
}
