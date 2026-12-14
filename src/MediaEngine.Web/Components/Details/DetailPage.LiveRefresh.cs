using MediaEngine.Contracts.Realtime;
using MediaEngine.Web.Services.Editing;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Components.Details;

public partial class DetailPage
{
    // A manual save made somewhere else (another window, another person) refreshes this page quietly when it shows that item: the same
    // reload the page does after its own Save changes, with no notice. Enrichment messages never come here, and while this page's own
    // editor is open the page behind it does not change: the refresh waits and runs when the window closes.

    private bool _liveRefreshRunning;
    private bool _liveRefreshAgain;
    private bool _liveRefreshWaitsForEditor;

    private void OnManualMetadataSaved(MetadataHarvestedEvent saved) => _ = InvokeAsync(async () =>
    {
        if (_disposed || _deleting || _leaving || _removed || Model is null || !ShowsItem(saved.EntityId))
        {
            return;
        }

        // The editor stays bound to the page after its window closes, so the window being open is what counts.
        if (ReferenceEquals(Editor.Binding, _binding) && Editor.IsOpen)
        {
            _liveRefreshWaitsForEditor = true;
            return;
        }

        await RefreshForManualSaveAsync();
    });

    private void OnEditorClosedForLiveRefresh(EditorClosedEventArgs closed)
    {
        if (_disposed || !_liveRefreshWaitsForEditor)
        {
            return;
        }

        _liveRefreshWaitsForEditor = false;
        _ = InvokeAsync(RefreshForManualSaveAsync);
    }

    // Saves that arrive while a reload is under way ask for one more reload after it, so a burst is one or two loads, never a pile.
    private async Task RefreshForManualSaveAsync()
    {
        if (_liveRefreshRunning)
        {
            _liveRefreshAgain = true;
            return;
        }

        _liveRefreshRunning = true;
        try
        {
            do
            {
                _liveRefreshAgain = false;
                await RefreshCurrentDetailAsync();
            }
            while (_liveRefreshAgain && !_disposed);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "The detail page could not refresh after a save made in another window");
        }
        finally
        {
            _liveRefreshRunning = false;
        }
    }

    // The page's own item, a file it holds, or any title or file it lists (a show's episodes, an album's tracks, a series' members).
    private bool ShowsItem(Guid id) => Model is not null
        && (IsId(Model.Id, id)
            || Model.OwnedFormats.Any(format => IsId(format.Id, id))
            || Model.MediaGroups.SelectMany(group => group.Items).Any(item => IsId(item.Id, id) || IsId(item.AssetId, id))
            || (Model.SequencePlacement?.Groups ?? []).SelectMany(group => group.Items).Any(item => IsId(item.Id, id)));

    private static bool IsId(string? text, Guid id) => Guid.TryParse(text, out var parsed) && parsed == id;
}
