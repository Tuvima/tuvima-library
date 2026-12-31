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
    private sealed record Preview(ReadingSyncMatchDto Match, Guid? Profile, PageLocation From, ListenQueueItem? Audio, double Position, string? Selection = null);
    private Preview? _selectionPreview;
    private double? _pausedSeconds;
    private ReadingSyncMatchDto? _returnMatch;
    private string? _returnPage;
    private string? _passageCfi;

    // Progress normally records a page range. Keep the exact word while it is
    // still on that page, even when the next device paginates differently.
    private string? ReadingPlace => _latestCfi == _returnPage && _passageCfi is not null
        ? _passageCfi : _latestCfi;

    private static ReadingSyncAnchorDto? AdaptationAnchor(EditionPosition? position)
    {
        if (position is not { Kind: PlacementKind.Passage, SpineIndex: int spine, End: long end, WordCheck: uint check } ||
            !position.IsValid() || end - position.Start is < 5 or >= 90)
        {
            return null;
        }
        return new(spine, (int)position.Start, (int)end, 0, 0, (int)(end - position.Start + 1), check);
    }

    private async Task OpenAdaptationAsync(EditionPosition passage, Guid book, Guid? profile)
    {
        try
        {
            if (_module != null && AdaptationAnchor(passage) is { } anchor &&
                await _module.InvokeAsync<string?>("adaptationDestination", anchor) is { } target &&
                !_disposing && !_disposed && profile == PreferencesAccessor.ActiveProfileId && AssetId == book)
            {
                await GoToPlaceAsync(target);
                return;
            }
        }
        catch (JSException ex)
        {
            Logger.LogDebug(ex, "The reviewed passage could not be located.");
        }
        if (!_disposing && !_disposed)
        {
            ShowNotice(L["Versions_Missing"]);
        }
    }

    private async Task<int[]?> AdaptationPointAsync(string cfi, EditionPosition? passage)
    {
        var anchor = AdaptationAnchor(passage);
        if (_module == null || passage != null && anchor == null || _disposed || _disposing)
        {
            return null;
        }
        try
        {
            return await _module.InvokeAsync<int[]?>("adaptationPoint", cfi, anchor);
        }
        catch (JSException)
        {
            return null;
        }
    }

    private async Task OfferNarrationAsync(Guid profile, Guid book)
    {
        var progress = await Api.GetNarrationProgressAsync(book);
        if (progress?.UserId != profile || !progress.ExtendedProperties.TryGetValue("position_seconds", out var value) ||
            !double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds < 0 || _disposed || _disposing || _latestCfi is not null)
        {
            return;
        }
        var matches = await Api.GetReadingSyncMatchesAsync(progress.AssetId);
        var match = ReadingSyncTransfer.Near(matches.Where(m => m.BookId == book), progress.AssetId, seconds);
        if (match is null || _disposed || _disposing || AssetId != book || PreferencesAccessor.ActiveProfileId != profile ||
            _latestCfi is not null || _selection is not null)
        {
            return;
        }
        _requested = match;
        _pausedSeconds = seconds;
        await TogglePanel("contents");
    }
    private long _returnedAt;
    private Preview? _syncPreview;
    private ReadingSyncMatchDto? _requested;
    private string? _undoCfi;
    private int _previewGeneration;
    private bool _switching;

    private (Guid Audio, long Position, string Cfi, string? Selection)? _pageSearch;
    private CancellationTokenSource? _searchStop;

    private CancellationTokenSource? _pagePrediction;

    private void PredictPage()
    {
        _pagePrediction?.Cancel();
        if (!_disposing && !_disposed && _state == "ready" && PreferencesAccessor.ActiveProfileId is Guid profile &&
            SyncServices.GetService<ReadingSyncTransfer>() != null)
        {
            _ = PreparePageAsync(profile, AssetId);
        }
    }

    private async Task PreparePageAsync(Guid profile, Guid book)
    {
        using var stop = new CancellationTokenSource();
        _pagePrediction = stop;
        try
        {
            await Task.Delay(2500, stop.Token);
            if (_selection != null || _panel != null || _module is not { } module ||
                await module.InvokeAsync<PageLocation?>("syncLocation", stop.Token) is not { } here)
            {
                return;
            }
            var word = await module.InvokeAsync<int>("syncPageWord", stop.Token, new object?[] { here.Cfi });
            if (word >= 0 && !stop.IsCancellationRequested && PreferencesAccessor.ActiveProfileId == profile && book == AssetId)
            {
                var prepared = await Api.PredictReadingSyncAsync(book, new(profile, null, here.Spine, word), stop.Token);
                // The reader may have opened Contents or selected a word while Whisper was working.
                if (prepared && !stop.IsCancellationRequested && profile == PreferencesAccessor.ActiveProfileId &&
                    book == AssetId && _searchStop == null && _pageSearch is { } search && search.Cfi == here.Cfi &&
                    search.Selection == _selection?.Cfi && (search.Selection != null || _panel == "contents"))
                {
                    await PreviewSwitchAsync(++_previewGeneration, search.Selection);
                    if (!stop.IsCancellationRequested)
                    {
                        StateHasChanged();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is JSException or HttpRequestException or OperationCanceledException or InvalidOperationException) { }
        finally
        {
            if (_pagePrediction == stop)
            {
                _pagePrediction = null;
            }
        }
    }

    private void CancelPageSearch()
    {
        _pageSearch = null;
        _searchStop?.Cancel();
        _searchStop = null;
    }

    private async Task FindNarrationAsync()
    {
        if (_pageSearch is not { } search || _searchStop is not null || _module is null)
        {
            return;
        }
        var profile = PreferencesAccessor.ActiveProfileId;
        var generation = _previewGeneration;
        using var stop = new CancellationTokenSource();
        _searchStop = stop;
        try
        {
            if (profile is null || _selection?.Cfi != search.Selection || (await _module.InvokeAsync<PageLocation?>("syncLocation"))?.Cfi != search.Cfi ||
                stop.IsCancellationRequested)
            {
                return;
            }
            // For a selected word, try the intervening bucket only after both
            // usual checks miss. This also repairs misses in pre-upgrade caches.
            foreach (var offset in search.Selection is null ? new[] { 0, 8000 } : new[] { 0, 8000, 4000 })
            {
                var position = search.Position - offset;
                if (position < 0)
                {
                    continue;
                }
                var ready = await ReadingSyncTransfer.CheckAsync(Api, AssetId, search.Audio, position, stop.Token);
                if (stop.IsCancellationRequested || _selection?.Cfi != search.Selection || profile != PreferencesAccessor.ActiveProfileId ||
                    (await _module.InvokeAsync<PageLocation?>("syncLocation"))?.Cfi != search.Cfi ||
                    generation != _previewGeneration)
                {
                    return;
                }
                if (ready)
                {
                    await PreviewSwitchAsync(generation, search.Selection);
                }
                if ((search.Selection is null ? _syncPreview : _selectionPreview) is not null)
                {
                    break;
                }
            }
            if (!stop.IsCancellationRequested && generation == _previewGeneration &&
                (search.Selection is null ? _syncPreview : _selectionPreview) is null)
            {
                ShowNotice(L["ReadingSync_NoPassage"]);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JSException)
        {
            if (!stop.IsCancellationRequested)
            {
                ShowNotice(L["ReadingSync_NoPassage"]);
            }
        }
        finally
        {
            if (_searchStop == stop)
            {
                _searchStop = null;
            }
        }
    }

    private async Task PreviewSwitchAsync(int generation, string? selection = null)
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
            // Closing the player can repaginate the same text. The destination
            // check below must still locate this exact word on the visible page.
            var resume = selection is null && Environment.TickCount64 - _returnedAt < 60000
                ? _returnMatch : null;
            var candidates = requested is null
                ? matches.Where(m => m.BookId == AssetId && m.Anchor.SpineIndex == here.Spine).Where(m => selection is null || m.Anchor.IsSentence)
                    .OrderByDescending(m => m == resume).ThenByDescending(m => m.Anchor.IsSentence)
                    .ThenBy(m => m.Anchor.FirstWord).ToArray()
                : matches.Where(m => m == requested).ToArray();
            Preview? preview = null;
            foreach (var match in candidates)
            {
                if (!StillOpen())
                {
                    return;
                }
                var cfi = await _module.InvokeAsync<string?>("syncDestination", match.Anchor, here.Cfi, requested is null, selection);
                if (cfi is null)
                {
                    continue;
                }
                if (requested is not null)
                {
                    preview = new(match, profile, here, null, match.Anchor.StartMs / 1000d);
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
                var position = match == resume && _pausedSeconds is double paused ? paused : match.Anchor.StartMs / 1000d;
                var item = detail is null ? null : DetailPage.MatchedAudio(detail, match, position);
                if (item is null || item.WorkId == Guid.Empty)
                {
                    continue;
                }
                preview = new(match, profile, here, item, position, selection);
            }

            if (!StillOpen())
            {
                return;
            }
            if (preview is null && requested is null && matches.Length >= 2)
            {
                var word = await _module.InvokeAsync<int>("syncPageWord", here.Cfi, selection);
                var section = matches.Where(m => m.BookId == AssetId && m.Anchor.SpineIndex == here.Spine);
                if (ReadingSyncTransfer.Estimate(section, word) is { } estimate &&
                    (await Api.GetReadingSyncTargetAsync(estimate.Audio, null))?.BookId == AssetId &&
                    StillOpen() && _selection?.Cfi == selection)
                {
                    _pageSearch = (estimate.Audio, estimate.Position, here.Cfi, selection);
                }
            }
            if (!StillOpen())
            {
                return;
            }
            if (selection is not null)
            {
                if (_selection?.Cfi == selection)
                {
                    _selectionPreview = preview;
                    StateHasChanged();
                }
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

    private Task ContinueFromLensAsync(ReadingSyncMatchDto match)
    {
        var preview = _selectionPreview?.Match == match ? _selectionPreview : _syncPreview;
        return preview?.Match == match && preview.Audio != null ? ConfirmSwitchAsync(preview) : Task.CompletedTask;
    }

    private Task ConfirmSwitchAsync() => ConfirmSwitchAsync(_syncPreview);

    private async Task ConfirmSwitchAsync(Preview? preview, bool readAlong = false)
    {
        if (_switching || _module is null || preview is null)
        {
            return;
        }
        _switching = true;
        try
        {
            var matches = await Api.GetReadingSyncMatchesAsync(AssetId);
            var target = await _module.InvokeAsync<string?>("syncDestination", preview.Match.Anchor, preview.From.Cfi, preview.Audio is not null, preview.Selection);
            if (_disposed || _disposing || (preview.Selection is null ? _syncPreview != preview :
                _selectionPreview != preview || _selection?.Cfi != preview.Selection))
            {
                return;
            }
            if (target is null || !matches.Contains(preview.Match) || preview.Profile != PreferencesAccessor.ActiveProfileId ||
                (preview.Position != preview.Match.Anchor.StartMs / 1000d &&
                    (_returnMatch != preview.Match || Environment.TickCount64 - _returnedAt >= 60000)))
            {
                _syncPreview = null;
                _selectionPreview = null;
                ShowNotice(L["ReadingSync_Changed"]);
                return;
            }

            if (preview.Audio is { } item)
            {
                _passageCfi = target;
                _returnPage = preview.From.Cfi;
                var player = SyncServices.GetRequiredService<PlaybackSessionController>();
                await player.StartAudiobookAsync(
                    new(item, AudiobookStartKinds.Chapter, preview.Position, item.ChapterIndex, item.Title));
                if (readAlong && preview.Profile is Guid owner && owner == PreferencesAccessor.ActiveProfileId && !_disposing && !_disposed)
                {
                    await ClosePanelAsync();
                    _readAlong = new();
                    _ = FollowNarrationAsync(player, owner, preview.Match, matches, _readAlong);
                    return;
                }
                await ExitReader();
            }
            else
            {
                _undoCfi = preview.From.Cfi;
                await ClosePanelAsync();
                await GoToPlaceAsync(target);
                if (_module is not null && !_disposed && !_disposing)
                {
                    // Reserve the paused time before saving progress. A quick
                    // return may be requested while that write is still in flight.
                    _returnMatch = preview.Match;
                    _returnedAt = Environment.TickCount64;
                    var landed = await _module.InvokeAsync<PageLocation?>("syncLocation");
                    if (landed is not null && await _module.InvokeAsync<string?>("syncDestination",
                        preview.Match.Anchor, landed.Cfi, true) == target)
                    {
                        _returnPage = landed.Cfi;
                        _passageCfi = target;
                        _latestCfi = landed.Cfi;
                        await SaveProgressAsync();
                        if (preview.Match.Anchor.IsSentence)
                        {
                            await _module.InvokeVoidAsync("flashSentence", preview.Match.Anchor, landed.Cfi);
                        }
                    }
                }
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
        _returnMatch = null;
        await ClosePanelAsync();
        await GoToPlaceAsync(cfi);
    }
}
