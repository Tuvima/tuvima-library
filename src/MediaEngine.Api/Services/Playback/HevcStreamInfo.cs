namespace MediaEngine.Api.Services.Playback;

/// <summary>
/// What a stream list says about a copied HEVC picture: the codec label Apple players want (profile, level and flags) read from the
/// picture's own setup file, and its colour range. A 4K HDR picture is refused by Apple players without them (issue 1510).
/// </summary>
public static class HevcStreamInfo
{
    /// <summary>The codec label ("hvc1.2.4.L153.B0") of the HEVC picture whose setup file is <paramref name="initPath"/>; null when it cannot be read.</summary>
    public static string? CodecLabel(string initPath)
    {
        try
        {
            return File.Exists(initPath) ? CodecLabel(File.ReadAllBytes(initPath)) : null;
        }
        catch (IOException)
        {
            // The file was still being written; the next time the list is written it is read again.
            return null;
        }
    }

    /// <summary>Reads the label from the "hvcC" box of an MP4 setup file.</summary>
    public static string? CodecLabel(ReadOnlySpan<byte> init)
    {
        var at = init.IndexOf("hvcC"u8);
        if (at < 0 || init.Length < at + 4 + 13)
        {
            return null;
        }

        var box = init[(at + 4)..];
        var spaceTierProfile = box[1];
        var space = (spaceTierProfile >> 6) switch { 1 => "A", 2 => "B", 3 => "C", _ => string.Empty };
        var tier = (spaceTierProfile & 0x20) != 0 ? 'H' : 'L';
        var profile = spaceTierProfile & 0x1F;
        // The compatibility flags are written with the first flag as the lowest bit.
        uint flags = (uint)(box[2] << 24 | box[3] << 16 | box[4] << 8 | box[5]);
        uint reversed = 0;
        for (var bit = 0; bit < 32; bit++)
        {
            reversed |= ((flags >> bit) & 1u) << (31 - bit);
        }

        var constraints = box.Slice(6, 6).ToArray();
        var last = constraints.Length;
        while (last > 0 && constraints[last - 1] == 0)
        {
            last--;
        }

        var label = $"hvc1.{space}{profile}.{reversed:X}.{tier}{box[12]}";
        for (var index = 0; index < last; index++)
        {
            label += $".{constraints[index]:X}";
        }

        return label;
    }

    /// <summary>
    /// The size, frame rate, codecs and colour range a stream list gives for a copied HEVC picture (each only when known). Apple players
    /// refuse a 4K HDR stream list that leaves out the frame rate (issue 1510).
    /// </summary>
    public static string StreamAttributes(string hevcLabel, int? width, int? height, double? frameRate, string? videoRange, IReadOnlyList<string> soundLabels)
    {
        var text = new System.Text.StringBuilder();
        if (width is > 0 && height is > 0)
        {
            text.Append(",RESOLUTION=").Append(width).Append('x').Append(height);
        }

        if (frameRate is > 0)
        {
            text.Append(",FRAME-RATE=").Append(frameRate.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        }

        text.Append(",CODECS=\"").Append(hevcLabel);
        foreach (var sound in soundLabels)
        {
            text.Append(',').Append(sound);
        }

        text.Append('"');
        if (videoRange is not null)
        {
            text.Append(",VIDEO-RANGE=").Append(videoRange);
        }

        return text.ToString();
    }

    /// <summary>"PQ" or "HLG" for HDR pictures, "SDR" for a picture that says it is standard, and null when the file does not say (nothing is claimed then).</summary>
    public static string? VideoRange(string? colorTransfer) => colorTransfer switch
    {
        "smpte2084" => "PQ",
        "arib-std-b67" => "HLG",
        null or "" or "unknown" or "reserved" => null,
        _ => "SDR",
    };

    /// <summary>The label of a copied sound track as an MP4 stream list names it; anything else is converted to AAC.</summary>
    public static string SoundLabel(string normalizedCodec, bool copied) => copied
        ? normalizedCodec switch { "ac3" => "ac-3", "eac3" => "ec-3", "mp3" => "mp4a.6B", _ => "mp4a.40.2" }
        : "mp4a.40.2";
}
