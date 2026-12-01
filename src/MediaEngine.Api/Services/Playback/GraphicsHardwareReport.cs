using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;

namespace MediaEngine.Api.Services.Playback;

/// <summary>
/// Turns what FFmpeg's graphics test found into the one <see cref="GraphicsHardwareDto"/> that Settings and first-run setup both draw
/// (playback-path spec D6, D11). Facts only; the Dashboard owns the sentences around them.
/// </summary>
public static class GraphicsHardwareReport
{
    /// <summary>The answer from the Engine's last test, without testing again.</summary>
    public static GraphicsHardwareDto Current(IFFmpegService ffmpeg, string hardwareAcceleration) =>
        Build(ffmpeg.IsAvailable, ffmpeg.HardwareCapabilities, hardwareAcceleration, testedAt: null, OperatingSystem.IsMacOS());

    /// <summary>Tests the graphics encoders again right now and returns what was found.</summary>
    public static GraphicsHardwareDto Test(IFFmpegService ffmpeg, string hardwareAcceleration, TimeProvider clock)
    {
        if (!ffmpeg.IsAvailable)
        {
            return Build(false, ffmpeg.HardwareCapabilities, hardwareAcceleration, clock.GetUtcNow(), OperatingSystem.IsMacOS());
        }

        return Build(true, ffmpeg.RetestHardware(), hardwareAcceleration, clock.GetUtcNow(), OperatingSystem.IsMacOS());
    }

    public static GraphicsHardwareDto Build(bool ffmpegReady, HardwareCapabilities hardware, string hardwareAcceleration, DateTimeOffset? testedAt, bool serverIsMac = false)
    {
        var processorOnly = hardwareAcceleration.Trim().ToLowerInvariant() is "none" or "cpu";
        if (!ffmpegReady)
        {
            return new GraphicsHardwareDto { Outcome = GraphicsHardwareOutcomes.Unavailable, ProcessorOnlyChosen = processorOnly, ServerIsMac = serverIsMac, TestedAt = testedAt };
        }

        var accelerator = hardware.HasNvenc ? "NVIDIA NVENC"
            : hardware.HasQuickSync ? "Intel Quick Sync"
            : hardware.HasVaapi ? "VAAPI"
            : hardware.HasVideoToolbox ? AppleVideoEncoder
            : null;
        if (accelerator is not null)
        {
            return new GraphicsHardwareDto
            {
                Outcome = GraphicsHardwareOutcomes.Works,
                // The Mac's encoder has no card: it is named for what it is, never for a graphics card's name.
                CardName = accelerator == AppleVideoEncoder ? accelerator : NameOrNull(hardware.GpuName) ?? accelerator,
                Accelerator = accelerator,
                ProcessorOnlyChosen = processorOnly,
                ServerIsMac = serverIsMac,
                TestedAt = testedAt,
            };
        }

        if (hardware.ProbeFailures.Count > 0)
        {
            return new GraphicsHardwareDto
            {
                Outcome = GraphicsHardwareOutcomes.Failed,
                CardName = NameOrNull(hardware.GpuName),
                Reason = HardwareReasons.Plain(hardware.ProbeFailures.First().Value),
                Detail = string.Join(Environment.NewLine, hardware.ProbeFailures.Select(failure => $"{failure.Key}: {failure.Value}")),
                ProcessorOnlyChosen = processorOnly,
                ServerIsMac = serverIsMac,
                TestedAt = testedAt,
            };
        }

        return new GraphicsHardwareDto
        {
            Outcome = GraphicsHardwareOutcomes.None,
            CardName = NameOrNull(hardware.GpuName),
            ProcessorOnlyChosen = processorOnly,
            ServerIsMac = serverIsMac,
            TestedAt = testedAt,
        };
    }

    private const string AppleVideoEncoder = "Apple video encoder";

    /// <summary>The name shown for where a conversion ran on the graphics side: the Mac's encoder by its own name, else the graphics card's name when known.</summary>
    public static string? PlaceName(string encoder, HardwareCapabilities hardware) =>
        encoder == "h264_videotoolbox" ? AppleVideoEncoder : NameOrNull(hardware.GpuName);

    private static string? NameOrNull(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
