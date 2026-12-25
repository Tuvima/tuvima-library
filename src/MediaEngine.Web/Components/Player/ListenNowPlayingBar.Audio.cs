using System.Text.Json;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Enums;
using MediaEngine.Domain.Services;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Components.Shared;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.MediaTiles;
using MediaEngine.Web.Services.Navigation;
using MediaEngine.Web.Services.Playback;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Components.Player;

public partial class ListenNowPlayingBar
{
    // The native audio element: keeping it in step with the session (source, volume, mute, rate, position, play and pause) and reading its events back.

    private (Guid? Current, Guid? Next, bool IsAlbum, double? TrackGain, double? AlbumGain) _lastSound;

    private async Task SyncAudioAsync()
    {
        var browserStreamUrl = Playback.CurrentBrowserStreamUrl;
        var targetPositionSeconds = Playback.CurrentTimeSeconds;
        var targetPlaybackRate = Playback.PlaybackRate;
        var hasAppliedStartVersion = _lastAppliedStartVersion >= 0;
        var startVersionChanged = hasAppliedStartVersion
            && _lastAppliedStartVersion != Playback.PlaybackStartVersion;
        if (!hasAppliedStartVersion || startVersionChanged)
        {
            _lastAppliedStartVersion = Playback.PlaybackStartVersion;
            _lastSeekedStreamUrl = null;
            _lastSeekedPositionSeconds = null;
            _lastAppliedPlayingState = null;
        }

        await PrepareAudioSourceAsync();

        var current = Playback.IsMusicMode ? Playback.CurrentItem : null;
        var next = current is null ? null : Playback.UpcomingQueue.FirstOrDefault();
        var manifest = current?.Manifest;
        var album = current?.AlbumWorkId is { } id && !Playback.ShuffleEnabled &&
            Playback.Queue.Count > 1 && Playback.Queue.All(item => item.AlbumWorkId == id);
        var sound = (current?.AssetId, next?.AssetId, album, manifest?.TrackGainDb, manifest?.AlbumGainDb);
        if (sound != _lastSound || startVersionChanged)
        {
            await JS.InvokeVoidAsync("listenPlayback.musicSound", _audioRef, current is not null,
                manifest?.TrackGainDb, manifest?.AlbumGainDb, album,
                next?.AssetId is { } asset && asset != current?.AssetId ? $"/engine-stream/{asset:D}" : null);
            _lastSound = sound;
        }

        if (_lastAppliedVolume != Playback.Volume)
        {
            await JS.InvokeVoidAsync("listenPlayback.setVolume", _audioRef, Playback.Volume);
            _lastAppliedVolume = Playback.Volume;
        }

        if (_lastAppliedMuteState != Playback.IsMuted)
        {
            await JS.InvokeVoidAsync("listenPlayback.setMuted", _audioRef, Playback.IsMuted);
            _lastAppliedMuteState = Playback.IsMuted;
        }

        if (!_lastAppliedPlaybackRate.HasValue || Math.Abs(_lastAppliedPlaybackRate.Value - targetPlaybackRate) >= 0.01d)
        {
            await JS.InvokeVoidAsync("listenPlayback.setPlaybackRate", _audioRef, targetPlaybackRate);
            _lastAppliedPlaybackRate = targetPlaybackRate;
        }

        var streamChanged = !string.Equals(_lastSeekedStreamUrl, browserStreamUrl, StringComparison.Ordinal);
        var shouldSeek = targetPositionSeconds > 0 && streamChanged
            || startVersionChanged;
        if (shouldSeek)
        {
            await JS.InvokeVoidAsync("listenPlayback.seekAudio", _audioRef, targetPositionSeconds);
            _lastSeekedStreamUrl = browserStreamUrl;
            _lastSeekedPositionSeconds = targetPositionSeconds;
        }

        if (_lastAppliedPlayingState != Playback.IsPlaying)
        {
            if (Playback.IsPlaying)
            {
                if (Playback.IsAudiobookMode
                    && Playback.SleepTimerState.Mode != AudiobookSleepTimerModes.Off
                    && !IsSleepTimerBindingCurrent(Playback.SleepTimerState, browserStreamUrl))
                {
                    return;
                }

                var started = await JS.InvokeAsync<bool>("listenPlayback.playAudio", _audioRef);
                if (!started)
                {
                    await HandleStartFailureAsync();
                }
            }
            else
            {
                await JS.InvokeVoidAsync("listenPlayback.pauseAudio", _audioRef);
            }

            _lastAppliedPlayingState = Playback.IsPlaying;
        }
    }

    private async Task HandleAudioMetricsChangedAsync()
    {
        var rateSelectionVersion = Playback.PlaybackRateSelectionVersion;
        var state = await JS.InvokeAsync<AudioMetrics>("listenPlayback.readAudioState", _audioRef);
        await ApplyAudioMetricsAsync(state, rateSelectionVersion);
    }

    [JSInvokable]
    public Task HandleObservedAudioState(AudioMetrics state) =>
        ApplyAudioMetricsAsync(state, expectedRateSelectionVersion: null);

