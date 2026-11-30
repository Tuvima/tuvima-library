using MediaEngine.Web.Components.Shared;

namespace MediaEngine.Web.Components.Settings;

/// <summary>
/// The plain words and icons for a library addition's media type, shared by the Activity log, the Now panel's facet
/// symbols and the Library activity list (the same wording everywhere).
/// </summary>
public static class IngestionMediaLabels
{
    /// <summary>The availability value the Engine gives a group while a media tool it needs is missing.</summary>
    public const string WaitingAvailability = "waiting_for_tools";

    /// <summary>The title to show: the Engine's own wording for a row it has not named yet when the title is blank.</summary>
    public static string DisplayTitleFor(string? title) => string.IsNullOrWhiteSpace(title) ? "Identifying media" : title;

    // A row with no type yet is "Unknown", the same word the Engine uses for it.
    public static string FriendlyType(string? mediaType) => string.IsNullOrWhiteSpace(mediaType) ? "Unknown" : mediaType switch
    {
        "TV" => "TV Show",
        "Music" => "Album",
        "Movies" => "Movie",
        "Audiobooks" => "Audiobook",
        "Comics" => "Comic",
        "Books" => "Book",
        _ => mediaType,
    };

    public static string MediaIcon(string? mediaType) => mediaType switch
    {
        "TV" => AppMaterialIcons.Outlined.Tv,
        "Music" => AppMaterialIcons.Outlined.Album,
        "Movies" => AppMaterialIcons.Outlined.Movie,
        "Audiobooks" => AppMaterialIcons.Outlined.Headphones,
        "Comics" => AppMaterialIcons.Outlined.CollectionsBookmark,
        "Books" => AppMaterialIcons.Outlined.MenuBook,
        "Photos" => AppMaterialIcons.Outlined.PhotoLibrary,
        "Videos" => AppMaterialIcons.Outlined.Videocam,
        _ => AppMaterialIcons.Outlined.PlayCircle,
    };
}
