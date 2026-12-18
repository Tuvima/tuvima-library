using System.Globalization;
using MediaEngine.Contracts.Authentication;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Playback;

/// <summary>
/// Why a picture's HDR colours are converted to SDR for one screen (hdr-and-surround spec D2).
/// </summary>
/// <param name="Format">The file's picture range, one of <see cref="HdrFormats"/> ("HDR10", "HDR10+", "HLG" or "Dolby Vision").</param>
/// <param name="BaseLayer">For a Dolby Vision file whose plain layer carries HDR10 or HLG (spec Q1 A): that layer's name; the conversion starts from it. Null when the file has no such layer or is not Dolby Vision.</param>
/// <param name="TurnedOff">True when the profile's "Allow HDR" is off, so the colours are converted whatever the screen can show.</param>
public sealed record HdrToneMapNeed(string Format, string? BaseLayer = null, bool TurnedOff = false)
{
    /// <summary>The range as it is named for the viewer: "Dolby Vision (HDR10 layer)", "HLG".</summary>
    public string Describe => BaseLayer is null ? Format : $"{Format} ({BaseLayer} layer)";

    /// <summary>The plain reason, with the player's name ("Chrome cannot show HDR10, so the colors are converted").</summary>
    public string Reason(string player) => TurnedOff
        ? "HDR is turned off for this profile, so the picture is converted"
        : $"{player} cannot show {Describe}, so the colours are converted";
}

/// <summary>
/// Decides from what a player measured whether it can show a file's HDR picture (hdr-and-surround spec D1, D2, Q1). A player that did not measure
/// itself is never converted for: nothing is assumed about its screen.
/// </summary>
public static class HdrScreen
{
    public const string Hdr10 = "hdr10";
    public const string Hdr10Plus = "hdr10+";
    public const string Hlg = "hlg";
    public const string DolbyVision = "dolby-vision";

    /// <summary>The picture ranges the screen shows, from its report. An HDR screen that did not say which is read as HDR10 and HLG.</summary>
    public static IReadOnlySet<string> Shows(ClientCapabilitiesDto capabilities)
    {
        var listed = capabilities.HdrFormats.Select(value => value.Trim().ToLowerInvariant()).Where(value => value.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (listed.Count == 0 && capabilities.SupportsHdr)
        {
            listed.Add(Hdr10);
            listed.Add(Hlg);
        }

        return listed;
    }

    /// <summary>
    /// What has to be converted, or null when the picture can be played as it is: an SDR picture, a player that did not measure itself, or a screen that shows the
    /// picture's range. A Dolby Vision picture a screen cannot show falls back to its plain layer when the file has one (an HDR10 layer needs an HDR10 screen, an
    /// SDR layer needs nothing); with no plain layer the colours are converted.
    /// </summary>
    public static HdrToneMapNeed? Need(MediaProbeResult? probe, ClientCapabilitiesDto? capabilities)
    {
        var format = MediaFormatDetection.HdrFormatOf(probe);
        if (probe is null || format is null or HdrFormats.Sdr || capabilities is not { SchemaVersion: >= 2 })
        {
            return null;
        }

        var shows = Shows(capabilities);
        switch (format)
        {
            case HdrFormats.Hdr10:
                return shows.Contains(Hdr10) ? null : new HdrToneMapNeed(format);
            case HdrFormats.Hdr10Plus:
                return shows.Contains(Hdr10Plus) || shows.Contains(Hdr10) ? null : new HdrToneMapNeed(format);
            case HdrFormats.Hlg:
                return shows.Contains(Hlg) ? null : new HdrToneMapNeed(format);
            case HdrFormats.DolbyVision:
                if (shows.Contains(DolbyVision))
                {
                    return null;
                }

                // Profile 5 has no compatible base layer, even if a file carries contradictory metadata.
                if (probe.DolbyVisionProfile == 5)
                {
                    return new HdrToneMapNeed(format);
                }

                return probe.DolbyVisionBaseCompatibility switch
                {
                    2 => null,
                    // Profile 7 signals its Blu-ray HDR10 base with compatibility id 6.
                    6 when probe.DolbyVisionProfile == 7 => shows.Contains(Hdr10) ? null : new HdrToneMapNeed(format, "HDR10"),
                    1 => shows.Contains(Hdr10) ? null : new HdrToneMapNeed(format, "HDR10"),
                    4 => shows.Contains(Hlg) ? null : new HdrToneMapNeed(format, "HLG"),
                    _ => new HdrToneMapNeed(format),
                };
            default:
                return null;
        }
    }

    /// <summary>The conversion when "Allow HDR" is off: any HDR picture is converted. Null for an SDR picture.</summary>
    public static HdrToneMapNeed? TurnedOff(MediaProbeResult? probe) =>
        MediaFormatDetection.HdrFormatOf(probe) is { } format && format != HdrFormats.Sdr ? new HdrToneMapNeed(format, TurnedOff: true) : null;
}

/// <summary>The graphics-card pipeline that converts HDR colours: the decoder's arguments and the picture filter that goes with them.</summary>
internal sealed record HardwareToneMapPipeline(string[] InputArguments, string Filter);

/// <summary>How an encode converts HDR colours to SDR, where it runs and what it is called (hdr-and-surround spec D2, D6).</summary>
internal static class HdrToneMap
{
    /// <summary>The plain label a player shows while the colours are converted.</summary>
    public const string Label = "Converting colours for this screen";