    private async Task ApplyAudioMetricsAsync(AudioMetrics state, long? expectedRateSelectionVersion)
    {
        if (Playback.IsVideoMode)
        {
            return;
        }

        Playback.UpdateTransportState(
            currentTimeSeconds: state.CurrentTime,
            durationSeconds: state.Duration,
            isPlaying: state.Paused && Playback.Phase == PlaybackPhase.Loading ? null : !state.Paused,
            volume: state.Volume,
            isMuted: state.Muted,
            playbackRate: state.PlaybackRate,
            expectedPlaybackRateSelectionVersion: expectedRateSelectionVersion);
        ObserveNarration(state);
        await Playback.ReportHeartbeatAsync();
    }

    private CancellationTokenSource? _audioPrediction;
    private (Guid Audio, Guid Profile, double Seconds, long At)? _lastSample;
    private long _nextSample;

    private void ObserveNarration(AudioMetrics state)
    {
        if (_disposed || !Playback.IsAudiobookMode || Playback.CurrentItem?.AssetId is not Guid audio ||
            PlaybackPreferences.ActiveProfileId is not Guid profile || !double.IsFinite(state.CurrentTime) || state.CurrentTime < 0)
        {
            _audioPrediction?.Cancel();
            _lastSample = null;
            return;
        }

        var now = Environment.TickCount64;
        var previous = _lastSample;
        _lastSample = (audio, profile, state.CurrentTime, now);
        if (previous is not { } last || audio != last.Audio || profile != last.Profile ||
            Math.Abs(state.CurrentTime - last.Seconds - (now - last.At) * state.PlaybackRate / 1000) > 3)
        {
            _audioPrediction?.Cancel();
            _nextSample = now + 1800;
            return;
        }
        if (state.Paused || state.CurrentTime <= last.Seconds || now < _nextSample || _audioPrediction != null ||
            Services.GetService<IEngineApiClient>() is not { } api)
        {
            return;
        }
        // Slow inference already incurs a proportional rest in the Engine.
        // Avoid submitting a new hint faster than that budget can serve it.
        _nextSample = now + Math.Max(12000, api.ReadingSyncLeadMs * 3 / 4);
        var position = ReadingSyncTransfer.PredictionPosition((long)(state.CurrentTime * 1000),
            state.Duration, state.PlaybackRate, api.ReadingSyncLeadMs);
        _ = PrepareNarrationAsync(api, audio, profile, position);
    }

    private async Task PrepareNarrationAsync(IEngineApiClient api, Guid audio, Guid profile, long position)
    {
        using var stop = new CancellationTokenSource();
        _audioPrediction = stop;
        try
        {
            if (await api.PredictReadingSyncAsync(audio, new(profile, position, null, null), stop.Token) &&
                !stop.IsCancellationRequested && !_disposed)
            {
                Services.GetService<ReadingSyncTransfer>()?.NotifyPrepared(profile, audio);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException) { }
        finally
        {
            _audioPrediction = null;
        }
    }

    private async Task PrepareAudioSourceAsync()
    {
        var browserStreamUrl = Playback.CurrentBrowserStreamUrl;
        if (string.IsNullOrWhiteSpace(browserStreamUrl)
            || string.Equals(_lastAppliedStreamUrl, browserStreamUrl, StringComparison.Ordinal))
        {
            return;
        }

        _lastAppliedStreamUrl = browserStreamUrl;
        _lastSeekedStreamUrl = null;
        _lastSeekedPositionSeconds = null;
        _lastAppliedPlayingState = null;
        await JS.InvokeVoidAsync("listenPlayback.ensureAudioSource", _audioRef, browserStreamUrl);
    }

    private async Task HandleAudioStarted()
    {
        if (Playback.IsVideoMode)
        {
            return;
        }

        Playback.MarkPlaybackStarted();
        await Playback.ReportHeartbeatAsync(force: true);
    }

    private async Task HandleAudioPaused()
    {
        if (Playback.IsVideoMode || Playback.Phase == PlaybackPhase.Loading)
        {
            return;
        }

        Playback.UpdateTransportState(isPlaying: false);
        await Playback.ReportHeartbeatAsync(force: true);
    }

    private async Task HandleAudioErrorAsync()
    {
        if (Playback.IsVideoMode)
        {
            return;
        }

        // Pressing Next swaps the source: the old one is aborted or cleared, and the element reports that as an error for a moment. That is not
        // a track that failed, so no red text is shown for it (issue 1257). A real failure still is.
        try
        {
            var state = await JS.InvokeAsync<AudioErrorState>("listenPlayback.audioErrorState", _audioRef);
            if (state.Code == MediaErrorAborted || !state.HasSource)
            {
                return;
            }
        }
        catch (JSException)
        {
            // The browser could not say what happened: treat it as a real failure below.
        }
        catch (JSDisconnectedException)
        {
            // The page is closing (the browser is gone): nothing to show.
            return;
        }
        catch (InvalidOperationException)
        {
            // The page is closing (no browser to ask): nothing to show.
            return;
        }

        Playback.MarkCurrentFailed("This audio source failed to load or play.");
    }

    private const int MediaErrorAborted = 1;

    private sealed record AudioErrorState(
        [property: System.Text.Json.Serialization.JsonPropertyName("code")] int Code,
        [property: System.Text.Json.Serialization.JsonPropertyName("hasSource")] bool HasSource);
}
