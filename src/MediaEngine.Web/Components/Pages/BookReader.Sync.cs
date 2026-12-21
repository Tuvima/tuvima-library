using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Components.Details;
using MediaEngine.Web.Services.Playback;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;

namespace MediaEngine.Web.Components.Pages;

public partial class BookReader
{
    internal sealed record PageLocation(string Cfi, int Spine);
    private sealed record Preview(ReadingSyncMatchDto Match, Guid? Profile, PageLocation From, ListenQueueItem? Audio);
    private Preview? _syncPreview;
    private ReadingSyncMatchDto? _requested;
    private string? _undoCfi;
    private int _previewGeneration;
    private bool _switching;

    private async Task PreviewSwitchAsync(int generation)
    {
        var requested = _requested;
        _requested = null;
        var profile = PreferencesAccessor.ActiveProfileId;
        try
        {
            if (_module is null || profile is null)
            {
                return;
            }
            var here = await _module.InvokeAsync<PageLocation?>("syncLocation");
            if (here is null)
            {
                return;
            }
            var matches = await Api.GetReadingSyncMatchesAsync(AssetId);
            var candidates = requested is null
                ? matches.Where(m => m.BookId == AssetId && m.Anchor.SpineIndex == here.Spine).OrderBy(m => m.Anchor.FirstWord).ToArray()
                : matches.Where(m => m == requested).ToArray();
            Preview? preview = null;
            foreach (var match in candidates)
            {
                if (!StillOpen())
                {
                    return;
                }
                var cfi = await _module.InvokeAsync<string?>("syncDestination", match.Anchor, here.Cfi, requested is null);
                if (cfi is null)
                {
                    continue;
                }
                if (requested is not null)
                {
                    preview = new(match, profile, here, null);
                    break;
                }
                // Multiple recordings covering this page require an edition choice. Never guess.
                if (preview is not null)
                {
                    if (preview.Match.AudioId != match.AudioId)
                    {
                        return;
                    }
                    continue;
                }

                var detail = await Api.GetDetailPageAsync(DetailEntityType.Audiobook, match.AudioWorkId);
                var item = detail is null ? null : DetailPage.MatchedAudio(detail, match);
                if (item is null || item.WorkId == Guid.Empty)
                {
                    continue;
                }
                preview = new(match, profile, here, item);
            }

            if (!StillOpen())
            {
                return;
            }
            _syncPreview = preview;
            if (requested is not null && preview is null)
            {
                ShowNotice(L["ReadingSync_Changed"]);
            }
        }
        catch (Exception ex) when (ex is JSException or OperationCanceledException or InvalidOperationException or HttpRequestException)
        {
            Logger.LogDebug(ex, "Could not preview the paired passage.");
            if (requested is not null && StillOpen())
            {
                ShowNotice(L["ReadingSync_Changed"]);
            }
        }

        bool StillOpen() => !_disposed && !_disposing && generation == _previewGeneration && profile == PreferencesAccessor.ActiveProfileId;
    }

    private async Task ConfirmSwitchAsync()
    {
        if (_switching || _module is null || _syncPreview is not { } preview)
        {
            return;
        }
        _switching = true;
        try
        {
            var matches = await Api.GetReadingSyncMatchesAsync(AssetId);
            var target = await _module.InvokeAsync<string?>("syncDestination", preview.Match.Anchor, preview.From.Cfi, preview.Audio is not null);
            if (_disposed || _disposing || _syncPreview != preview)
            {
                return;
            }
            if (target is null || !matches.Contains(preview.Match) || preview.Profile != PreferencesAccessor.ActiveProfileId)
            {
                _syncPreview = null;
                ShowNotice(L["ReadingSync_Changed"]);
                return;
            }

            if (preview.Audio is { } item)
            {
                await SyncServices.GetRequiredService<PlaybackSessionController>().StartAudiobookAsync(
                    new(item, AudiobookStartKinds.Chapter, preview.Match.Anchor.StartMs / 1000d, item.ChapterIndex, item.Title));
                await ExitReader();
            }
            else
            {
                _undoCfi = preview.From.Cfi;
                await ClosePanelAsync();
                await GoToPlaceAsync(target);
            }
        }
        catch (Exception ex) when (ex is JSException or OperationCanceledException or InvalidOperationException or HttpRequestException)
        {
            Logger.LogDebug(ex, "The paired passage could not be opened.");
            ShowNotice(L["ReadingSync_Changed"]);
        }
        finally
        {
            _switching = false;
        }
    }

    private async Task UndoSwitchAsync()
    {
        var cfi = _undoCfi;
        _undoCfi = null;
        await ClosePanelAsync();
        await GoToPlaceAsync(cfi);
    }
}
