using MediaEngine.Domain.Contracts;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.LiveTv;

/// <summary>What to record: the stream's address (never logged) and the file to write.</summary>
/// <param name="Append">True to add to a file that already holds the first part (after a dropped stream or an Engine restart).</param>
public sealed record StreamRecordingRequest(string Address, string FilePath, bool Append);

/// <summary>How a recording run ended: it returns when the stream ends or is cancelled. <see cref="Detail"/> never holds an address.</summary>
public sealed record StreamRecordingResult(bool Ok, string? Detail);

/// <summary>Writes a channel's stream to a file until it is cancelled or the stream ends.</summary>
public interface IStreamRecorder
{
    Task<StreamRecordingResult> RecordAsync(StreamRecordingRequest request, CancellationToken ct);
}

/// <summary>
/// Records with FFmpeg, copying the stream as it arrives into a transport stream file (never re-encoded: a recording keeps everything the broadcast
/// carried). When it adds to an earlier part, the new part is written beside it and joined on at the end, which transport streams allow.
/// </summary>
public sealed class FfmpegStreamRecorder(IFFmpegService ffmpeg, ILogger<FfmpegStreamRecorder> logger) : IStreamRecorder
{
    public async Task<StreamRecordingResult> RecordAsync(StreamRecordingRequest request, CancellationToken ct)
    {
        if (!ffmpeg.IsAvailable)
        {
            return new StreamRecordingResult(false, "FFmpeg is not available, so nothing can be recorded.");
        }

        var directory = Path.GetDirectoryName(request.FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var target = request.Append && File.Exists(request.FilePath) ? request.FilePath + ".next" : request.FilePath;
        try
        {
            var (exitCode, _, error) = await ffmpeg.RunAsync(BuildArguments(request.Address, target), ct).ConfigureAwait(false);
            if (exitCode != 0 && !ct.IsCancellationRequested)
            {
                logger.LogInformation("A recording's FFmpeg run ended with exit code {ExitCode}.", exitCode);
                return new StreamRecordingResult(false, FfmpegLiveStreamPackager.Redact(error.Length <= 600 ? error : error[^600..], request.Address));
            }

            return new StreamRecordingResult(true, null);
        }
        finally
        {
            if (target != request.FilePath)
            {
                await JoinAsync(target, request.FilePath).ConfigureAwait(false);
            }
        }
    }

    public static IReadOnlyList<string> BuildArguments(string address, string target)
    {
        var arguments = new List<string> { "-y", "-hide_banner", "-loglevel", "warning", "-nostdin", "-fflags", "+genpts" };
        if (address.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            arguments.AddRange(["-reconnect", "1", "-reconnect_streamed", "1", "-reconnect_delay_max", "5"]);
        }

        arguments.AddRange(["-i", address, "-map", "0:v?", "-map", "0:a?", "-map", "0:s?", "-c", "copy", "-f", "mpegts", target]);
        return arguments;
    }

    private static async Task JoinAsync(string next, string target)
    {
        if (!File.Exists(next))
        {
            return;
        }

        await using (var from = new FileStream(next, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        await using (var to = new FileStream(target, FileMode.Append, FileAccess.Write, FileShare.Read, 81920, useAsync: true))
        {
            await from.CopyToAsync(to, CancellationToken.None).ConfigureAwait(false);
        }

        File.Delete(next);
    }
}
