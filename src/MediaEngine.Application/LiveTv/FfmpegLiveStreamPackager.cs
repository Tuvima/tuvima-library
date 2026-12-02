using System.Globalization;
using MediaEngine.Contracts.Playback;
using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Makes a live stream with FFmpeg: the channel's stream is copied or encoded as the playback ladder decided and cut into HLS pieces, keeping the
/// newest pieces so a viewer can pause and rewind. Runs until it is cancelled or the channel stops sending. Its errors never carry the stream's
/// address (a provider's address can hold a login).
/// </summary>
public sealed class FfmpegLiveStreamPackager(IFFmpegService ffmpeg, ILogger<FfmpegLiveStreamPackager> logger) : ILiveStreamPackager
{
    public async Task<LiveStreamEnd> RunAsync(LiveStreamRun run, CancellationToken ct)
    {
        if (!ffmpeg.IsAvailable)
        {
            return new LiveStreamEnd(false, "FFmpeg is not available, so live streams cannot be made.");
        }

        var (exitCode, _, error) = await ffmpeg.RunAsync(BuildArguments(run), ct).ConfigureAwait(false);
        if (exitCode == 0 || ct.IsCancellationRequested)
        {
            return new LiveStreamEnd(true, null);
        }

        logger.LogInformation("A live stream's FFmpeg run ended with exit code {ExitCode}.", exitCode);
        return new LiveStreamEnd(false, Redact(Tail(error), run.Address));
    }

    /// <summary>The FFmpeg arguments for one live stream. Public so the tests can check them without running FFmpeg.</summary>
    public static IReadOnlyList<string> BuildArguments(LiveStreamRun run)
    {
        var plan = run.Plan;
        var arguments = new List<string> { "-y", "-hide_banner", "-loglevel", "warning", "-nostdin", "-fflags", "+genpts+discardcorrupt" };
        if (run.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            // A provider's stream that drops for a moment is picked up again instead of ending the viewer's stream.
            arguments.AddRange(["-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_delay_max", "5"]);
        }

        arguments.AddRange(["-i", run.Address, "-map", "0:v:0", "-map", "0:a:0?", "-sn", "-dn"]);
        var segment = run.SegmentSeconds.ToString(CultureInfo.InvariantCulture);
        if (plan.CopyVideo)
        {
            arguments.AddRange(["-c:v", "copy"]);
        }
        else
        {
            // Broadcast pictures are often interlaced; only frames that are get deinterlaced. A cap is a height, never a stretch.
            var filter = "yadif=deint=interlaced" + (plan.MaxHeight is { } height ? $",scale=-2:'min(ih,{height.ToString(CultureInfo.InvariantCulture)})'" : string.Empty);
            arguments.AddRange(
            [
                "-vf", filter, "-c:v", "libx264", "-preset", "veryfast", "-profile:v", "main", "-crf", "23", "-pix_fmt", "yuv420p",
                "-sc_threshold", "0", "-force_key_frames", $"expr:gte(t,n_forced*{segment})",
            ]);
        }

        if (plan.CopyAudio)
        {
            arguments.AddRange(["-c:a", "copy"]);
        }
        else
        {
            var channels = Math.Max(1, plan.AudioChannels);
            var bitrate = plan.AudioCodec switch
            {
                "eac3" => channels > 2 ? 768 : 224,
                "ac3" => channels > 2 ? 640 : 192,
                _ => channels > 2 ? 384 : 160,
            };
            arguments.AddRange(["-c:a", plan.AudioCodec, "-b:a", $"{bitrate}k", "-ac", channels.ToString(CultureInfo.InvariantCulture)]);
        }

        arguments.AddRange(
        [
            "-f", "hls", "-hls_time", segment, "-hls_list_size", run.ListSegments.ToString(CultureInfo.InvariantCulture),
            "-hls_flags", "delete_segments+independent_segments+temp_file",
            "-hls_segment_filename", Path.Combine(run.Directory, "segment_%05d.ts"), Path.Combine(run.Directory, ILiveStreamPackager.PlaylistName),
        ]);
        return arguments;
    }

    private static string Tail(string text) => text.Length <= 600 ? text : text[^600..];

    /// <summary>Takes the stream's address (and the same address in pieces a tool may print) out of a message.</summary>
    internal static string Redact(string text, string address)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var cleaned = text.Replace(address, "[address]", StringComparison.Ordinal);
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            cleaned = cleaned.Replace(uri.GetLeftPart(UriPartial.Path), "[address]", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(uri.Query))
            {
                cleaned = cleaned.Replace(uri.Query, string.Empty, StringComparison.Ordinal);
            }
        }

        return cleaned;
    }
}
