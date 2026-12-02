using System.Text.RegularExpressions;

namespace MediaEngine.Domain.Models;

/// <summary>The picture dynamic ranges the Library names (hdr-and-surround spec D4). These exact words are stored and sent to the Dashboard.</summary>
public static class HdrFormats
{
    public const string Sdr = "SDR";
    public const string Hdr10 = "HDR10";
    public const string Hdr10Plus = "HDR10+";
    public const string Hlg = "HLG";
    public const string DolbyVision = "Dolby Vision";
}

/// <summary>
/// Names a file's picture range and sound format from what ffprobe reported (hdr-and-surround spec WP1). Pure functions, so the rules are
/// tested without ffprobe.
/// </summary>
public static partial class MediaFormatDetection
{
    /// <summary>
    /// The picture range. Dolby Vision wins over everything (a file with a Dolby Vision layer is shown as Dolby Vision even though its base layer reads as HDR10),
    /// then HDR10+ (an HDR10 picture with dynamic metadata), HDR10 (PQ), HLG, and SDR for the standard transfer characteristics. Null when the file does not say.
    /// </summary>
    public static string? ClassifyHdr(string? colorTransfer, bool hasDolbyVision, bool hasHdr10Plus)
    {
        if (hasDolbyVision)
        {
            return HdrFormats.DolbyVision;
        }

        return colorTransfer?.Trim().ToLowerInvariant() switch
        {
            "smpte2084" => hasHdr10Plus ? HdrFormats.Hdr10Plus : HdrFormats.Hdr10,
            "arib-std-b67" => HdrFormats.Hlg,
            "bt709" or "smpte170m" or "bt470bg" or "bt470m" or "smpte240m" or "bt2020-10" or "bt2020-12" or "iec61966-2-1" or "iec61966-2-4" or "srgb" => HdrFormats.Sdr,
            _ => null,
        };
    }

    /// <summary>
    /// The picture range of stored facts: the stored <see cref="MediaProbeResult.HdrFormat"/>, or the one the transfer characteristic gives for facts stored before that
    /// field existed. Null when neither says.
    /// </summary>
    public static string? HdrFormatOf(MediaProbeResult? probe) =>
        probe is null ? null : probe.HdrFormat ?? ClassifyHdr(probe.ColorTransfer, hasDolbyVision: false, hasHdr10Plus: false);

    /// <summary>True when the picture is anything but standard range (HDR10, HDR10+, HLG or Dolby Vision).</summary>
    public static bool IsHdr(MediaProbeResult? probe) => HdrFormatOf(probe) is HdrFormats.Hdr10 or HdrFormats.Hdr10Plus or HdrFormats.Hlg or HdrFormats.DolbyVision;

    /// <summary>
    /// The sound format's own name from the codec and the profile ffprobe names ("Dolby TrueHD + Dolby Atmos", "DTS-HD MA + DTS:X"): "Dolby Atmos" and "DTS:X" carry sound objects,
    /// then "DTS-HD Master Audio", "DTS-HD High Resolution Audio", "Dolby TrueHD", "Dolby Digital Plus", "Dolby Digital" and "DTS". Null for any other codec.
    /// </summary>
    public static string? ClassifyAudioFormat(string? codec, string? profile)
    {
        var name = codec?.Trim().ToLowerInvariant() ?? string.Empty;
        var text = profile?.Trim() ?? string.Empty;
        switch (name)
        {
            case "truehd":
                return Contains(text, "atmos") ? "Dolby Atmos" : "Dolby TrueHD";
            case "eac3":
                return Contains(text, "atmos") ? "Dolby Atmos" : "Dolby Digital Plus";
            case "ac3":
                return "Dolby Digital";
            case "dts":
                if (Contains(text, "dts:x"))
                {
                    return "DTS:X";
                }

                if (Contains(text, "dts-hd ma"))
                {
                    return "DTS-HD Master Audio";
                }

                return Contains(text, "dts-hd hr") ? "DTS-HD High Resolution Audio" : "DTS";
            default:
                return null;
        }
    }

    /// <summary>
    /// ffprobe's channel layout ("5.1(side)", "stereo", "7.1.4") as a plain number group ("5.1", "2.0", "7.1.4"); null for a layout it does not name that way.
    /// </summary>
    public static string? NormalizeChannelLayout(string? layout)
    {
        if (string.IsNullOrWhiteSpace(layout))
        {
            return null;
        }

        var text = layout.Trim().ToLowerInvariant();
        var bracket = text.IndexOf('(', StringComparison.Ordinal);
        if (bracket >= 0)
        {
            text = text[..bracket];
        }

        return text switch
        {
            "mono" => "1.0",
            "stereo" => "2.0",
            _ when LayoutPattern().IsMatch(text) => text,
            _ => null,
        };
    }

    private static bool Contains(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^\d\.\d(\.\d)?$")]
    private static partial Regex LayoutPattern();
}
