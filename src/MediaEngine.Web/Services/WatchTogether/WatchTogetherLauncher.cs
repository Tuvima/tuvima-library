using MediaEngine.Web.Components.Player;
using MediaEngine.Web.Services.Integration;
using MediaEngine.Web.Services.Playback;
using MediaEngine.Web.Services.Ui;
using Microsoft.AspNetCore.Components;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>What the "Watch together" window ended with.</summary>
public enum WatchTogetherDialogOutcome
{
    /// <summary>A room was started and the people picked were invited.</summary>
    Started,

    /// <summary>More people were invited to the room this person is already in.</summary>
    Invited,
}

/// <summary>
/// Opens the one "Watch together" window (watch-together spec D6) from the player's "..." menu, the title page's "..." menu and the room's own
/// Invite button, and takes the host to the player when they started it from a title page. A title the Library cannot play, or a Vault
/// title, never gets a window: the person is told in place.
/// </summary>
public sealed class WatchTogetherLauncher(
    IAppDialogService dialogs,
    IEngineApiClient api,
    WatchTogetherState together,
    PlaybackSessionController playback,
    NavigationManager navigation)
{
    /// <summary>Open the window for a film or episode. Returns true when a room was started or more people were invited.</summary>
    public async Task<bool> OpenAsync(Guid workId, string title, Guid? assetId = null, int? heightPixels = null, CancellationToken ct = default)
    {
        var asset = assetId ?? await api.ResolveWorkToAssetAsync(workId, ct);
        if (asset is not { } file || file == Guid.Empty)
        {
            together.Say("Watch together needs a film or episode this Library can play, and this one is not available.");
            return false;
        }

        var invitingMore = together.Session is { } room && room.AssetId == file;
        var parameters = new AppDialogParameters<WatchTogetherDialog>
        {
            { dialog => dialog.AssetId, file },
            { dialog => dialog.WorkId, (Guid?)workId },
            { dialog => dialog.TitleText, title },
            { dialog => dialog.HeightPixels, heightPixels },
            { dialog => dialog.InvitingMore, invitingMore },
        };
        var reference = await dialogs.ShowAsync<WatchTogetherDialog>(
            string.Empty,
            parameters,
            new AppDialogOptions { MaxWidth = AppMaxWidth.Small, FullWidth = true, CloseButton = false, NoHeader = true, CloseOnEscapeKey = true, Sheet = AppDialogSheetMode.PhoneAndTablet });
        var result = await reference.Result;
        if (result is not { Canceled: false, Data: WatchTogetherDialogOutcome outcome })
        {
            return false;
        }

        // Started from a title page: the room starts in the player. Started from the player itself: it is already there.
        var inPlayer = playback.IsVideoMode && playback.CurrentItem?.AssetId == file;
        if (outcome == WatchTogetherDialogOutcome.Started && !inPlayer)
        {
            navigation.NavigateTo($"/watch/player/{workId:D}");
        }

        return true;
    }

    /// <summary>"Invite people" from the room's strip: the same window, for the title the room is on.</summary>
    public Task<bool> OpenInviteAsync(CancellationToken ct = default) =>
        playback.CurrentItem is { } item
            ? OpenAsync(item.WorkId, item.Title, item.AssetId, ct: ct)
            : Task.FromResult(false);
}