    /// <summary>The warning when the processor converts the colours (spec Q2 A).</summary>
    public const string ProcessorWarning = "Converting colours on the processor is slower. A graphics card makes it much faster.";

    /// <summary>True when the picture's transfer characteristic is HDR (PQ or HLG), so an encode to SDR has to convert it.</summary>
    public static bool AppliesTo(MediaProbeResult? probe) =>
        probe?.ColorTransfer?.Trim().ToLowerInvariant() is "smpte2084" or "arib-std-b67";

    /// <summary>True when this encoder converts colours on the graphics card (FFmpeg lists the matching filter).</summary>
    public static bool CanUseGraphicsCard(string encoder, HardwareCapabilities hardware) =>
        hardware.HardwareToneMapEncoders.Contains(encoder, StringComparer.Ordinal);

    /// <summary>
    /// The graphics-card pipeline for this encoder, or null when the processor converts the colours: no matching filter, or an encoder (the Mac's) without one.
    /// The picture stays on the card from decoding to encoding, so a picture subtitle (drawn by the processor) never uses it.
    /// </summary>
    public static HardwareToneMapPipeline? HardwareFor(string encoder, HardwareCapabilities hardware, int height)
    {
        if (!CanUseGraphicsCard(encoder, hardware))
        {
            return null;
        }

        var h = height.ToString(CultureInfo.InvariantCulture);
        return encoder switch
        {
            "h264_nvenc" => new(["-hwaccel", "cuda", "-hwaccel_output_format", "cuda"],
                $"tonemap_cuda=tonemap=hable:desat=0:p=bt709:t=bt709:m=bt709:format=yuv420p,scale_cuda=-2:{h}"),
            "h264_qsv" => new(["-hwaccel", "qsv", "-hwaccel_output_format", "qsv"],
                $"vpp_qsv=tonemap=1:format=nv12:w=trunc({h}*iw/ih/2)*2:h={h}"),
            "h264_vaapi" => new(["-hwaccel", "vaapi", "-hwaccel_output_format", "vaapi"],
                $"tonemap_vaapi=format=nv12:p=bt709:t=bt709:m=bt709,scale_vaapi=w=-2:h={h}"),
            _ => null,
        };
    }

    /// <summary>The label while the colours are converted, with where (spec D2, D6).</summary>
    public static string WaitingLabel(string ranOn) => ranOn == PlaybackEncodePlaces.GraphicsCard
        ? $"{Label} · using your graphics card"
        : $"{Label} · using the processor, which takes longer";

    /// <summary>The colour-conversion words for the Engine log line.</summary>
    public static string LogWords(string ranOn) => ranOn switch
    {
        PlaybackEncodePlaces.GraphicsCard => "converted to SDR on the graphics card",
        PlaybackEncodePlaces.Processor => "converted to SDR on the processor (slow without a graphics card)",
        _ => "not converted",
    };
}
