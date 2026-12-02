using System.Globalization;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Formatting;
using MediaEngine.Web.Services.Playback;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Components.Player;

/// <summary>
/// The player conveniences of the video player (spec player-conveniences): this show's language and subtitle look, the subtitle timing nudge,
/// the person's own track names, and automatic skipping with Undo. The Engine keeps every choice for the profile and serves it; this part only
/// asks for it, applies it to the playing video and sends a change back.
/// </summary>
public partial class VideoPlaybackHost
{
    // What the Engine says about this person and this file (null until it answers, or when it cannot be reached: the player then behaves as it did before).
    private PlaybackConveniencesDto? _conveniences;
    private bool _conveniencesBusy;
    private string? _syncMessage;
    private bool _styleThisShowOnly;
    private readonly AutoSkipSession _autoSkip = new();

    /// <summary>How long the "Skipping" notice shows, with Undo, before an automatic skip jumps (D4).</summary>
    private TimeSpan AutoSkipNotice => TimeSpan.FromSeconds(Math.Clamp(_conveniences?.AutoSkipNoticeSeconds ?? 2, 1, 10));

    private Guid? ConveniencesAssetId => Playback.CurrentItem?.AssetId;

    /// <summary>The profile's language and look with this show's own choice laid over them (D1, D2), and the answer kept for the rest of the player.</summary>
    private async Task<SubtitleLanguageSettingsDto?> LoadEffectiveSubtitlesAsync(Guid assetId, SubtitleLanguageSettingsDto? profile, CancellationToken ct)
    {
        _conveniences = await ApiClient.GetPlaybackConveniencesAsync(assetId, ct);
        _styleThisShowOnly = _conveniences?.StyleIsShowOnly == true;
        return PlayerConvenienceRules.Effective(profile, _conveniences);
    }

    private void ResetConveniences()
    {
        _conveniences = null;
        _conveniencesBusy = false;
        _syncMessage = null;
        _styleThisShowOnly = false;
        _autoSkip.Reset();
    }

    /// <summary>The nudge in milliseconds, added to a subtitle address so the browser reads it again after a change.</summary>
    private string SubtitleOffsetStamp => ((int)Math.Round((_conveniences?.SubtitleOffsetSeconds ?? 0) * 1000)).ToString(CultureInfo.InvariantCulture);

    private AudioSubtitlesConveniencesState? ConveniencesState
    {
        get
        {
            if (_conveniences is null || ConveniencesAssetId is null)
            {
                return null;
            }

            var textTracks = CaptionChoicesForSync();
            return new AudioSubtitlesConveniencesState
            {
                CanUseForShow = _conveniences.ShowId is not null,
                ShowChoiceSaved = _conveniences.ShowChoiceSaved,
                HasSubtitles = textTracks.Count > 0,
                OffsetSeconds = _conveniences.SubtitleOffsetSeconds,
                CanSync = textTracks.Count > 1 && _captionTracks.Any(track => track.Selected),
                SyncMessage = _syncMessage,
                Busy = _conveniencesBusy,
                RenameTargets = RenameTargets(),
                UseForShowChanged = EventCallback.Factory.Create<bool>(this, UseForShowAsync),
                OnNudge = EventCallback.Factory.Create<int>(this, NudgeAsync),
                OnResetNudge = EventCallback.Factory.Create(this, ResetNudgeAsync),
                OnSync = EventCallback.Factory.Create(this, SyncAsync),
                OnRename = EventCallback.Factory.Create<TrackRename>(this, RenameAsync),
            };
        }
    }

    /// <summary>The engine keys (<c>s:3</c>, <c>t:en</c>) of the text subtitles the Engine can line up, in the list's order.</summary>
    private List<string> CaptionChoicesForSync() => SubtitleTracks
        .Where(track => !track.IsPicture && !string.IsNullOrWhiteSpace(track.Key))
        .Select(track => track.Key!)
        .ToList();

