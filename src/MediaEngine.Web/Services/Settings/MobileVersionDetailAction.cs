using MediaEngine.Contracts.Details;
using MediaEngine.Contracts.Playback;

namespace MediaEngine.Web.Services.Settings;

/// <summary>
/// The "Mobile version" row of a film's "..." menu on its page (spec mobile-versions-of-films section 6b): one row between Mark as watched and Edit that shows
/// only the state in words and opens the editor on its Versions tab. The Dashboard adds it itself, only for a film, only where the device may edit, and
/// only when the Engine answered the film's versions; the Engine never sends it, so it is not one of the keys the page-action tests compare with the Engine.
/// </summary>
public static class MobileVersionDetailAction
{
    public const string Key = "mobile-version";

    public static DetailAction For(FilmVersionsDto film, MobileVersionStatusDto? status) => new()
    {
        Key = Key,
        Label = MobileVersionWords.MenuLabel,
        Subtitle = MobileVersionWords.MenuState(film, status),
        Icon = "smartphone",
    };
}
