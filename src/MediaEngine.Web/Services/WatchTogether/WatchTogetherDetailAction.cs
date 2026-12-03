using MediaEngine.Contracts.Details;

namespace MediaEngine.Web.Services.WatchTogether;

/// <summary>
/// The "Watch together" entry of a film's or episode's "..." menu on its page (watch-together spec D6). The Dashboard adds it itself; the Engine
/// never sends it, so it is not one of the keys the page-action tests compare with the Engine.
/// </summary>
public static class WatchTogetherDetailAction
{
    public const string Key = "watch-together";

    public static DetailAction Action { get; } = new()
    {
        Key = Key,
        Label = "Watch together…",
        Icon = "groups",
    };
}