    private IReadOnlyList<TrackRenameTarget> RenameTargets()
    {
        var targets = new List<TrackRenameTarget>();
        foreach (var track in AudioTracks.Where(track => !string.IsNullOrWhiteSpace(track.Key)))
        {
            targets.Add(new TrackRenameTarget(PlaybackTrackKinds.Audio, track.Key!, track.CustomName ?? track.PlainName ?? track.DisplayName ?? track.Key!, !string.IsNullOrWhiteSpace(track.CustomName)));
        }

        foreach (var track in SubtitleTracks.Where(track => !string.IsNullOrWhiteSpace(track.Key)))
        {
            targets.Add(new TrackRenameTarget(PlaybackTrackKinds.Subtitle, track.Key!, track.CustomName ?? track.PlainName ?? track.DisplayName ?? track.Key!, !string.IsNullOrWhiteSpace(track.CustomName)));
        }

        return targets;
    }

    /// <summary>"Use for this show": the audio and subtitle language playing now become this show's choice (on), or the show goes back to the profile's own (off).</summary>
    private async Task UseForShowAsync(bool on)
    {
        if (ConveniencesAssetId is not { } assetId || _conveniencesBusy)
        {
            return;
        }
        _conveniencesBusy = true;
        try
        {
            if (on)
            {
                var saved = await ApiClient.SaveShowPlaybackChoiceAsync(assetId, new SaveShowPlaybackChoiceRequest
                {
                    AudioLanguage = PlayingAudioLanguage(),
                    SubtitleLanguage = PlayingSubtitleLanguage(),
                    Style = _styleThisShowOnly ? PlayerConvenienceRules.StyleOf(_profileSubtitles ?? new SubtitleLanguageSettingsDto()) : null,
                }, _lifetimeCancellation.Token);
                if (saved is null)
                {
                    _trackNotice = L["VideoPlaybackHost_AudioCanTBeSwitched"].Value;
                }
            }
            else
            {
                await ApiClient.ClearShowPlaybackChoiceAsync(assetId, _lifetimeCancellation.Token);
                _styleThisShowOnly = false;
            }

            await RefreshConveniencesAsync(assetId);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _conveniencesBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    // The language of the audio track that is playing (the one the viewer chose, else the file's default), as a plain English name.
    private string? PlayingAudioLanguage()
    {
        if (AudioTracks.Count == 0)
        {
            return null;
        }
        var index = _selectedAudioTrackIndex ?? TrackDefaults.AudioTrackIndex ?? Math.Max(0, AudioTracks.ToList().FindIndex(track => track.IsDefault));
        var track = AudioTracks[Math.Clamp(index, 0, AudioTracks.Count - 1)];
        return DisplayFormat.FormatLanguageName(track.Language);
    }

    // The language of the subtitle that is showing, or "off" when none is.
    private string? PlayingSubtitleLanguage()
    {
        if (_burnedSubtitleStream is not null)
        {
            return null;
        }
        var selected = _captionTracks.FirstOrDefault(track => track.Selected);
        if (selected is null)
        {
            return "off";
        }
        return DisplayFormat.FormatLanguageName(CaptionLanguage(selected.Key) ?? selected.Language);
    }

    private async Task RefreshConveniencesAsync(Guid assetId)
    {
        var fresh = await ApiClient.GetPlaybackConveniencesAsync(assetId, _lifetimeCancellation.Token);
        if (fresh is null || ConveniencesAssetId != assetId)
        {
            return;
        }
        _conveniences = fresh;
        _styleThisShowOnly = fresh.StyleIsShowOnly;
        // The profile's own settings stay as loaded; the show's choice is laid over them again.
        _profileSubtitles = PlayerConvenienceRules.Effective(_profileSettings?.Subtitles ?? _profileSubtitles, fresh);
    }

    /// <summary>A step of 0.1 second earlier (-1) or later (+1) for this file's subtitles (D3).</summary>
    private async Task NudgeAsync(int steps)
    {
        if (_conveniences is null)
        {
            return;
        }
        await SaveOffsetAsync(PlayerConvenienceRules.Nudge(_conveniences.SubtitleOffsetSeconds, steps));
    }

    private Task ResetNudgeAsync() => SaveOffsetAsync(0);

    private async Task SaveOffsetAsync(double seconds)
    {
        if (ConveniencesAssetId is not { } assetId || _conveniences is null || _conveniencesBusy)
        {
            return;
        }
        _conveniencesBusy = true;
        _syncMessage = null;
        try
        {
            var saved = await ApiClient.SetSubtitleOffsetAsync(assetId, seconds, _lifetimeCancellation.Token);
            if (saved is not null && ConveniencesAssetId == assetId)
            {
                // The subtitle addresses carry the nudge, so the browser reads the moved lines again.
                _conveniences = RefreshedWithOffset(_conveniences, saved.OffsetSeconds);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _conveniencesBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    private static PlaybackConveniencesDto RefreshedWithOffset(PlaybackConveniencesDto current, double seconds) => new()
    {
        AssetId = current.AssetId,
        ShowId = current.ShowId,
        AudioLanguage = current.AudioLanguage,
        SubtitleLanguage = current.SubtitleLanguage,
        LanguageSource = current.LanguageSource,
        ShowChoiceSaved = current.ShowChoiceSaved,
        Style = current.Style,
        StyleIsShowOnly = current.StyleIsShowOnly,
        SubtitleOffsetSeconds = seconds,
        AutoSkip = current.AutoSkip,
        AutoSkipNoticeSeconds = current.AutoSkipNoticeSeconds,
        TrackNames = current.TrackNames,
    };

    /// <summary>Lines the showing subtitle up against another text subtitle of the file; says plainly when it cannot (D3).</summary>
    private async Task SyncAsync()
    {
        if (ConveniencesAssetId is not { } assetId || _conveniences is null || _conveniencesBusy)
        {
            return;
        }
        var selected = _captionTracks.FirstOrDefault(track => track.Selected);
        var target = selected is null ? null : EngineKeyOf(selected.Key);
        var reference = CaptionChoicesForSync().FirstOrDefault(key => key != target);
        if (target is null || reference is null)
        {
            _syncMessage = L["AudioSubtitles_SyncNeedsTwo"].Value;
            await InvokeAsync(StateHasChanged);
            return;
        }

        _conveniencesBusy = true;
        try
        {
            var result = await ApiClient.SyncSubtitlesAsync(assetId, new SubtitleSyncRequest { Track = target, ReferenceTrack = reference }, _lifetimeCancellation.Token);
            _syncMessage = result?.Message ?? L["AudioSubtitles_SyncNeedsTwo"].Value;
            if (result is { Synced: true } && ConveniencesAssetId == assetId && _conveniences is not null)
            {
                _conveniences = RefreshedWithOffset(_conveniences, result.OffsetSeconds);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _conveniencesBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    // The Engine's key for a track the browser reports as "manifest:3" or "managed:{id}": the manifest track's own key, or none for a managed one.
    private string? EngineKeyOf(string captionKey)
    {
        if (captionKey.StartsWith("manifest:", StringComparison.Ordinal) && int.TryParse(captionKey[9..], out var index))
        {
            return SubtitleTracks.FirstOrDefault(track => track.Index == index)?.Key;
        }

        return captionKey.StartsWith("managed:", StringComparison.Ordinal) && CaptionLanguage(captionKey) is { } language ? $"t:{language}" : null;
    }

    private async Task RenameAsync(TrackRename rename)
    {
        if (ConveniencesAssetId is not { } assetId || _conveniencesBusy)
        {
            return;
        }
        _conveniencesBusy = true;
        try
        {
            if (await ApiClient.SetPlaybackTrackNameAsync(assetId, new SetTrackNameRequest { Kind = rename.Kind, Key = rename.Key, Name = rename.Name }, _lifetimeCancellation.Token))
            {
                await ReloadManifestNamesAsync(assetId);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _conveniencesBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task ReloadManifestNamesAsync(Guid assetId)
    {
        // Only the words change; the stream the viewer is watching is left exactly as it is.
        if (ConveniencesAssetId == assetId)
        {
            await Playback.RefreshTrackNamesAsync(assetId, _lifetimeCancellation.Token);
        }
    }

    /// <summary>"This show only" for the subtitle look: on keeps the look being used as this show's own, off puts the profile's look back (D2).</summary>
    private async Task ChangeStyleThisShowOnlyAsync(bool on)
    {
        if (ConveniencesAssetId is not { } assetId || _conveniences is null || _conveniencesBusy)
        {
            return;
        }
        _conveniencesBusy = true;
        try
        {
            _styleThisShowOnly = on;
            if (on)
            {
                // The look being used now becomes this show's own; the profile's own look stays as it was.
                _profileSubtitles = PlayerConvenienceRules.Clone(_profileSubtitles ?? new SubtitleLanguageSettingsDto());
                await SaveShowStyleAsync(assetId, PlayerConvenienceRules.StyleOf(_profileSubtitles));
            }
            else
            {
                await SaveShowStyleAsync(assetId, null);
            }

            await RefreshConveniencesAsync(assetId);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _conveniencesBusy = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    // Saves (or removes) this show's own look while keeping whatever languages the show already has.
    private async Task SaveShowStyleAsync(Guid assetId, SubtitleStyleDto? style)
    {
        var current = _conveniences;
        var audio = current is { ShowChoiceSaved: true, LanguageSource: PlaybackChoiceSources.Show } ? current.AudioLanguage : null;
        var subtitle = current is { ShowChoiceSaved: true, LanguageSource: PlaybackChoiceSources.Show } ? current.SubtitleLanguage : null;
        if (style is null && audio is null && subtitle is null)
        {
            if (current?.ShowChoiceSaved == true)
            {
                await ApiClient.ClearShowPlaybackChoiceAsync(assetId, _lifetimeCancellation.Token);
            }
            return;
        }

        await ApiClient.SaveShowPlaybackChoiceAsync(assetId, new SaveShowPlaybackChoiceRequest { AudioLanguage = audio, SubtitleLanguage = subtitle, Style = style }, _lifetimeCancellation.Token);
    }

    // ---- Automatic skipping (D4) ------------------------------------------------------------------------------------------------------------

    private string SkipModeOf(PlaybackSegmentDto segment) => PlayerConvenienceRules.AutoSkipMode(segment.Kind, _conveniences?.AutoSkip);

    /// <summary>True while the "Skipping" notice of this segment shows (the Skip button gives way to it).</summary>
    private bool AutoSkipNoticeShowing(PlaybackSegmentDto segment) => _autoSkip.NoticeFor == segment.Id;

    /// <summary>Starts the notice for a segment on Auto that has not had one, and jumps when it ends unless the person pressed Undo or left the segment.</summary>
    private void BeginAutoSkipWhenDue()
    {
        if (VisibleSkipSegment is not { } segment || SkipModeOf(segment) != AutoSkipModes.Auto || !_autoSkip.TryBegin(segment.Id))
        {
            return;
        }
        _ = RunAutoSkipAsync(segment);
    }

    private async Task RunAutoSkipAsync(PlaybackSegmentDto segment)
    {
        try
        {
            await Task.Delay(AutoSkipNotice, _lifetimeCancellation.Token);
            if (_disposed || _autoSkip.NoticeFor != segment.Id)
            {
                return;
            }
            _autoSkip.Complete();
            // Still inside the part: jump to its end. A viewer who already moved on is left where they are.
            if (VisibleSkipSegment?.Id == segment.Id && segment.EndSeconds is { } end)
            {
                await SeekOnHostAsync(end);
            }

            await InvokeAsync(StateHasChanged);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (!_disposed)
        {
            Logger.LogWarning(exception, "The automatic skip of {Kind} could not be completed.", segment.Kind);
            _autoSkip.Complete();
        }
    }

    private Task UndoAutoSkipAsync()
    {
        _autoSkip.Undo();
        return InvokeAsync(StateHasChanged);
    }
}
