using System.Diagnostics;
using System.Text.Json;
using MediaEngine.Domain.Contracts;
using MediaEngine.Domain.Models;
using Microsoft.Extensions.Logging;

namespace MediaEngine.Application.LiveTv;

/// <summary>
/// Looks at a live stream with ffprobe for a few seconds to learn its picture and sound. Opening the stream uses one of the source's streams, so the
/// caller holds a stream before asking. The address is passed to the tool and never logged.
/// </summary>
public sealed class FfprobeLiveStreamProbe(IFFmpegService ffmpeg, ILogger<FfprobeLiveStreamProbe> logger) : ILiveStreamProbe
{
    public async Task<MediaProbeResult?> ProbeAsync(string address, TimeSpan timeout, CancellationToken ct)
    {
        if (!ffmpeg.IsAvailable || string.IsNullOrWhiteSpace(ffmpeg.FfprobePath))
        {
            return null;
        }

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(ffmpeg.FfprobePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-v", "error", "-print_format", "json", "-show_streams", "-analyzeduration", "4000000", "-probesize", "4000000", address })
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            _ = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(await output.ConfigureAwait(false)) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Too slow: the stream is encoded, which always plays, instead of waiting longer.
            KillQuietly(process);
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            logger.LogWarning("A live stream could not be looked at ({Problem}).", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Reads ffprobe's JSON into the picture and sound facts the ladder needs. Null when it holds no picture.</summary>
    internal static MediaProbeResult? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            // Not what ffprobe prints: treated as "could not be read", so the stream is encoded.
            return null;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            JsonElement? video = null;
            JsonElement? audio = null;
            foreach (var stream in streams.EnumerateArray())
            {
                var kind = Text(stream, "codec_type");
                if (kind == "video" && video is null)
                {
                    video = stream;
                }
                else if (kind == "audio" && audio is null)
                {
                    audio = stream;
                }
            }

            if (video is null)
            {
                return null;
            }

            return new MediaProbeResult
            {
                VideoCodec = Text(video.Value, "codec_name"),
                PixelFormat = Text(video.Value, "pix_fmt"),
                Width = Number(video.Value, "width"),
                Height = Number(video.Value, "height"),
                AudioCodec = audio is null ? null : Text(audio.Value, "codec_name"),
                Channels = audio is null ? null : Number(audio.Value, "channels"),
            };
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // It ended by itself in the same moment.
        }
    }
}
