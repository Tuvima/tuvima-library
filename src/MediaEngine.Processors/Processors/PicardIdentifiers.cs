using MediaEngine.Domain;

namespace MediaEngine.Processors.Processors;

/// <summary>
/// Picard's historical Track Id names a recording. Release Track Id names its
/// position on a specific edition. Never fall back to a work or generic ID.
/// </summary>
public static class PicardIdentifiers
{
    public const string ReleaseTrack = "musicbrainz_release_track_id";
    // The legacy musicbrainz_artist_id is parent scoped, so it cannot safely
    // supply the track's credits. Keep ordered credit lists separate.
    public const string Artists = "musicbrainz_track_artist_ids";
    public const string AlbumArtists = "musicbrainz_album_artist_ids";
    private const string AppleDomain = "com.apple.iTunes";

    private static readonly Dictionary<string, (string Frame, string Comment)> Names = new()
    {
        [BridgeIdKeys.MusicBrainzRecordingId] = ("MusicBrainz Track Id", "MUSICBRAINZ_TRACKID"),
        [BridgeIdKeys.MusicBrainzReleaseId] = ("MusicBrainz Album Id", "MUSICBRAINZ_ALBUMID"),
        [BridgeIdKeys.MusicBrainzReleaseGroupId] = ("MusicBrainz Release Group Id", "MUSICBRAINZ_RELEASEGROUPID"),
        [ReleaseTrack] = ("MusicBrainz Release Track Id", "MUSICBRAINZ_RELEASETRACKID"),
        [Artists] = ("MusicBrainz Artist Id", "MUSICBRAINZ_ARTISTID"),
        [AlbumArtists] = ("MusicBrainz Album Artist Id", "MUSICBRAINZ_ALBUMARTISTID"),
    };

    public static IEnumerable<string> Keys => Names.Keys;

    public static TagLib.Tag? PhysicalTag(TagLib.File file) =>
        file.GetTag(TagLib.TagTypes.Xiph, false)
        ?? file.GetTag(TagLib.TagTypes.Apple, false)
        ?? file.GetTag(TagLib.TagTypes.Id3v2, false);

    public static string[] Read(TagLib.Tag tag, string key)
    {
        var (frame, comment) = Names[key];
        return tag switch
        {
            TagLib.Id3v2.Tag id3 when key == BridgeIdKeys.MusicBrainzRecordingId =>
                string.IsNullOrEmpty(id3.MusicBrainzTrackId) ? [] : [id3.MusicBrainzTrackId],
            TagLib.Id3v2.Tag id3 => TagLib.Id3v2.UserTextInformationFrame.Get(id3, frame, false)?.Text ?? [],
            TagLib.Mpeg4.AppleTag apple => apple.GetDashBoxes(AppleDomain, frame) ?? [],
            TagLib.Ogg.XiphComment xiph => xiph.GetField(comment) ?? [],
            _ => [],
        };
    }

    public static string[] Parse(string key, string value)
    {
        var values = value.Split(';', StringSplitOptions.TrimEntries);
        if ((values.Length > 1 && key is not (Artists or AlbumArtists))
            || values.Any(text => !Guid.TryParseExact(text, "D", out var id) || id == Guid.Empty))
        {
            throw new FormatException($"Invalid MusicBrainz identifier for {key}.");
        }
        return values;
    }

    public static void Write(TagLib.Tag tag, string key, string value)
    {
        var (frame, comment) = Names[key];
        var ids = Parse(key, value);
        switch (tag)
        {
            case TagLib.Id3v2.Tag id3 when key == BridgeIdKeys.MusicBrainzRecordingId:
                id3.MusicBrainzTrackId = ids[0];
                break;
            case TagLib.Id3v2.Tag id3:
                if (ids.Length > 1 && id3.Version < 4)
                {
                    throw new NotSupportedException($"Multiple {key} values need ID3v2.4.");
                }
                TagLib.Id3v2.UserTextInformationFrame.Get(id3, frame, true).Text = ids;
                break;
            case TagLib.Mpeg4.AppleTag apple:
                apple.SetDashBoxes(AppleDomain, frame, ids);
                break;
            case TagLib.Ogg.XiphComment xiph:
                xiph.SetField(comment, ids);
                break;
            default:
                throw new NotSupportedException($"No portable mapping for {key} in this tag family.");
        }
    }
}
