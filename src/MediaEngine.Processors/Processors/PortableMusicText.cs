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

    // Read-only fields have no new write entitlement. Picard uses a freeform name on Apple and a
    // user-text description for the album type in ID3. Multi-value credits stay intact.
    public static IEnumerable<(string Key, string Value)> BrowseFields(TagLib.Tag tag)
    {
        foreach (var (key, frame, appleName, comment) in new[]
        {
            ("mood", "TMOO", "MOOD", "MOOD"),
            ("release_type", "MusicBrainz Album Type", "MusicBrainz Album Type", "RELEASETYPE"),
            ("record_label", "TPUB", "LABEL", "LABEL"),
        })
        {
            IEnumerable<string> values = tag switch
            {
                TagLib.Id3v2.Tag id3 when frame.Length == 4 =>
                    id3.GetFrames<TagLib.Id3v2.TextInformationFrame>(frame).SelectMany(item => item.Text),
                TagLib.Id3v2.Tag id3 => TagLib.Id3v2.UserTextInformationFrame.Get(id3, frame, false)?.Text ?? [],
                TagLib.Mpeg4.AppleTag apple => apple.GetDashBoxes("com.apple.iTunes", appleName) ?? [],
                TagLib.Ogg.XiphComment xiph when !Comments.ContainsKey(key) => xiph.GetField(comment) ?? [],
                _ => [],
            };
            foreach (var value in values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return (key, value.Trim());
            }
        }
    }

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
