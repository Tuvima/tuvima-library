using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using MediaEngine.Application.Playback;
using MediaEngine.Domain.Models;

namespace MediaEngine.Application.Tests;

/// <summary>A real 30-second clip through the mobile profile, checked with ffprobe. Skipped where ffmpeg is not installed.</summary>
public sealed class EncodeQueueRealFfmpegTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "encode-real-" + Guid.NewGuid().ToString("N"));

    public EncodeQueueRealFfmpegTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [RealFfmpegFact]
    public async Task TheMobileCopyOfARealClip_HasOnePictureOneStereoAudioTrackNoSubtitleStreamAndASideFile()
    {
        var ffmpeg = RealFfmpeg.Find()!;
        var source = Path.Combine(_root, "source.mkv");
        var subtitles = Path.Combine(_root, "source.srt");
        await File.WriteAllTextAsync(subtitles, "1\n00:00:01,000 --> 00:00:03,000\nHello there.\n\n2\n00:00:05,000 --> 00:00:07,000\nGeneral Kenobi.\n");

        // Picture, a Japanese then an English tone, and an English text subtitle: streams 0, 1, 2 and 3.
        var (madeExit, _, madeError) = await ffmpeg.RunAsync(
            "-v error -y -f lavfi -i testsrc2=s=1280x720:d=30:r=24 -f lavfi -i sine=frequency=440:duration=30 -f lavfi -i sine=frequency=880:duration=30 " +
            $"-i \"{subtitles}\" -map 0:v -map 1:a -map 2:a -map 3:s -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac -c:s srt " +
            "-metadata:s:a:0 language=jpn -metadata:s:a:1 language=eng -metadata:s:s:0 language=eng " + $"\"{source}\"");
        Assert.True(madeExit == 0 && File.Exists(source), "Could not make the sample clip: " + madeError);

        var probe = new MediaProbeResult
        {
            Height = 720,
            PixelFormat = "yuv420p",
            ColorTransfer = "bt709",
            AudioStreams = [new MediaProbeAudioStream(0, "aac", "jpn", true, 1), new MediaProbeAudioStream(1, "aac", "eng", false, 1)],
            SubtitleStreams = [new EmbeddedSubtitleStream(3, "subrip", "eng", false, false)],
        };
        var output = Path.Combine(_root, "Sample (2020) - Mobile.mp4");
        var args = EncodeQueueService.BuildArguments(source, output, "mobile", probe, languages: new EncodeLanguages("English", "Japanese"));

        var (exit, _, error) = await ffmpeg.RunAsync("-v error " + args);
        Assert.True(exit == 0 && File.Exists(output), "The copy was not made: " + error);

        var streams = (await ProbeAsync(ffmpeg, "-show_entries stream=codec_type,codec_name,height,channels:stream_tags=language", output)).GetProperty("streams");
        var video = streams.EnumerateArray().Where(stream => stream.GetProperty("codec_type").GetString() == "video").ToList();
        var audio = streams.EnumerateArray().Where(stream => stream.GetProperty("codec_type").GetString() == "audio").ToList();
        Assert.Single(video);
        Assert.Equal("h264", video[0].GetProperty("codec_name").GetString());
        Assert.Equal(480, video[0].GetProperty("height").GetInt32());
        var onlyAudio = Assert.Single(audio);
        Assert.Equal("aac", onlyAudio.GetProperty("codec_name").GetString());
        Assert.Equal(2, onlyAudio.GetProperty("channels").GetInt32());
        Assert.Equal("eng", onlyAudio.GetProperty("tags").GetProperty("language").GetString());
        Assert.DoesNotContain(streams.EnumerateArray(), stream => stream.GetProperty("codec_type").GetString() is "subtitle" or "data");

        var side = EncodeQueueService.SideSubtitlePath(output, "eng");
        Assert.True(File.Exists(side), "The side subtitle file was not written.");
        Assert.StartsWith("WEBVTT", await File.ReadAllTextAsync(side));
        Assert.Contains("General Kenobi.", await File.ReadAllTextAsync(side));

        // 30 seconds at the capped bitrates is about 3 MB; a copy far above that would break the size target.
        Assert.InRange(new FileInfo(output).Length, 1, 4_000_000);

        // Keyframes fall on the same two-second beat in every version of a film.
        var frames = await ProbeAsync(ffmpeg, "-select_streams v:0 -skip_frame nokey -show_entries frame=pts_time", output);
        var keyframeTimes = frames.GetProperty("frames").EnumerateArray()
            .Select(frame => double.Parse(frame.GetProperty("pts_time").GetString()!, CultureInfo.InvariantCulture))
            .ToList();
        Assert.True(keyframeTimes.Count >= 10, "Expected a keyframe about every two seconds.");
        Assert.All(keyframeTimes, time => Assert.True(Math.Abs(time / EncodeQueueService.KeyframeSeconds - Math.Round(time / EncodeQueueService.KeyframeSeconds)) < 0.05, $"Keyframe at {time}s is off the beat."));
    }

    private static async Task<JsonElement> ProbeAsync(RealFfmpeg ffmpeg, string selection, string file)
    {
        using var process = Process.Start(new ProcessStartInfo(ffmpeg.FfprobePath!, $"-v error -print_format json {selection} \"{file}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, "ffprobe failed: " + await error);
        return JsonDocument.Parse(await output).RootElement.Clone();
    }
}
