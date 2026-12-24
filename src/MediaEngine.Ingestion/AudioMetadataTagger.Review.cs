using System.Globalization;
using MediaEngine.Contracts.Metadata;
using MediaEngine.Processors.Processors;

namespace MediaEngine.Ingestion;

public sealed partial class AudioMetadataTagger
{
    internal List<MusicTagFieldDto> Review(
        string path, IReadOnlyDictionary<string, string> proposed, IReadOnlySet<string> locks,
        IReadOnlySet<string> conflicts, IReadOnlySet<string> excluded, IEnumerable<string> keys)
    {
        var extension = Path.GetExtension(path);
        var capabilities = GetCapabilities(path);
        using var file = TagLib.File.Create(path);
        var tag = PicardIdentifiers.PhysicalTag(file);
        var supported = tag switch
        {
            TagLib.Id3v2.Tag id3 => extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) && id3.Version is 3 or 4,
            TagLib.Mpeg4.AppleTag => extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase),
            TagLib.Ogg.XiphComment => IsProvenXiphContainer(file, extension),
            _ => false,
        };
        var rows = new List<MusicTagFieldDto>();
        foreach (var key in keys.Order(StringComparer.Ordinal))
        {
            var values = tag is null ? [] : ReadMusicField(tag, key);
            var current = values.Length == 0 ? null : string.Join(";", values);
            var next = proposed.GetValueOrDefault(key);
            if (string.IsNullOrWhiteSpace(current) && next is null && !conflicts.Contains(key))
            {
                continue;
            }
            var state = excluded.Contains(key) ? "excluded"
                : locks.Contains(key) ? "locked"
                : conflicts.Contains(key) ? "conflict"
                : !supported || !capabilities.CanWriteField(key) ? "unsupported"
                : next is null || current == next ? "keep"
                : !CanRoundTrip(tag!, key, next, values) ? "unsupported"
                : "change";
            rows.Add(new MusicTagFieldDto(key, current, next, state));
        }
        return rows;
    }

    private static bool CanRoundTrip(TagLib.Tag tag, string key, string next, string[] current)
    {
        if (PicardIdentifiers.Keys.Contains(key))
        {
            try
            {
                var ids = PicardIdentifiers.Parse(key, next);
                return !(ids.Length > 1 && tag is TagLib.Id3v2.Tag { Version: < 4 })
                    && (current.Length <= 1 || ids.Length == current.Length);
            }
            catch (FormatException)
            {
                return false;
            }
        }
        if (current.Length > 1 || (PortableMusicText.Xiph.Contains(key) && tag is not TagLib.Ogg.XiphComment))
        {
            return false;
        }
        if (tag is TagLib.Mpeg4.AppleTag && key is "conductor" or "isrc")
        {
            return false;
        }
        if (key == "year" && tag is TagLib.Ogg.XiphComment xiph && xiph.GetField("DATE")?.Any(d => d.Length > 4) == true)
        {
            return false;
        }
        if (key is "year" or "disc_number" or "disc_count" or "track_number" or "disc_track_count")
        {
            return uint.TryParse(next, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0;
        }
        return PortableKeys.Contains(key) || CustomIdKeys.Contains(key) || VerifiedXiphAudioKeys.Contains(key);
    }

    private static string[] ReadMusicField(TagLib.Tag tag, string key)
    {
        static string[] Text(string? value) => string.IsNullOrEmpty(value) ? [] : [value];
        static string[] Number(uint value) => value == 0 ? [] : [value.ToString(CultureInfo.InvariantCulture)];
        return key switch
        {
            "title" => Text(tag.Title),
            "album" => Text(tag.Album),
            "artist" => tag.Performers ?? [],
            "album_artist" => tag.AlbumArtists ?? [],
            "genre" => tag.Genres ?? [],
            "composer" => tag.Composers ?? [],
            "description" => Text(tag.Comment),
            "disc_number" => Number(tag.Disc),
            "disc_count" => Number(tag.DiscCount),
            "track_number" => Number(tag.Track),
            "disc_track_count" => Number(tag.TrackCount),
            "year" => Number(tag.Year),
            "isrc" => Text(tag.ISRC),
            _ when PicardIdentifiers.Keys.Contains(key) => PicardIdentifiers.Read(tag, key),
            _ when CustomIdKeys.Contains(key) => tag switch
            {
                TagLib.Id3v2.Tag id3 => Text(ReadUserText(id3, key.ToUpperInvariant())),
                TagLib.Mpeg4.AppleTag apple => Text(apple.GetDashBox("com.tuvima", key)),
                TagLib.Ogg.XiphComment xiph => xiph.GetField("TUVIMA:" + key.ToUpperInvariant()) ?? [],
                _ => [],
            },
            _ => PortableMusicText.Read(tag, key),
        };
    }
}
