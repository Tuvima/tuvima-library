namespace MediaEngine.Processors.Processors;

/// <summary>Fields with a named physical representation. Never create ad hoc frames to fill gaps.</summary>
public static class PortableMusicText
{
    private static readonly Dictionary<string, string> Comments = new()
    {
        ["barcode"] = "BARCODE",
        ["catalog_number"] = "CATALOGNUMBER",
        ["record_label"] = "LABEL",
        ["original_date"] = "ORIGINALDATE",
        ["release_date"] = "DATE",
        ["compilation"] = "COMPILATION",
        ["version"] = "VERSION",
    };

    public static IReadOnlyList<string> Shared { get; } =
        ["title_sort", "album_sort", "album_artist_sort", "artist_sort", "composer_sort", "conductor"];

    public static IEnumerable<string> Xiph => Comments.Keys;

    public static IEnumerable<string> Keys(TagLib.Tag tag) =>
        tag is TagLib.Ogg.XiphComment ? Shared.Concat(Xiph) : Shared;

    public static string[] Read(TagLib.Tag tag, string key) => key switch
    {
        "title_sort" => [tag.TitleSort ?? ""],
        "album_sort" => [tag.AlbumSort ?? ""],
        "artist_sort" => tag.PerformersSort ?? [],
        "album_artist_sort" => tag.AlbumArtistsSort ?? [],
        "composer_sort" => tag.ComposersSort ?? [],
        "conductor" => [tag.Conductor ?? ""],
        _ when tag is TagLib.Ogg.XiphComment xiph && Comments.TryGetValue(key, out var field) => xiph.GetField(field) ?? [],
        _ => [],
    };

    public static void Write(TagLib.Tag tag, string key, string value)
    {
        if (Read(tag, key).Length > 1)
        {
            throw new NotSupportedException($"A single {key} cannot replace multiple values.");
        }
        switch (key)
        {
            case "title_sort": tag.TitleSort = value; break;
            case "album_sort": tag.AlbumSort = value; break;
            case "artist_sort": tag.PerformersSort = [value]; break;
            case "album_artist_sort": tag.AlbumArtistsSort = [value]; break;
            case "composer_sort": tag.ComposersSort = [value]; break;
            case "conductor": tag.Conductor = value; break;
            default:
                if (tag is not TagLib.Ogg.XiphComment xiph || !Comments.TryGetValue(key, out var field))
                {
                    throw new NotSupportedException($"No portable mapping for {key} on this file.");
                }
                xiph.SetField(field, value);
                break;
        }
    }
}
