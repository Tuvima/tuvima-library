using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;
using MediaEngine.Web.Services.Editing;
using MediaEngine.Web.Services.Settings;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Web.Components.Details;

public partial class DetailPage
{
    // "Mobile version" in a film's "..." menu (mobile versions spec section 6b): one row that shows only the state in words and opens the editor on its
    // Versions tab. It is a film's alone, and only where the device may edit; the Engine answers the film's versions only to someone who may see them.

    private FilmVersionsDto? _filmVersions;
    private MobileVersionStatusDto? _mobileStatus;
    private Guid? _filmVersionsFor;

    private bool CanShowMobileVersion =>
        Model is not null
        && !_removed
        && Model.EntityType == DetailEntityType.Movie
        && Guid.TryParse(Model.Id, out _)
        && EditorDeviceRule.CanEditItems(DeviceContext);

    /// <summary>The page's own "..." entry for the film's mobile version, or null when the film has none to show.</summary>
    private DetailAction? MobileVersionMenuAction =>
        CanShowMobileVersion && _filmVersions is not null ? MobileVersionDetailAction.For(_filmVersions, _mobileStatus) : null;

    // Reads the film's versions once per film shown; a failed read leaves the row out rather than guessing a state.
    private async Task LoadFilmVersionsAsync()
    {
        if (!CanShowMobileVersion || !Guid.TryParse(Model!.Id, out var workId))
        {
            _filmVersions = null;
            _filmVersionsFor = null;
            return;
        }

        if (_filmVersionsFor == workId)
        {
            return;
        }

        _filmVersionsFor = workId;
        try
        {
            _filmVersions = await ApiClient.GetFilmVersionsAsync(workId);
            // Best effort: only an administrator can read the overall status; without it the row still shows the film's own state.
            _mobileStatus = _filmVersions is null ? null : await ApiClient.GetMobileVersionStatusAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "A film's mobile version could not be read for its menu");
            _filmVersions = null;
        }
    }

    private Task OpenMobileVersionAsync() => OpenEditorAsync(EditTool.Versions);
}
